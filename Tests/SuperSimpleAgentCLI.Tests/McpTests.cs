using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SuperSimpleAgentCLI;

namespace SuperSimpleAgentCLI.Tests
{
    internal static class McpTests
    {
        private static JObject Reply(JObject request)
        {
            JObject result;
            switch ((string)request["method"])
            {
                case "initialize":
                    result = new JObject { ["protocolVersion"] = request["params"]["protocolVersion"] };
                    break;
                case "tools/list":
                    result = JObject.Parse(@"{'tools':[
                        {'name':'search','inputSchema':{'type':'object','properties':{'q':{'enum':['one','two']}}}}, 
                        {'name':'disabled','inputSchema':{'type':'object'}}]}".Replace('\'', '"'));
                    break;
                case "tools/call":
                    if ((string)request["params"]["arguments"]["q"] == "hang") Thread.Sleep(15000);
                    string answer = (string)request["params"]["arguments"]["q"] == "long"
                        ? new string('x', 30000)
                        : "called " + request["params"]["name"] + " " + request["params"]["arguments"]["q"];
                    result = new JObject { ["content"] = new JArray(new JObject {
                        ["type"] = "text", ["text"] = answer
                    }) };
                    break;
                default: return null;
            }
            return new JObject { ["jsonrpc"] = "2.0", ["id"] = request["id"], ["result"] = result };
        }

        public static int Serve()
        {
            string line;
            while ((line = Console.ReadLine()) != null)
            {
                // Console.ReadLine may surface a leading BOM character; the
                // JSON-RPC line itself never starts with one.
                line = line.TrimStart('\uFEFF');
                JObject reply = Reply(JObject.Parse(line));
                if (reply != null) Console.WriteLine(reply.ToString(Formatting.None));
            }
            return 0;
        }

