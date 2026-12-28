using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal sealed class McpClient : IDisposable
{
    private readonly McpServer server;
    private readonly McpHttp http = new McpHttp();
    private readonly object disposeLock = new object();
    private volatile Process process;
    private volatile bool closed;
    private IntPtr job;
    private string session, version;
    private int next;

    public McpClient(McpServer server) { this.server = server; }

    public void Dispose()
    {
        lock (disposeLock)
        {
            if (closed) return;
            closed = true;
        }
        http.Dispose();
        ProcessJob.KillJobTree(job);
        ProcessJob.CloseJob(job);
        job = IntPtr.Zero;
        var p = process;
        if (p != null)
        {
            try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { }
            p.Dispose();
        }
    }

    public T Run<T>(int seconds, Func<T> action)
    {
        if (closed) throw new IOException("MCP session closed.");
        // Callers always pass a positive deadline; a non-positive one still
        // gets the 30 s MCP default rather than an unbounded wait.
        int timeout = seconds > 0 ? (int)Math.Min(int.MaxValue, seconds * 1000L) : 30000;
        using (var timer = new Timer(_ => Dispose(), null, timeout, -1))
        {
            http.Timeout = timeout;
            try
            {
                T value = action();
                if (closed) throw new TimeoutException();
                return value;
            }
            catch (Exception)
            {
                if (closed) throw new TimeoutException("MCP request timed out.");
                Dispose();
                throw;
            }
        }
    }

    public JArray Discover()
    {
        if (server.Transport == "stdio")
        {
            var info = new ProcessStartInfo(server.Command, string.Join(" ", Array.ConvertAll(server.Arguments, WindowsCommandLine.QuoteArg)))
            {
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = new UTF8Encoding(false)
            };
            foreach (var item in server.Environment) info.EnvironmentVariables[item.Key] = item.Value;
            // Create the job before starting, so the assignment window after
            // Process.Start is as small as possible; timeout/STOPTOOL must
            // kill the whole tree, like tool processes.
            job = ProcessJob.CreateToolJob();
            process = Process.Start(info);
            ProcessJob.AssignToJob(job, process.Id);
            if (closed)
            {
                // Dispose() is a no-op once closed, so clean up directly:
                // the process and the job handle must not be left behind.
                ProcessJob.KillJobTree(job);
                ProcessJob.CloseJob(job);
                job = IntPtr.Zero;
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                process.Dispose();
                throw new TimeoutException();
            }
            process.BeginErrorReadLine();
        }
        JObject init = Initialize();
        version = (string)init["protocolVersion"];
        if (string.IsNullOrWhiteSpace(version))
            throw new IOException("MCP server returned no protocol version.");
        Rpc("notifications/initialized", null, true);
        var tools = new JArray();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cursors = new HashSet<string>();
        string cursor = null;
        do
        {
            var page = Rpc("tools/list", cursor == null ? new JObject() : new JObject { ["cursor"] = cursor });
            var list = page["tools"] as JArray;
            if (list == null) throw new IOException("Invalid MCP tools/list result.");
            foreach (JToken token in list)
            {
                JObject tool = token as JObject;
                if (tool == null) throw new IOException("Invalid or duplicate MCP tool definition.");
                string name = (string)tool["name"];
                if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(new[] { '\r', '\n', '/' }) >= 0 ||
                    !(tool["inputSchema"] is JObject) || !ids.Add(server.ToolId(name)))
                    throw new IOException("Invalid or duplicate MCP tool definition.");
                tools.Add(tool);
            }
            cursor = (string)page["nextCursor"];
            if (!cursors.Add(cursor)) throw new IOException("Repeated MCP cursor.");
        } while (!string.IsNullOrEmpty(cursor));
        var manifest = new JObject { ["name"] = server.Name, ["tools"] = tools };
        AtomicFile.WriteAllBytes(server.CachePath, Encoding.UTF8.GetBytes(manifest.ToString(Formatting.None)));
        return tools;
    }

    private JObject Initialize()
    {
        return Rpc("initialize", new JObject {
            ["protocolVersion"] = "2025-11-25",
            ["capabilities"] = new JObject(),
            ["clientInfo"] = new JObject { ["name"] = "SuperSimpleAgent", ["version"] = AppConstants.AppVersion }
        });
    }

    public JObject Call(string name, string arguments)
    {
        return Rpc("tools/call", new JObject {
            ["name"] = name, ["arguments"] = string.IsNullOrWhiteSpace(arguments) ? new JObject() : JObject.Parse(arguments)
        });
    }

    private JObject Rpc(string method, JObject args, bool notify = false)
    {
        int id = ++next;
        var request = new JObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (args != null) request["params"] = args;
        if (!notify) request["id"] = id;
        JObject reply = null;
        Func<string, bool> receive = line => {
            JObject msg = JObject.Parse(line);
            if (msg["method"] != null)
            {
                // Answer pings only on stdio: over HTTP, Send would re-enter the
                // shared transport while this response stream is still open.
                if ((string)msg["method"] == "ping" && msg["id"] != null && process != null)
                    Send(new JObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"], ["result"] = new JObject() }, null);
                return false;
            }
            if ((string)msg["id"] != id.ToString()) return false;
            reply = msg;
            return true;
        };
        Send(request, notify ? null : receive);
        if (notify) return null;
        while (reply == null)
        {
            if (process == null) throw new IOException("MCP response missing.");
            string line = process.StandardOutput.ReadLine();
            if (line == null) throw new IOException("MCP server exited.");
            receive(line);
        }
        if (reply["error"] != null) throw new IOException((string)reply["error"]["message"] ?? "MCP error.");
        JObject result = reply["result"] as JObject;
        if (result == null) throw new IOException("Invalid MCP result.");
        return result;
    }

    private void Send(JObject message, Func<string, bool> receive)
    {
        string body = message.ToString(Formatting.None);
        if (process != null)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(body + "\n");
            process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            process.StandardInput.BaseStream.Flush();
            return;
        }
        Request(body, reader => {
            if (receive == null) return;
            if (http.Headers["Mcp-Session-Id"] != null) session = http.Headers["Mcp-Session-Id"];
            if ((http.Headers["Content-Type"] ?? "").StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase))
                ReadEvents(reader, receive);
            else receive(reader.ReadToEnd());
        });
    }

    private void Request(string body, Action<StreamReader> read)
    {
        var headers = new Dictionary<string, string>(server.Headers, StringComparer.OrdinalIgnoreCase);
        headers["Accept"] = "application/json, text/event-stream";
        if (session != null) headers["Mcp-Session-Id"] = session;
        if (version != null) headers["MCP-Protocol-Version"] = version;
        var auth = new McpOAuth(server);
        // An undecryptable DPAPI blob must never be sent as a bearer token.
        string token = server.OAuth ? auth.Token()
            : (SecretProtector.IsProtected(server.Bearer) ? null : server.Bearer);
        // One refresh retry at most: a repeated 401 surfaces as an error,
        // never as a refresh storm.
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!string.IsNullOrEmpty(token)) headers["Authorization"] = "Bearer " + token;
            http.Send(server.Url, body, "application/json", headers, reader => {
                if (http.Status == 401 && server.OAuth && attempt == 0) return;
                http.Check();
                read(reader);
            });
            if (http.Status != 401) return;
            token = auth.Token(token);
        }
    }

    private static void ReadEvents(StreamReader reader, Func<string, bool> consume)
    {
        string line;
        var data = new StringBuilder();
        while ((line = reader.ReadLine()) != null)
        {
            if (line.StartsWith("data:")) data.AppendLine(line.Substring(5).TrimStart());
            else if (line == "")
            {
                string value = data.ToString().TrimEnd();
                if (value.Length > 0 && consume(value)) return;
                data.Clear();
            }
        }
    }
}
