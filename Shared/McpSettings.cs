using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// Writes mcp.json. The baseline and Identity are always computed from the
// plaintext in-memory servers; DPAPI protection is applied only to a copy
// of the serialized document at write time, never to the Servers themselves.
internal sealed class McpSettings : McpConfig
{
    private string baseline;

    public McpSettings(string dataRoot) : base(dataRoot)
    {
        baseline = Serialize();
    }

    private string Serialize()
    {
        var entries = new JObject();
        foreach (var server in Servers)
        {
            var fields = new JObject();
            if (server.Transport == "stdio")
            {
                fields["command"] = server.Command;
                if (server.Arguments.Length > 0) fields["args"] = JArray.FromObject(server.Arguments);
                if (server.Environment.Count > 0) fields["env"] = JObject.FromObject(server.Environment);
            }
            else
            {
                fields["type"] = server.Transport;
                fields["url"] = server.Url;
                if (server.Headers.Count > 0) fields["headers"] = JObject.FromObject(server.Headers);
                if (server.Bearer != null) fields["bearer"] = server.Bearer;
                if (server.OAuth)
                {
                    fields["oauth"] = true;
                    if (server.ClientId != null) fields["clientId"] = server.ClientId;
                    if (server.ClientSecret != null) fields["clientSecret"] = server.ClientSecret;
                    if (server.Scope != null) fields["scope"] = server.Scope;
                    if (server.CallbackPort != 0) fields["callbackPort"] = server.CallbackPort;
                }
            }
            if (server.Extra != null)
                foreach (var item in server.Extra) fields.Add(item.Key, item.Value);
            entries.Add(server.Name, fields);
        }
        document["mcpServers"] = entries;
        return document.ToString(Formatting.Indented) + Environment.NewLine;
    }

    public void Save()
    {
        string updated = Serialize();
        if (updated == baseline) return;
        // Protect secrets on a copy of the serialized document only.
        JObject copy = JObject.Parse(updated);
        var servers = copy["mcpServers"] as JObject;
        if (servers != null)
        {
            foreach (JProperty entry in servers.Properties())
            {
                JObject fields = entry.Value as JObject;
                if (fields == null) continue;
                string bearer = (string)fields["bearer"];
                if (!string.IsNullOrEmpty(bearer)) fields["bearer"] = SecretProtector.Protect(bearer);
                string clientSecret = (string)fields["clientSecret"];
                if (!string.IsNullOrEmpty(clientSecret)) fields["clientSecret"] = SecretProtector.Protect(clientSecret);
            }
        }
        AtomicFile.WriteAllBytes(path, Encoding.UTF8.GetBytes(copy.ToString(Formatting.Indented) + Environment.NewLine));
        baseline = updated;
    }
}