        public static void Run()
        {
            TestRunner.Run("mcp.stdio_registry", () =>
            {
                using (var model = new FakeOpenAiServer())
                using (var ws = PackageWorkspace())
                {
                    model.FixedReply = "Done.";
                    model.StreamDelayMs = 5;
                    model.ToolCallRoundsRemaining = 1;
                    model.ToolCallName = "Demo__search";
                    model.ToolCallArguments = "{\"q\":\"one\"}";
                    WriteIni(ws.Path, model.BaseUrl, "Demo__search");

                    var server = new McpServer { Name = "Demo", Command = Process.GetCurrentProcess().MainModule.FileName,
                        Arguments = new[] { "--mock-mcp" } };
                    var file = new McpSettings(ws.Path);
                    file.Servers.Add(server);
                    file.Save();
                    var entry = JObject.Parse(File.ReadAllText(Path.Combine(ws.Path, "mcp.json")))["mcpServers"]["Demo"];
                    TestAssert.Equal(server.Command, (string)entry["command"], "saved command");
                    TestAssert.True(entry["name"] == null && entry["transport"] == null, "portable stdio entry");

                    string exe = Path.Combine(ws.Path, "SuperSimpleAgentCLI.exe");
                    using (CliRunner cli = new CliRunner(exe, ws.Path))
                    {
                        CliRunner.WaitForText(cli, "You:", 15000);
                        cli.WriteLine("hello");
                        CliRunner.WaitForText(cli, "called search one", 20000);
                        CliRunner.WaitForText(cli, "Done.", 20000);
                    }
                    var tools = (JArray)JObject.Parse(model.ReceivedBodies[0])["tools"];
                    // Only Demo__search is enabled in the INI, so the
                    // enabled-list filter (not discovery) drops "disabled".
                    TestAssert.Equal(1, tools.Count, "only enabled tools offered");
                    TestAssert.Equal("two", (string)tools[0]["function"]["parameters"]["properties"]["q"]["enum"][1], "schema");
                    server.Validate(ws.Path);
                    TestAssert.Equal(2, server.Cached().Count, "cached");
                }
            });

            TestRunner.Run("mcp.output_capped", () =>
            {
                using (var model = new FakeOpenAiServer())
                using (var ws = PackageWorkspace())
                {
                    model.FixedReply = "Done.";
                    model.StreamDelayMs = 5;
                    model.ToolCallRoundsRemaining = 1;
                    model.ToolCallName = "Demo__search";
                    model.ToolCallArguments = "{\"q\":\"long\"}";
                    WriteIni(ws.Path, model.BaseUrl, "Demo__search");
                    var server = new McpServer { Name = "Demo", Command = Process.GetCurrentProcess().MainModule.FileName,
                        Arguments = new[] { "--mock-mcp" } };
                    var file = new McpSettings(ws.Path);
                    file.Servers.Add(server);
                    file.Save();
                    string exe = Path.Combine(ws.Path, "SuperSimpleAgentCLI.exe");
                    using (CliRunner cli = new CliRunner(exe, ws.Path))
                    {
                        CliRunner.WaitForText(cli, "You:", 15000);
                        cli.WriteLine("hello");
                        CliRunner.WaitForText(cli, "Done.", 20000);
                    }
                    TestAssert.True(model.ReceivedBodies.Count >= 2, "second request carries the tool result");
                    string second = model.ReceivedBodies[1];
                    TestAssert.True(second.Contains("characters omitted: output exceeded the 20000 character limit."),
                        "oversized MCP output is capped head+tail");
                    TestAssert.True(second.Contains("Full output saved to") && second.Contains("read it in parts with the read_file tool (offset)"),
                        "full output offloaded for read_file");
                    TestAssert.True(second.IndexOf(new string('x', 25000), StringComparison.Ordinal) < 0,
                        "the full 30000-char payload did not reach the model");
                    // The offloaded file holds the complete payload.
                    string dir = Path.Combine(Path.GetTempPath(), "webtools-offload");
                    bool offloaded = Directory.Exists(dir) && Directory.GetFiles(dir, "Demo__search-*.txt")
                        .Any(f => File.ReadAllText(f).IndexOf(new string('x', 30000), StringComparison.Ordinal) >= 0);
                    TestAssert.True(offloaded, "offloaded file holds the full payload");
                }
            });

            TestRunner.Run("mcp.atomic_writes", () =>
            {
                using (var ws = new TempWorkspace("mcp-atomic"))
                {
                    string path = Path.Combine(ws.Path, "MCP", "tools.json");
                    try
                    {
                        AtomicFile.Write(path, stream => {
                            stream.WriteByte(0);
                            AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes("{}"));
                            throw new InvalidOperationException("interrupted");
                        });
                        throw new TestFailureException("Expected interrupted write");
                    }
                    catch (InvalidOperationException ex) { TestAssert.Equal("interrupted", ex.Message, "write error"); }
                    TestAssert.Equal("{}", File.ReadAllText(path), "completed write survives interrupted writer");
                    TestAssert.Equal(1, Directory.GetFiles(Path.GetDirectoryName(path)).Length, "no orphan temp file");
                }
            });

