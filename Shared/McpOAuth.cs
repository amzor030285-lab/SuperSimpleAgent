using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal sealed class McpOAuth
{
    private readonly McpServer server;
    private readonly string path;
    private readonly CancellationToken cancellation;
    private readonly McpHttp http = new McpHttp();

    public McpOAuth(McpServer server, CancellationToken cancellation = default(CancellationToken))
    {
        this.cancellation = cancellation;
        this.server = server;
        path = Path.Combine(Path.GetDirectoryName(server.DirectoryPath), "mcp-oauth-tokens.json");
    }

    // The GUI and independent CLI sessions share one file. Serialize refreshes as well
    // as writes because a provider can rotate a refresh token after a single use.
    private T WithStore<T>(Func<JObject, T> action)
    {
        using (var mutex = new System.Threading.Mutex(false, @"Local\SSA-MCP-" + McpServer.Hash(path.ToUpperInvariant())))
        {
            try
            {
                var waited = Stopwatch.StartNew();
                while (!mutex.WaitOne(100))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (waited.Elapsed.TotalSeconds > 30)
                        throw new IOException("MCP token store is busy; try again shortly.");
                }
            }
            catch (System.Threading.AbandonedMutexException) { } // We now own the mutex.
            try { return action(ReadStore()); }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private JObject ReadStore()
    {
        if (!File.Exists(path)) return new JObject();
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        using (var text = new StreamReader(file))
        using (var json = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None })
            return JObject.Load(json);
    }

    private void SaveStore(JObject store)
    {
        if (store.HasValues)
            AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(store.ToString(Formatting.Indented)));
        else File.Delete(path);
    }

    private JObject Entry(JObject store)
    {
        var entry = store[server.Name] as JObject;
        return (string)entry?["identity"] == server.Identity ? entry : null;
    }

    internal sealed class RegistrationRequired : IOException
    {
        public RegistrationRequired() : base("Set clientId for this server in mcp.json to a registered client ID or client metadata URL, then reopen Options.") { }
    }

    public bool HasCredentials()
    {
        var entry = Entry(ReadStore());
        if (entry == null) return false;
        string access = SecretProtector.Unprotect((string)entry["access_token"]);
        // Unprotect returns the dpapi: blob unchanged when decryption fails
        // (different user, lost master key): treat that as signed out.
        return !string.IsNullOrEmpty(access) && !SecretProtector.IsProtected(access);
    }

    public void SignOut()
    {
        WithStore(store => {
            if (Entry(store) != null && store.Remove(server.Name)) SaveStore(store);
            return true;
        });
    }

    private static string Base64UrlEncode(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string RandomKey()
    {
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        return Base64UrlEncode(bytes);
    }

    private static string CreateChallenge(string verifier)
    {
        using (var sha = SHA256.Create())
            return Base64UrlEncode(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
    }

    private static string Form(Dictionary<string, string> fields)
    {
        return string.Join("&", fields.Where(p => !string.IsNullOrEmpty(p.Value))
            .Select(p => p.Key + "=" + Uri.EscapeDataString(p.Value)));
    }

    private JObject Discover(Uri uri, string kind)
    {
        string origin = uri.GetLeftPart(UriPartial.Authority);
        string path = uri.AbsolutePath.TrimEnd('/');
        try { return http.Json(origin + "/.well-known/" + kind + path); }
        catch (IOException)
        {
            if (http.Status != 404 || path == "") throw;
            return http.Json(origin + "/.well-known/" + kind);
        }
    }

    private JObject ResourceMetadata(Uri resource)
    {
        try { return Discover(resource, "oauth-protected-resource"); }
        catch (IOException)
        {
            // Some servers publish a nonstandard metadata path in the bearer challenge.
            var probe = http;
            probe.Send(resource.AbsoluteUri, null, null, new Dictionary<string, string> { { "Accept", "text/event-stream" } }, reader => { });
            var match = RegexMatch(probe.Headers["WWW-Authenticate"] ?? "", @"\bresource_metadata=""([^""]+)""");
            if (probe.Status != 401 || !match.Success) throw;
            return http.Json(match.Groups[1].Value);
        }
    }

    private static System.Text.RegularExpressions.Match RegexMatch(string input, string pattern)
    {
        return System.Text.RegularExpressions.Regex.Match(input, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    // A public native client. An HTTPS client ID can point to a published metadata document.
    public void Authenticate(Action<string> openBrowser)
    {
        using (cancellation.Register(http.Dispose))
        {
            cancellation.ThrowIfCancellationRequested();
            try { SignIn(openBrowser); }
            catch
            {
                cancellation.ThrowIfCancellationRequested();
                throw;
            }
        }
    }

    private sealed class AuthorizationServer
    {
        public string Resource, Scope, Issuer, RegistrationEndpoint;
        public Uri Login, TokenEndpoint;
        public bool RequireIssuer;
    }

    private AuthorizationServer DiscoverAuthorizationServer()
    {
        Uri resource = McpHttp.Endpoint(server.Url);
        JObject metadata = ResourceMetadata(resource);
        Uri audience = McpHttp.Endpoint((string)metadata["resource"]);
        if (audience.GetLeftPart(UriPartial.Authority) != resource.GetLeftPart(UriPartial.Authority) ||
            !(resource.AbsolutePath + "/").StartsWith(audience.AbsolutePath.TrimEnd('/') + "/", StringComparison.Ordinal))
            throw new IOException("OAuth resource mismatch.");

        JArray authServers = metadata["authorization_servers"] as JArray;
        if (authServers == null || authServers.Count == 0)
            throw new IOException("OAuth metadata names no authorization server.");
        string issuer = (string)authServers[0];
        Uri authority = McpHttp.Endpoint(issuer);
        if (resource.Scheme == "https" && authority.Scheme != "https")
            throw new IOException("An HTTPS resource requires an HTTPS issuer.");

        JObject auth;
        try { auth = Discover(authority, "oauth-authorization-server"); }
        catch (IOException) { auth = http.Json(issuer.TrimEnd('/') + "/.well-known/openid-configuration"); }
        if ((string)auth["issuer"] != issuer)
            throw new IOException("OAuth issuer mismatch.");
        JArray methods = auth["code_challenge_methods_supported"] as JArray;
        if (methods == null || !methods.Values<string>().Contains("S256"))
            throw new IOException("OAuth server does not advertise S256 PKCE support.");

        Uri login = McpHttp.Endpoint((string)auth["authorization_endpoint"]);
        Uri token = McpHttp.Endpoint((string)auth["token_endpoint"]);
        if (authority.Scheme == "https" && (login.Scheme != "https" || token.Scheme != "https"))
            throw new IOException("An HTTPS issuer requires HTTPS endpoints.");

        string scope = server.Scope;
        if (string.IsNullOrEmpty(scope) && metadata["scopes_supported"] is JArray)
            scope = string.Join(" ", (metadata["scopes_supported"] as JArray).Values<string>());

        return new AuthorizationServer {
            Resource = (string)metadata["resource"],
            Scope = scope,
            Issuer = issuer,
            RequireIssuer = (bool?)auth["authorization_response_iss_parameter_supported"] == true,
            Login = login,
            TokenEndpoint = token,
            RegistrationEndpoint = (string)auth["registration_endpoint"]
        };
    }

    private string RegisterClient(string endpoint, string redirect)
    {
        if (string.IsNullOrEmpty(endpoint)) throw new RegistrationRequired();
        string body = JsonConvert.SerializeObject(new {
            client_name = "SuperSimpleAgent",
            redirect_uris = new[] { redirect },
            grant_types = new[] { "authorization_code", "refresh_token" },
            response_types = new[] { "code" },
            token_endpoint_auth_method = "none"
        });

        string id = null;
        http.Send(endpoint, body, "application/json", new Dictionary<string, string>(), reader => {
            if (http.Status == 401 || http.Status == 403 || http.Status == 405)
                throw new RegistrationRequired();
            http.Check();
            id = (string)JObject.Parse(reader.ReadToEnd())["client_id"];
        });
        if (string.IsNullOrEmpty(id)) throw new IOException("Registration returned no client ID.");
        return id;
    }

    private void SignIn(Action<string> openBrowser)
    {
        var auth = DiscoverAuthorizationServer();
        var listener = new TcpListener(IPAddress.Loopback, server.CallbackPort);
        listener.Start();
        try
        {
            string redirect = "http://" + listener.LocalEndpoint + "/callback";
            string clientId = server.ClientId;
            if (string.IsNullOrWhiteSpace(clientId))
                clientId = RegisterClient(auth.RegistrationEndpoint, redirect);
            string verifier = RandomKey();
            string state = RandomKey();
            string query = Form(new Dictionary<string, string> {
                ["response_type"] = "code",
                ["client_id"] = clientId,
                ["redirect_uri"] = redirect,
                ["state"] = state,
                ["resource"] = auth.Resource,
                ["scope"] = auth.Scope,
                ["code_challenge"] = CreateChallenge(verifier),
                ["code_challenge_method"] = "S256"
            });

            cancellation.ThrowIfCancellationRequested();
            openBrowser(auth.Login.AbsoluteUri + (auth.Login.Query == "" ? "?" : "&") + query);
            string code = Callback(listener, state, auth.Issuer, auth.RequireIssuer);

            var saved = new JObject {
                ["client_id"] = clientId,
                ["endpoint"] = auth.TokenEndpoint.AbsoluteUri,
                ["resource"] = auth.Resource
            };
            WithStore(store => Exchange(store, saved, new Dictionary<string, string> {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirect,
                ["code_verifier"] = verifier
            }));
        }
        finally { listener.Stop(); }
    }

    private string Callback(TcpListener listener, string state, string issuer, bool requireIssuer)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed.TotalMinutes < 3)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!listener.Pending()) { cancellation.WaitHandle.WaitOne(100); continue; }
            using (var socket = listener.AcceptTcpClient())
            using (cancellation.Register(socket.Close))
            {
                socket.ReceiveTimeout = 3000;
                var stream = socket.GetStream();
                string line;
                var reader = new StreamReader(stream);
                try { line = reader.ReadLine(); }
                catch (IOException) { continue; } // Stray or timed-out connection: keep waiting.
                // Drain the remaining request headers before closing, so the
                // browser does not get a TCP RST from unread received data.
                try { string header; while ((header = reader.ReadLine()) != null && header.Length > 0) { } } catch (IOException) { }
                if (line == null || !line.StartsWith("GET /callback?") || line.IndexOf(' ') < 0) continue;
                var fields = new Dictionary<string, string>();
                foreach (string part in line.Split(' ')[1].Substring("/callback?".Length).Split('&'))
                {
                    string[] pair = part.Split(new[] { '=' }, 2);
                    if (pair.Length == 2) fields[pair[0]] = Uri.UnescapeDataString(pair[1].Replace('+', ' '));
                }
                if (!fields.ContainsKey("state") || fields["state"] != state) continue;
                if ((requireIssuer || fields.ContainsKey("iss")) && (!fields.ContainsKey("iss") || fields["iss"] != issuer))
                    throw new IOException("OAuth response issuer mismatch.");
                byte[] result = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\n\r\nReturn to SuperSimpleAgent to check sign-in.");
                stream.Write(result, 0, result.Length);
                if (!fields.ContainsKey("code")) throw new IOException("Authorization declined.");
                return fields["code"];
            }
        }
        throw new TimeoutException("MCP authentication timed out.");
    }

    private string Exchange(JObject store, JObject saved, Dictionary<string, string> fields)
    {
        if (SecretProtector.IsProtected(server.ClientSecret))
            throw new IOException("Client secret could not be decrypted; re-enter it in MCP settings.");
        fields["client_id"] = (string)saved["client_id"];
        fields["client_secret"] = server.ClientSecret;
        fields["resource"] = (string)saved["resource"];
        JObject reply = http.Json((string)saved["endpoint"], Form(fields));
        cancellation.ThrowIfCancellationRequested();
        string token = (string)reply["access_token"];
        if (string.IsNullOrEmpty(token)) throw new IOException("OAuth returned no access token.");
        saved["identity"] = server.Identity;
        // Tokens are DPAPI-protected on disk; plaintext only in memory.
        saved["access_token"] = SecretProtector.Protect(token);
        JValue refreshToken = reply["refresh_token"] as JValue;
        if (refreshToken != null && !string.IsNullOrEmpty(refreshToken.Value as string))
            saved["refresh_token"] = SecretProtector.Protect(refreshToken.Value as string);
        saved["expires_at"] = DateTime.UtcNow.AddSeconds((long?)reply["expires_in"] ?? 3600).ToString("o");
        if (saved.Parent == null) store[server.Name] = saved;
        SaveStore(store);
        return token;
    }

    public string Token(string rejected = null)
    {
        return WithStore(store => {
            JObject saved = Entry(store);
            if (saved == null) throw new InvalidOperationException("Authenticate in MCP settings first.");
            string access = SecretProtector.Unprotect((string)saved["access_token"]);
            if (SecretProtector.IsProtected(access))
                throw new InvalidOperationException("Authenticate in MCP settings first.");
            DateTimeOffset expires;
            string rawExpires = (string)saved["expires_at"];
            if (rawExpires == null || !DateTimeOffset.TryParse(rawExpires, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out expires))
                expires = DateTimeOffset.MinValue;
            if (!string.IsNullOrEmpty(access) && access != rejected && expires > DateTimeOffset.UtcNow.AddSeconds(30))
                return access;
            string refresh = SecretProtector.Unprotect((string)saved["refresh_token"]);
            if (string.IsNullOrEmpty(refresh) || SecretProtector.IsProtected(refresh))
                throw new IOException("Sign in again in MCP settings.");
            return Exchange(store, saved, new Dictionary<string, string> {
                { "grant_type", "refresh_token" }, { "refresh_token", refresh }
            });
        });
    }
}
