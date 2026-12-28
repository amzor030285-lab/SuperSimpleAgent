using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

/// <summary>
/// Non-streaming JSON POST through the bundled curl.exe (body via a named
/// pipe, never on disk). Shared by the one-shot API clients that fall back
/// to curl when the native TLS stack cannot reach an HTTPS endpoint:
/// embeddings, the Jev gate and the exec auto-reviewer. The streaming chat
/// path lives in <c>CurlClient</c>.
/// </summary>
public static class CurlJsonPost
{
    /// <summary>
    /// <paramref name="timeoutSeconds"/> caps both the connect phase
    /// (--connect-timeout) and the whole request (--max-time); a dead server
    /// must not hang the caller forever.
    /// </summary>
    public static string PostJson(string fullUrl, string apiKey, JObject payload,
        int timeoutSeconds, out int exitCode)
    {
        exitCode = -1;
        try
        {
            string output = null;
            string error = null;
            exitCode = RunPost(fullUrl, apiKey, payload, timeoutSeconds, process =>
            {
                Thread errThread = StartStderrReader(process, text => error = text);
                output = process.StandardOutput.ReadToEnd();
                errThread.Join(5000);
            });
            if (exitCode != 0 && string.IsNullOrEmpty(output))
                return "cURL failed (exit " + exitCode + "): " + error;
            return output;
        }
        catch (Exception ex)
        {
            exitCode = -1;
            return "cURL fallback failed: " + ex.Message;
        }
    }

    private static int RunPost(string fullUrl, string apiKey, JObject payload,
        int timeoutSeconds, Action<Process> consume)
    {
        string pipeName = "llmcurl_" + Guid.NewGuid().ToString("N");
        string configPipeName = "llmcurlcfg_" + Guid.NewGuid().ToString("N");
        byte[] jsonBytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
        // Headers (including the bearer token) go through a --config pipe,
        // never the command line. -S surfaces curl errors in stderr. No -f
        // here: one-shot callers (embeddings, Jev, reviewer) read the API's
        // error body from stdout, so HTTP >= 400 must stay visible as data.
        byte[] configBytes = Encoding.UTF8.GetBytes(
            "header = " + Quote("Content-Type: application/json") + "\n"
            + (string.IsNullOrEmpty(apiKey) ? "" : "header = " + Quote("Authorization: Bearer " + apiKey) + "\n"));

        using (NamedPipeServerStream pipeServer = new NamedPipeServerStream(
            pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte))
        using (NamedPipeServerStream configPipe = new NamedPipeServerStream(
            configPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte))
        {
            string args = "-sS"
                + TlsCurlFallback.CacertFlag()
                + (timeoutSeconds > 0 ? " --connect-timeout " + timeoutSeconds : "")
                + (timeoutSeconds > 0 ? " --max-time " + timeoutSeconds : "")
                + " --config \"\\\\.\\pipe\\" + configPipeName + "\""
                + " -X POST"
                + " --data-binary \"@\\\\.\\pipe\\" + pipeName + "\""
                + " \"" + fullUrl + "\"";

            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = TlsCurlFallback.DefaultCurlPath,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using (Process process = Process.Start(psi))
            {
                Thread pipeThread = StartPipeWriter(pipeServer, jsonBytes);
                Thread configThread = StartPipeWriter(configPipe, configBytes);

                try
                {
                    consume(process);
                }
                catch
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                    throw;
                }

                pipeThread.Join(5000);
                configThread.Join(5000);
                process.WaitForExit();
                return process.ExitCode;
            }
        }
    }

    private static string Quote(string value)
    {
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
    }

    private static Thread StartPipeWriter(NamedPipeServerStream pipe, byte[] bytes)
    {
        var thread = new Thread(() =>
        {
            try
            {
                pipe.WaitForConnection();
                pipe.Write(bytes, 0, bytes.Length);
                pipe.Flush();
                pipe.Close();
            }
            catch { }
        });
        thread.IsBackground = true;
        thread.Start();
        return thread;
    }

    private static Thread StartStderrReader(Process process, Action<string> onComplete)
    {
        Thread errThread = new Thread(() =>
        {
            string text = null;
            try { text = process.StandardError.ReadToEnd(); }
            catch { }
            if (onComplete != null)
                onComplete(text);
        });
        errThread.IsBackground = true;
        errThread.Start();
        return errThread;
    }
}
