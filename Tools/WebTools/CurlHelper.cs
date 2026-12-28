using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;

namespace WebTools
{
    internal static class CurlHelper
    {
        /// <summary>
        /// The bundled curl.exe carries a stale compiled-in CA store; when a fresh
        /// bundle sits beside it, pin it so certificate validation stays current.
        /// Returns an empty string when no bundle is present.
        /// </summary>
        private static string CacertFlag()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "curl-ca-bundle.crt");
            return File.Exists(path) ? " --cacert \"" + path + "\" " : "";
        }

        /// <summary>
        /// Runs curl with -s -L, the configured user-agent, and the given URL.
        /// Extra flags (e.g. "-I", "-o file") and extra headers are optional.
        /// Positive connect/max timeouts bound a hung host; 0 leaves curl
        /// unbounded (downloads, page reads).
        /// </summary>
        public static string Execute(string url, out int exitCode,
            string extraFlags = "", bool combineErrorOutput = true,
            int connectTimeoutSeconds = 0, int maxTimeSeconds = 0, params string[] extraHeaders)
        {
            // Headers (including the Brave subscription token) travel through a
            // --config pipe, never the command line.
            string configPipeName = "webcurlcfg_" + Guid.NewGuid().ToString("N");
            var config = new System.Text.StringBuilder(
                "header = " + Quote("User-Agent: " + ToolHelper.GetConfigValue("useragent")) + "\n");
            foreach (string h in extraHeaders)
                if (!string.IsNullOrEmpty(h)) config.AppendLine("header = " + Quote(h));
            byte[] configBytes = Encoding.UTF8.GetBytes(config.ToString());
            string flags = string.IsNullOrEmpty(extraFlags) ? "" : extraFlags + " ";
            string timeouts = (connectTimeoutSeconds > 0 ? " --connect-timeout " + connectTimeoutSeconds : "")
                + (maxTimeSeconds > 0 ? " --max-time " + maxTimeSeconds : "");
            string arguments = "-s -L " + CacertFlag() + flags + timeouts
                + " --config \"\\\\.\\pipe\\" + configPipeName + "\" \""
                + url + "\"";
            NamedPipeServerStream configPipe = new NamedPipeServerStream(
                configPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte);
            Thread configWriter = StartPipeWriter(configPipe, configBytes);
            try
            {
                // Raw HTML/JSON is an intermediate artifact: the parsed result is
                // capped by WebBrowser, not the raw bytes.
                return ToolHelper.ExecuteProcess("curl.exe", arguments, out exitCode, combineErrorOutput, null, false);
            }
            finally
            {
                configPipe.Dispose();
                configWriter.Join(5000);
            }
        }

        /// <summary>
        /// POSTs a JSON body via curl. The body is written to a named pipe so it
        /// is not quoted on the command line. Optional extra headers (e.g. Authorization).
        /// Positive connect/max timeouts bound a hung host; 0 leaves curl
        /// unbounded.
        /// </summary>
        public static string PostJson(string url, string jsonBody, out int exitCode,
            int connectTimeoutSeconds = 0, int maxTimeSeconds = 0, params string[] extraHeaders)
        {
            byte[] body = Encoding.UTF8.GetBytes(jsonBody ?? "");
            string pipeName = "webcurl_" + Guid.NewGuid().ToString("N");
            string configPipeName = "webcurlcfg_" + Guid.NewGuid().ToString("N");
            // Headers (including Authorization) travel through a --config pipe,
            // never the command line.
            var config = new System.Text.StringBuilder("header = " + Quote("Content-Type: application/json") + "\n");
            foreach (string h in extraHeaders)
                if (!string.IsNullOrEmpty(h)) config.AppendLine("header = " + Quote(h));
            byte[] configBytes = Encoding.UTF8.GetBytes(config.ToString());
            string timeouts = (connectTimeoutSeconds > 0 ? " --connect-timeout " + connectTimeoutSeconds : "")
                + (maxTimeSeconds > 0 ? " --max-time " + maxTimeSeconds : "");
            string arguments = "-s -L -X POST" + CacertFlag() + timeouts
                + " --config \"\\\\.\\pipe\\" + configPipeName + "\""
                + " --data-binary \"@\\\\.\\pipe\\" + pipeName + "\" \"" + url + "\"";

            NamedPipeServerStream pipe = new NamedPipeServerStream(
                pipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte);
            NamedPipeServerStream configPipe = new NamedPipeServerStream(
                configPipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte);
            Thread writer = StartPipeWriter(pipe, body);
            Thread configWriter = StartPipeWriter(configPipe, configBytes);

            try
            {
                return ToolHelper.ExecuteProcess(
                    "curl.exe", arguments, out exitCode, false, null, false);
            }
            finally
            {
                pipe.Dispose();
                configPipe.Dispose();
                writer.Join(5000);
                configWriter.Join(5000);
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
                    if (bytes.Length > 0)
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

        public static string[] FirecrawlAuthHeaders(string apiKey)
        {
            return string.IsNullOrWhiteSpace(apiKey)
                ? new string[0]
                : new[] { "Authorization: Bearer " + apiKey.Trim() };
        }
    }
}