            TestRunner.Run("mcp.json_config", () =>
            {
                using (var ws = new TempWorkspace("mcp-json"))
                {
                    string path = Path.Combine(ws.Path, "mcp.json");
                    File.WriteAllText(path, @"{ 'meta': 1, 'mcpServers': {
                        'Demo': {'url':'https://example.org/mcp','headers':{'X-Key':'a=b'},'custom':true,
                                 'oauth':true,'bearer':'ignored','clientSecret':'unused'},
                        'Other': {'type':'http','url':'https://example.org/other'}
                    }}".Replace('\'', '"'));
                    var file = new McpSettings(ws.Path);
                    TestAssert.Equal("http", file.Servers[0].Transport, "URL implies Streamable HTTP");
                    TestAssert.True(file.Servers[0].OAuth && file.Servers[0].Bearer == null, "OAuth takes precedence");
                    TestAssert.True(file.Servers[0].ClientSecret == null, "ignore secret without client ID");
                    TestAssert.Equal("http", file.Servers[1].Transport, "explicit type");
                    file.Servers.RemoveAt(1);
                    file.Save();
                    var saved = JObject.Parse(File.ReadAllText(path));
                    TestAssert.Equal(1, (int)saved["meta"], "extra root property");
                    TestAssert.True((bool)saved["mcpServers"]["Demo"]["custom"], "extra server property");
                    TestAssert.True(saved["mcpServers"]["Demo"]["bearer"] == null, "omit unused bearer token");
                    TestAssert.True(saved["mcpServers"]["Demo"]["clientSecret"] == null, "omit unused secret");
                    TestAssert.Equal("a=b", new McpConfig(ws.Path).Servers[0].Headers["X-Key"], "headers");
                    File.WriteAllText(path, "{}");
                    file.Save();
                    TestAssert.Equal("{}", File.ReadAllText(path), "unchanged settings skip write");
                    file.Servers.Clear();
                    file.Save();
                    TestAssert.Equal(0, new McpConfig(ws.Path).Servers.Count, "GUI edits take priority");
                }
            });

            TestRunner.Run("mcp.dpapi_roundtrip", () =>
            {
                using (var ws = new TempWorkspace("mcp-dpapi"))
                {
                    var settings = new McpSettings(ws.Path);
                    settings.Servers.Add(new McpServer {
                        Name = "Sec", Transport = "http", Url = "https://example.org/mcp",
                        Bearer = "bearer-secret-value", ClientId = "client-id",
                        ClientSecret = "client-secret-value", OAuth = true
                    });
                    settings.Servers[0].Validate(ws.Path);
                    settings.Save();
                    var saved = JObject.Parse(File.ReadAllText(Path.Combine(ws.Path, "mcp.json")));
                    // OAuth takes precedence: the unused bearer is omitted, the
                    // clientSecret is DPAPI-protected on disk.
                    TestAssert.True(saved["mcpServers"]["Sec"]["bearer"] == null, "unused bearer omitted");
                    TestAssert.True(SecretProtector.IsProtected((string)saved["mcpServers"]["Sec"]["clientSecret"]),
                        "clientSecret protected on disk");
                    var reloaded = new McpConfig(ws.Path).Servers[0];
                    TestAssert.True(reloaded.Bearer == null, "bearer dropped on load");
                    TestAssert.Equal("client-secret-value", reloaded.ClientSecret, "clientSecret decrypted on load");
                    // Identity is computed from plaintext, so it survives a save.
                    string identityBefore = settings.Servers[0].Identity;
                    TestAssert.Equal(identityBefore, reloaded.Identity, "identity stable across save");

                    // Non-OAuth bearer: protected on disk, decrypted on load.
                    var settings2 = new McpSettings(ws.Path);
                    settings2.Servers.Add(new McpServer {
                        Name = "Plain", Transport = "http", Url = "https://example.org/plain",
                        Bearer = "plain-bearer-value", OAuth = false
                    });
                    settings2.Servers[0].Validate(ws.Path);
                    settings2.Save();
                    var saved2 = JObject.Parse(File.ReadAllText(Path.Combine(ws.Path, "mcp.json")));
                    TestAssert.True(SecretProtector.IsProtected((string)saved2["mcpServers"]["Plain"]["bearer"]),
                        "non-OAuth bearer protected on disk");
                    TestAssert.Equal("plain-bearer-value",
                        new McpConfig(ws.Path).Servers[1].Bearer, "non-OAuth bearer decrypted on load");
                }
            });

            TestRunner.Run("mcp.unreadable_dpapi_keeps_blob", () =>
            {
                using (var ws = new TempWorkspace("mcp-unreadable"))
                {
                    // A dpapi: blob from another user/machine cannot be
                    // decrypted: Unprotect returns it unchanged, so loading
                    // must keep it and flag it instead of dropping it.
                    const string blob = "dpapi:AAAA";
                    File.WriteAllText(Path.Combine(ws.Path, "mcp.json"),
                        (@"{ 'mcpServers': { 'Sec': { 'type':'http','url':'https://example.org/mcp','bearer':'"
                            + blob + @"' } } }").Replace('\'', '"'));
                    var server = new McpConfig(ws.Path).Servers[0];
                    TestAssert.True(server.BearerUnreadable, "undecryptable bearer flagged");
                    TestAssert.Equal(blob, server.Bearer, "original blob kept on load");
                    // A save that actually writes must not destroy the blob:
                    // change the URL so updated != baseline and the file is rewritten.
                    var settings = new McpSettings(ws.Path);
                    settings.Servers[0].Url = "https://example.org/other";
                    settings.Save();
                    var saved = JObject.Parse(File.ReadAllText(Path.Combine(ws.Path, "mcp.json")));
                    TestAssert.Equal("https://example.org/other", (string)saved["mcpServers"]["Sec"]["url"], "save wrote the change");
                    TestAssert.Equal(blob, (string)saved["mcpServers"]["Sec"]["bearer"], "unreadable blob survives save");
                }
            });

            TestRunner.Run("mcp.quote_args", () =>
            {
                string q = "\"", bs = "\\";
                TestAssert.Equal(q + "plain" + q, WindowsCommandLine.QuoteArg("plain"), "no quoting needed");
                TestAssert.Equal(q + "a b" + q, WindowsCommandLine.QuoteArg("a b"), "space quoted");
                TestAssert.Equal(q + "a" + bs + "b" + q, WindowsCommandLine.QuoteArg("a" + bs + "b"), "lone backslash kept");
                TestAssert.Equal(q + "a" + bs + bs + bs + bs + q, WindowsCommandLine.QuoteArg("a" + bs + bs),
                    "trailing backslashes doubled");
                TestAssert.Equal(q + "a" + bs + q + "b" + q, WindowsCommandLine.QuoteArg("a" + q + "b"),
                    "embedded quote escaped");
                TestAssert.Equal(q + "a" + bs + bs + bs + q + "b" + q,
                    WindowsCommandLine.QuoteArg("a" + bs + q + "b"), "backslash before quote doubled");
            });

            TestRunner.Run("mcp.timeout", () =>
            {
                using (var ws = new TempWorkspace("mcp-timeout"))
                {
                    var server = new McpServer { Name = "Demo", Command = Process.GetCurrentProcess().MainModule.FileName,
                        Arguments = new[] { "--mock-mcp" } };
                    server.Validate(ws.Path);
                    using (var client = new McpClient(server))
                    {
                        client.Run(5, client.Discover);
                        try { client.Run(1, () => client.Call("search", "{\"q\":\"hang\"}")); }
                        catch (TimeoutException) { return; }
                        throw new TestFailureException("Expected a timeout");
                    }
                }
            });

            TestRunner.Run("mcp.curl", () =>
            {
                if (!File.Exists(TlsCurlFallback.DefaultCurlPath))
                    throw new TestFailureException("bundled curl.exe missing from the test build");
                string url;
                using (var listener = TestHttpListener.StartLoopback(out url))
                using (var http = new McpHttp())
                using (var timeout = new Timer(_ => http.Dispose(), null, 5000, -1))
                {
                    var worker = new Thread(() => {
                        try
                        {
                            var ctx = listener.GetContext();
                            ctx.Response.Headers["Mcp-Session-Id"] = "abc";
                            Write(ctx.Response, ctx.Request.Headers["Authorization"] + " " + new StreamReader(ctx.Request.InputStream).ReadToEnd());
                        }
                        catch (HttpListenerException) { }
                    }) { IsBackground = true };
                    worker.Start();
                    const string body = "{\"value\":\"a\\\\b\"}";
                    var headers = new Dictionary<string, string> { { "Authorization", "Bearer test" } };
                    http.SendCurl(url, body, "application/json", headers, reader => {
                        TestAssert.Equal("abc", http.Headers["Mcp-Session-Id"], "response headers");
                        TestAssert.Equal("Bearer test " + body, reader.ReadToEnd(), "curl body and headers");
                    });
                }
            });

            TestRunner.Run("mcp.curl_non2xx", () =>
            {
                // A 401 must surface as a status (so Check() and the 401 retry
                // see it), not as a connection failure.
                if (!File.Exists(TlsCurlFallback.DefaultCurlPath))
                    throw new TestFailureException("bundled curl.exe missing from the test build");
                string url;
                using (var listener = TestHttpListener.StartLoopback(out url))
                using (var http = new McpHttp())
                using (var timeout = new Timer(_ => http.Dispose(), null, 5000, -1))
                {
                    var worker = new Thread(() => {
                        try
                        {
                            var ctx = listener.GetContext();
                            ctx.Response.StatusCode = 401;
                            Write(ctx.Response, "unauthorized");
                        }
                        catch (HttpListenerException) { }
                    }) { IsBackground = true };
                    worker.Start();
                    http.SendCurl(url, "{}", "application/json", new Dictionary<string, string>(),
                        reader => { TestAssert.Equal("unauthorized", reader.ReadToEnd(), "error body"); });
                    TestAssert.Equal(401, http.Status, "401 surfaced as a status");
                    try { http.Check(); throw new TestFailureException("Expected Check() to throw"); }
                    catch (IOException ex) { TestAssert.True(ex.Message.Contains("401"), ex.Message); }
                }
            });

            TestRunner.Run("mcp.curl_bom", () =>
            {
                // With Console.InputEncoding = Encoding.UTF8 (the CLI default),
                // the curl --config pipe must still parse: the config no
                // longer travels through Process.StandardInput.
                if (!File.Exists(TlsCurlFallback.DefaultCurlPath))
                    throw new TestFailureException("bundled curl.exe missing from the test build");
                string url;
                var savedEncoding = Console.InputEncoding;
                Console.InputEncoding = Encoding.UTF8;
                try
                {
                    using (var listener = TestHttpListener.StartLoopback(out url))
                    using (var http = new McpHttp())
                    using (var timeout = new Timer(_ => http.Dispose(), null, 5000, -1))
                    {
                        var worker = new Thread(() => {
                            try
                            {
                                var ctx = listener.GetContext();
                                Write(ctx.Response, "ok");
                            }
                            catch (HttpListenerException) { }
                        }) { IsBackground = true };
                        worker.Start();
                        http.SendCurl(url, "{}", "application/json", new Dictionary<string, string>(),
                            reader => { TestAssert.Equal("ok", reader.ReadToEnd(), "body"); });
                        TestAssert.Equal(200, http.Status, "curl parsed the config without a BOM");
                    }
                }
                finally { Console.InputEncoding = savedEncoding; }
            });

            TestRunner.Run("mcp.http", () => Remote("2099-01-01"));
            TestRunner.Run("mcp.missing_version", () => Remote(null));
            TestRunner.Run("mcp.blank_version", () => Remote("  "));
            TestRunner.Run("mcp.oauth", () => OAuth(true));
            TestRunner.Run("mcp.oauth_cancel", () => OAuth(true, true));
            TestRunner.Run("mcp.oauth_manual_registration", () => OAuth(false));
        }

        private static void Write(HttpListenerResponse response, string data)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(data);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.OutputStream.Flush();
            response.Close();
        }

        private static void Remote(string version)
        {
            bool invalid = string.IsNullOrWhiteSpace(version);
            string url;
            using (var ws = new TempWorkspace("mcp-http"))
            using (var listener = TestHttpListener.StartLoopback(out url))
            {
                var server = new McpServer { Name = "Mock", Transport = "http", Url = url + "/mcp", Bearer = "test" };
                server.Validate(ws.Path);
                Exception failure = null;
                var worker = new Thread(() => {
                    try
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            var ctx = listener.GetContext();
                            TestAssert.Equal("/mcp", ctx.Request.Url.AbsolutePath, "endpoint");
                            TestAssert.Equal("Bearer test", ctx.Request.Headers["Authorization"], "token");
                            if (i > 0)
                            {
                                TestAssert.Equal("abc", ctx.Request.Headers["Mcp-Session-Id"], "session");
                                TestAssert.Equal(version, ctx.Request.Headers["MCP-Protocol-Version"], "negotiated version");
                            }
                            var reply = Reply(JObject.Parse(new StreamReader(ctx.Request.InputStream).ReadToEnd()));
                            if (reply == null)
                            {
                                ctx.Response.StatusCode = 202;
                                ctx.Response.Close();
                                continue;
                            }
                            if (i == 0)
                            {
                                if (version == null) ((JObject)reply["result"]).Remove("protocolVersion");
                                else reply["result"]["protocolVersion"] = version;
                                ctx.Response.Headers["Mcp-Session-Id"] = "abc";
                                Write(ctx.Response, reply.ToString(Formatting.None));
                                if (invalid) return;
                            }
                            else
                            {
                                ctx.Response.ContentType = "text/event-stream";
                                Write(ctx.Response, "event: message\ndata: " + reply.ToString(Formatting.None) + "\n\n");
                            }
                        }
                    }
                    catch (Exception ex) { failure = ex; }
                }) { IsBackground = true };
                worker.Start();
                using (var client = new McpClient(server))
                {
                    try
                    {
                        if (invalid)
                        {
                            try { client.Run(5, client.Discover); }
                            catch (IOException ex)
                            {
                                TestAssert.True(ex.Message.Contains("protocol version"), ex.Message);
                                return;
                            }
                            throw new TestFailureException("Accepted an empty protocol version");
                        }
                        TestAssert.Equal(2, client.Run(5, client.Discover).Count, "discovery");
                        JObject result = client.Run(5, () => client.Call("search", "{\"q\":\"two\"}"));
                        TestAssert.Equal("called search two", (string)result["content"][0]["text"], "reply");
                    }
                    finally { if (failure != null) throw failure; }
                }
            }
        }

        private static void OAuth(bool automatic, bool cancel = false)
        {
            string url;
            using (var ws = new TempWorkspace("mcp-auth"))
            using (var listener = TestHttpListener.StartLoopback(out url))
            {
                var server = new McpServer { Name = "Mock", Transport = "http", Url = url + "/mcp", OAuth = true };
                server.Validate(ws.Path);
                var auth = new McpOAuth(server);
                string registeredRedirect = null;
                var worker = new Thread(() => {
                    try
                    {
                        for (int i = 0; i < (automatic ? 5 : 2); i++)
                        {
                            var ctx = listener.GetContext();
                            string body = new StreamReader(ctx.Request.InputStream).ReadToEnd();
                            object result;
                            switch (ctx.Request.Url.AbsolutePath)
                            {
                                case "/.well-known/oauth-protected-resource/mcp":
                                    result = new { resource = server.Url, authorization_servers = new[] { url } }; break;
                                case "/.well-known/oauth-authorization-server":
                                    result = new { issuer = url, authorization_endpoint = url + "/login", token_endpoint = url + "/token",
                                        registration_endpoint = automatic ? url + "/register" : null, code_challenge_methods_supported = new[] { "S256" } }; break;
                                case "/register":
                                    registeredRedirect = (string)JObject.Parse(body)["redirect_uris"][0];
                                    result = new { client_id = "test" };
                                    break;
                                default:
                                    result = new { access_token = body.Contains("refresh_token=refresh") ? "renewed" :
                                        body.Contains("code_verifier=") && body.Contains("code=demo") ? "original" : "bad", refresh_token = "refresh" };
                                    break;
                            }
                            Write(ctx.Response, JsonConvert.SerializeObject(result));
                        }
                    }
                    catch (Exception) { }
                }) { IsBackground = true };
                worker.Start();
                if (!automatic)
                {
                    try { auth.Authenticate(login => { throw new TestFailureException("Unexpected browser launch"); }); }
                    catch (McpOAuth.RegistrationRequired) { return; }
                    throw new TestFailureException("Expected a request for manual registration");
                }
                if (cancel)
                {
                    using (var stop = new CancellationTokenSource())
                    {
                        try { new McpOAuth(server, stop.Token).Authenticate(login => ThreadPool.QueueUserWorkItem(_ => {
                            Thread.Sleep(150);
                            stop.Cancel();
                        })); }
                        catch (OperationCanceledException)
                        {
                            TestAssert.True(!auth.HasCredentials(), "canceled login saved no credentials");
                            return;
                        }
                        throw new TestFailureException("Expected cancellation");
                    }
                }
                auth.Authenticate(login => {
                    string state = "", redirect = "";
                    foreach (string pair in new Uri(login).Query.Substring(1).Split('&'))
                    {
                        if (pair.StartsWith("state=")) state = pair.Substring(6);
                        if (pair.StartsWith("redirect_uri=")) redirect = Uri.UnescapeDataString(pair.Substring(13));
                    }
                    TestAssert.Equal(registeredRedirect, redirect, "registered callback");
                    TestAssert.Contains(login, "client_id=test", "registered client");
                    TestAssert.Contains(login, "code_challenge_method=S256", "PKCE method");
                    TestAssert.True(System.Text.RegularExpressions.Regex.IsMatch(login,
                        @"[?&]code_challenge=[A-Za-z0-9_-]{43}(&|$)"), "base64url PKCE challenge");
                    var req = WebRequest.Create(redirect + "?state=" + state + "&code=demo");
                    req.BeginGetResponse(ar => { try { req.EndGetResponse(ar).Close(); } catch (WebException) { } }, null);
                });
                string path = Path.Combine(ws.Path, "mcp-oauth-tokens.json");
                var store = JObject.Parse(File.ReadAllText(path));
                TestAssert.Equal("original", SecretProtector.Unprotect((string)store["Mock"]["access_token"]),
                    "DPAPI-protected access token");
                var second = new McpServer { Name = "Other", Transport = "http", Url = url + "/other", OAuth = true };
                second.Validate(ws.Path);
                var other = new McpOAuth(second);
                store["Other"] = store["Mock"].DeepClone();
                store["Other"]["identity"] = second.Identity;
                store["Other"]["access_token"] = "independent";
                File.WriteAllText(path, store.ToString());

                TestAssert.Equal("original", auth.Token(), "stored token");
                TestAssert.Equal("renewed", auth.Token("original"), "refresh");
                TestAssert.Equal("renewed", new McpOAuth(server).Token(), "refresh persisted");
                TestAssert.Equal("independent", other.Token(), "other token survives refresh");
                server.Url = url + "/changed";
                TestAssert.True(!auth.HasCredentials(), "different endpoint cannot reuse credentials");
                server.Url = url + "/mcp";
                auth.SignOut();
                TestAssert.True(!auth.HasCredentials(), "signed out");
                TestAssert.Equal("independent", other.Token(), "other token survives sign-out");
                other.SignOut();
                TestAssert.True(!File.Exists(path), "empty store removed");
            }
        }

        private static TempWorkspace PackageWorkspace()
        {
            TempWorkspace ws = new TempWorkspace("mcp-cli-run");
            string srcExe = ToolClient.ProductExe("SuperSimpleAgentCLI.exe");
            string srcJson = ToolClient.ProductExe("Newtonsoft.Json.dll");
            string srcRules = ToolClient.ProductExe("guardrules.json");
            if (!File.Exists(srcExe))
                throw new TestFailureException("SuperSimpleAgentCLI.exe not packaged: " + srcExe);
            File.Copy(srcExe, Path.Combine(ws.Path, "SuperSimpleAgentCLI.exe"), true);
            if (File.Exists(srcJson))
                File.Copy(srcJson, Path.Combine(ws.Path, "Newtonsoft.Json.dll"), true);
            if (!File.Exists(srcRules))
                throw new TestFailureException("guardrules.json not packaged: " + srcRules);
            File.Copy(srcRules, Path.Combine(ws.Path, "guardrules.json"), true);
            return ws;
        }

        private static void WriteIni(string dir, string llmServer, string tools)
        {
            File.WriteAllText(Path.Combine(dir, "LLMSettings.ini"),
                "[System]\r\n" +
                "apikey=test-key\r\n" +
                "llmserver=" + llmServer + "\r\n" +
                "model=test-model\r\n" +
                "sysprompt=\"You are a test assistant.\"\r\n" +
                "contextWindowSize=0\r\n" +
                "streamstalltimeout=120\r\n" +
                "requesttimeout=300\r\n" +
                "[Tools]\r\n" +
                "tools=" + tools + "\r\n" +
                "toolsrequiringapproval=\r\n" +
                "autoreviewenabled=0\r\n" +
                "[Appearance]\r\n" +
                "assistantname=LLM\r\n" +
                "markdownparsing=0\r\n" +
                "[RAG]\r\n" +
                "ragenabled=0\r\n",
                Encoding.UTF8);
        }
    }
}
