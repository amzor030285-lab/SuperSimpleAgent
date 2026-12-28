using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace SuperSimpleAgentCLI
{
    /// <summary>
    /// curl.exe HTTPS fallback via a Windows named pipe (body never touches disk).
    /// Chat completions stream SSE (<see cref="SendRequest"/>); embeddings use a
    /// buffered JSON response (<see cref="PostJson"/>).
    /// </summary>
    internal static class CurlClient
    {
        /// <summary>
        /// Non-streaming JSON POST. Used for embeddings (and similar one-shot APIs).
        /// The pipe + process plumbing lives in <see cref="CurlJsonPost"/> so the
        /// other one-shot clients can share it without depending on this class.
        /// </summary>
        public static string PostJson(string fullUrl, string apiKey, JObject payload,
            int timeoutSeconds, out int exitCode)
        {
            return CurlJsonPost.PostJson(fullUrl, apiKey, payload, timeoutSeconds, out exitCode);
        }

        /// <summary>
        /// Streaming chat-completions POST. Parses SSE from curl stdout.
        /// <paramref name="endpointUrl"/> is the complete URL; the caller builds it with
        /// <see cref="EndpointUrl"/> so curl and the direct HTTP path cannot drift apart.
        /// <paramref name="connectTimeoutSeconds"/> caps the connect phase; a stream
        /// silent for longer than <paramref name="stallSeconds"/> kills curl, just
        /// like the stall watchdog on the direct HTTP path (0 disables it).
        /// </summary>
        public static LLMClient.LLMCompletionResponse SendRequest(
            string endpointUrl, string apiKey, JObject payload,
            Action<string> outputCallback,
            Action<string> onReasoningChunk,
            Action<int> onReasoningSummary,
            int connectTimeoutSeconds, int stallSeconds,
            Action<ToolRegistry.ToolCall> onToolCallChunk = null,
            Action onContentStart = null,
            Action startBlock = null)
        {
            string url = endpointUrl;
            try
            {
                LLMClient.LLMCompletionResponse result = new LLMClient.LLMCompletionResponse(
                    string.Empty, null, string.Empty);
                string stderr = null;
                bool parsed = false;
                LLMClient.StreamActivity activity = new LLMClient.StreamActivity();
                Outcome outcome = RunPost(url, apiKey, payload,
                    noBuffer: true,
                    connectTimeoutSeconds: connectTimeoutSeconds,
                    maxTimeSeconds: 0,
                    stallSeconds: stallSeconds,
                    activity: activity,
                    process =>
                    {
                        Thread errThread = StartStderrReader(process, text => stderr = text);
                        result = SseStreamParser.Parse(
                            new LLMClient.ActivityReader(process.StandardOutput, activity),
                            outputCallback, onReasoningChunk, onReasoningSummary,
                            onToolCallChunk, onContentStart, startBlock);
                        parsed = true;
                        errThread.Join(5000);
                    });

                // A stop clicked while the curl stream was in flight: same result as
                // aborting the direct HTTP request.
                if (outcome.AbortKilled)
                    return new LLMClient.LLMCompletionResponse("generation_aborted", null, "aborted");

                if (outcome.StallKilled)
                    return new LLMClient.LLMCompletionResponse(
                        "no stream data for " + stallSeconds + " s (model stalled, request aborted)",
                        null, "request_failed");

                if (outcome.ExitCode != 0)
                {
                    return new LLMClient.LLMCompletionResponse(
                        "cURL failed (exit " + outcome.ExitCode + "): " + stderr,
                        null, "request_failed");
                }

                if (!parsed
                    || (string.IsNullOrEmpty(result.Content) && string.IsNullOrEmpty(result.FinishReason)))
                {
                    string detail = string.IsNullOrEmpty(stderr) ? "no response data" : stderr.Trim();
                    return new LLMClient.LLMCompletionResponse(
                        "cURL returned no response: " + detail,
                        null, "request_failed");
                }

                return result;
            }
            catch (Exception ex)
            {
                return new LLMClient.LLMCompletionResponse(
                    "cURL fallback failed: " + ex.Message, null, "request_failed");
            }
        }

        private struct Outcome
        {
            public int ExitCode;
            public bool StallKilled;
            public bool AbortKilled;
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

        /// <summary>
        /// Shared pipe + process setup. <paramref name="consume"/> reads stdout while curl runs;
        /// the pipe writer is joined and the process waited on afterward. Returns exit code
        /// plus why the process was killed, if the watchdog did it.
        /// </summary>
        private static Outcome RunPost(string fullUrl, string apiKey, JObject payload,
            bool noBuffer, int connectTimeoutSeconds, int maxTimeSeconds, int stallSeconds,
            LLMClient.StreamActivity activity, Action<Process> consume)
        {
            Outcome outcome = new Outcome
            {
                ExitCode = -1,
                StallKilled = false,
                AbortKilled = false
            };

            string pipeName = "llmcurl_" + Guid.NewGuid().ToString("N");
            string configPipeName = "llmcurlcfg_" + Guid.NewGuid().ToString("N");
            byte[] jsonBytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
            // Headers (including the bearer token) go through a --config pipe,
            // never the command line: a key visible in a process list is a leak.
            // -S surfaces curl errors in stderr and -f makes HTTP >= 400 exit
            // non-zero instead of a "successful" empty SSE parse.
            byte[] configBytes = Encoding.UTF8.GetBytes(
                "header = " + Quote("Content-Type: application/json") + "\n"
                + (string.IsNullOrEmpty(apiKey) ? "" : "header = " + Quote("Authorization: Bearer " + apiKey) + "\n"));

            using (NamedPipeServerStream pipeServer = new NamedPipeServerStream(
                pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte))
            using (NamedPipeServerStream configPipe = new NamedPipeServerStream(
                configPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte))
            {
                string args = "-sS -f"
                    + (noBuffer ? " -N" : "")
                    + TlsCurlFallback.CacertFlag()
                    + (connectTimeoutSeconds > 0 ? " --connect-timeout " + connectTimeoutSeconds : "")
                    + (maxTimeSeconds > 0 ? " --max-time " + maxTimeSeconds : "")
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

                    int finished = 0;
                    int killKind = 0; // 1 = stall, 2 = user abort

                    if (stallSeconds > 0 && activity != null)
                    {
                        // Watchdog: kill curl if the stream goes silent for longer than
                        // stallSeconds, or as soon as a stop is requested. Without this,
                        // a blackholed or frozen server blocks this thread forever
                        // (curl itself has no idle timeout for streaming).
                        Thread stallWatchdog = new Thread(delegate ()
                        {
                            try
                            {
                                while (finished == 0)
                                {
                                    if (AbortSupport.AbortRequested)
                                    {
                                        if (Interlocked.Exchange(ref killKind, 2) == 0)
                                        {
                                            try { process.Kill(); } catch { }
                                        }
                                        return;
                                    }
                                    if (activity.Idle() > TimeSpan.FromSeconds(stallSeconds))
                                    {
                                        if (Interlocked.Exchange(ref killKind, 1) == 0)
                                        {
                                            try { process.Kill(); } catch { }
                                        }
                                        return;
                                    }
                                    Thread.Sleep(250);
                                }
                            }
                            catch { }
                        }) { IsBackground = true };
                        stallWatchdog.Start();
                    }

                    try
                    {
                        consume(process);
                    }
                    catch
                    {
                        // A throwing read leaves the watchdog disarmed; kill the
                        // child so a half-read stream cannot orphan curl.exe.
                        try { if (!process.HasExited) process.Kill(); } catch { }
                        throw;
                    }
                    finally
                    {
                        Interlocked.Exchange(ref finished, 1);
                    }

                    pipeThread.Join(5000);
                    configThread.Join(5000);
                    process.WaitForExit();
                    outcome.ExitCode = process.ExitCode;
                    if (killKind == 1) outcome.StallKilled = true;
                    if (killKind == 2) outcome.AbortKilled = true;
                    return outcome;
                }
            }
        }
    }
}
