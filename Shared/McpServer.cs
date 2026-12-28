using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

[JsonObject(MemberSerialization.OptIn)]
internal sealed class McpServer
{
    [JsonProperty("name")] public string Name;
    [JsonProperty("type")] public string Transport = "stdio";
    [JsonProperty("command")] public string Command;
    [JsonProperty("args")] public string[] Arguments = new string[0];
    [JsonProperty("env")] public Dictionary<string, string> Environment = new Dictionary<string, string>();
    [JsonProperty("url")] public string Url;
    [JsonProperty("headers")] public Dictionary<string, string> Headers = new Dictionary<string, string>();
    [JsonProperty("bearer")] public string Bearer;
    [JsonProperty("oauth")] public bool OAuth;
    [JsonProperty("clientId")] public string ClientId;
    [JsonProperty("clientSecret")] public string ClientSecret;
    [JsonProperty("scope")] public string Scope;
    [JsonProperty("callbackPort")] public int CallbackPort;
    public string DirectoryPath;

    // Set by McpConfig when a DPAPI blob cannot be decrypted (different
    // user/machine): the field keeps the original blob so a save does not
    // silently destroy it, but it must never be sent as a secret.
    public bool BearerUnreadable;
    public bool ClientSecretUnreadable;

    [JsonExtensionData] public IDictionary<string, JToken> Extra = new Dictionary<string, JToken>();

    public void Validate(string root)
    {
        if (string.IsNullOrEmpty(Name) || Name.Length > 32)
            throw new FormatException("Server names must be 1-32 characters long.");
        if (!Regex.IsMatch(Name, @"\A[A-Za-z0-9_-]+\z"))
            throw new FormatException("Use only A-Z, a-z, 0-9, hyphens and underscores.");
        if (Name.Contains("__") || Name.EndsWith("_"))
            throw new FormatException("Avoid double or trailing underscores in server names.");
        if (Transport == "stdio")
        {
            if (string.IsNullOrWhiteSpace(Command) || Arguments == null || Environment == null)
                throw new FormatException("Specify an executable, argument array and environment object.");
            // Drop transport-irrelevant fields so Identity matches what
            // McpSettings.Serialize() writes for a stdio server.
            Url = null;
            Headers = new Dictionary<string, string>();
            Bearer = null;
            OAuth = false;
            ClientId = null;
            ClientSecret = null;
            Scope = null;
            CallbackPort = 0;
        }
        else
        {
            if (Transport != "http")
                throw new FormatException("Unknown MCP transport.");
            McpHttp.Endpoint(Url);
            if (Arguments == null) Arguments = new string[0];
            if (Environment == null) Environment = new Dictionary<string, string>();
            // Keep hand-edited and GUI-edited configurations equivalent for the cache key.
            if (OAuth || Bearer == "") Bearer = null;
            if (string.IsNullOrWhiteSpace(ClientId)) ClientId = null;
            if (ClientId == null || ClientSecret == "") ClientSecret = null;
            if (Scope == "") Scope = null;
            if (!OAuth)
            {
                ClientId = null;
                ClientSecret = null;
                Scope = null;
                CallbackPort = 0;
            }
            if (OAuth && (CallbackPort < 0 || CallbackPort > 65535))
                throw new FormatException("OAuth callback port must be between 0 and 65535.");
            if (Headers == null)
                throw new FormatException("Invalid headers.");
        }
        DirectoryPath = Path.Combine(root, "MCP");
    }

    internal static string Hash(string value)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
    }

    // Bind cached tools and OAuth credentials to the server configuration.
    // Computed from the in-memory (plaintext) server only: callers must
    // Unprotect bearer/clientSecret before Validate/Identity (see McpConfig).
    public string Identity
    {
        get
        {
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            string config = JsonConvert.SerializeObject(this, settings);
            return Hash(config).Substring(0, 24);
        }
    }

    public string CachePath
    {
        get { return Path.Combine(DirectoryPath, Name + "-" + Identity + ".json"); }
    }

    public string ToolId(string tool)
    {
        string prefix = Name + "__";
        return prefix + (prefix.Length + tool.Length <= 64 && Regex.IsMatch(tool, @"\A[A-Za-z0-9_-]+\z")
            ? tool : Hash(tool).Substring(0, 30));
    }

    public JArray Cached()
    {
        string path = CachePath;
        if (!File.Exists(path)) return new JArray();
        try
        {
            // A corrupt or hand-edited cache behaves like a missing one, so
            // discovery runs instead of the server being disabled.
            return JObject.Parse(File.ReadAllText(path))["tools"] as JArray ?? new JArray();
        }
        catch (Exception)
        {
            return new JArray();
        }
    }
}
