using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Keep the portable file format separate from the serialized server identity used for caches and OAuth.
internal class McpConfig
{
    protected readonly string path;
    protected readonly JObject document;
    public readonly List<McpServer> Servers = new List<McpServer>();

    public McpConfig(string dataRoot)
    {
        path = Path.Combine(dataRoot, "mcp.json");
        if (!File.Exists(path))
        {
            document = new JObject();
            return;
        }
        using (var reader = new JsonTextReader(File.OpenText(path)) { DateParseHandling = DateParseHandling.None })
        {
            document = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new FormatException("Unexpected content after mcp.json.");
        }
        var entries = document["mcpServers"] as JObject;
        if (entries == null) throw new FormatException("Expected an mcpServers object.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries.Properties())
        {
            if (!names.Add(entry.Name)) throw new FormatException("Duplicate MCP server: " + entry.Name);
            var values = entry.Value as JObject;
            if (values == null) throw new FormatException("Invalid MCP server: " + entry.Name);
            var server = values.ToObject<McpServer>();
            server.Name = entry.Name;
            server.Transport = (string)values["type"] ?? (server.Url == null ? "stdio" : "http");
            // Secrets are stored DPAPI-protected (dpapi:...) when written by the
            // GUI. Decrypt in memory before Validate/Identity so the cache key
            // and OAuth entry match regardless of how the file was written.
            // Unprotect(null) returns "" (not null), which would change the
            // Identity of servers that never had a secret; keep nulls null.
            if (server.Bearer != null) server.Bearer = SecretProtector.Unprotect(server.Bearer);
            if (server.ClientSecret != null) server.ClientSecret = SecretProtector.Unprotect(server.ClientSecret);
            // Unprotect returns the blob unchanged when DPAPI cannot decrypt
            // (different user/machine). Keep the blob so a save does not
            // destroy it, but flag it: callers must not send it as a secret.
            if (SecretProtector.IsProtected(server.Bearer)) server.BearerUnreadable = true;
            if (SecretProtector.IsProtected(server.ClientSecret)) server.ClientSecretUnreadable = true;
            server.Validate(dataRoot);
            Servers.Add(server);
        }
    }
}
