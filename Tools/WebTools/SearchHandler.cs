using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;

namespace WebTools
{
    public static class SearchHandler
    {
        // Delegate for parsing search results from raw response
        private delegate string ResultParser(string response, out int exitCode);

        // Generic search template - GET via curl, then parse/truncate like the other engines
        private static string ExecuteSearch(string url, ResultParser parser, out int exitCode, int maxSearchResults, params string[] headers)
        {
            string response = "";

            try
            {
                // Bound each engine so one hung host cannot stall the chain.
                response = CurlHelper.Execute(url, out exitCode, combineErrorOutput: false,
                    connectTimeoutSeconds: 10, maxTimeSeconds: 20, extraHeaders: headers);
            }
            catch (Exception ex)
            {
                // Empty output lets the next engine in the chain run.
                exitCode = -1;
                return "";
            }

            return FinalizeSearch(response, parser, out exitCode, maxSearchResults);
        }

        // Shared parse + line truncate used by GET engines and Firecrawl POST
        private static string FinalizeSearch(string response, ResultParser parser, out int exitCode, int maxSearchResults)
        {
            if (string.IsNullOrWhiteSpace(response))
            {
                exitCode = -1;
                return "";
            }

            try
            {
                string parsed = parser(response, out exitCode);

                string[] lines = parsed.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (maxSearchResults > 0 && lines.Length > maxSearchResults)
                    parsed = string.Join("\n", lines, 0, maxSearchResults) + "\n";

                return parsed;
            }
            catch
            {
                exitCode = -1;
                return "";
            }
        }

        // Searches the web with DuckDuckGo
        public static string RunDDGSearch(string query, int maxSearchResults, out int exitCode)
        {
            string url = "https://duckduckgo.com/html/?q=" + HttpUtility.UrlEncode(query);
            return ExecuteSearch(url, ParseDDGResults, out exitCode, maxSearchResults,
                "Accept: text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                "Accept-Language: en-US,en;q=0.5");
        }

        // Parses DuckDuckGo HTML results
        private static string ParseDDGResults(string html, out int exitCode)
        {
            exitCode = 0;

            // Parse result snippets
            Regex snippetRegex = new Regex("<a class=\"result__snippet\" href=\"([^\"]+)\">(.+?)</a>", RegexOptions.IgnoreCase);
            Regex htmlTagRegex = new Regex("<[^>]+>");
            Regex uddgRegex = new Regex("uddg=([^&]+)");

            MatchCollection matches = snippetRegex.Matches(html);
            StringBuilder results = new StringBuilder();

            foreach (Match match in matches)
            {
                string href = match.Groups[1].Value;
                string snippet = match.Groups[2].Value;

                // Remove HTML tags from snippet
                snippet = htmlTagRegex.Replace(snippet, "");

                // Extract the actual URL from the uddg parameter
                Match urlMatch = uddgRegex.Match(href);
                if (urlMatch.Success)
                {
                    string fixedUrl = HttpUtility.UrlDecode(urlMatch.Groups[1].Value);

                    // Skip ads (URLs containing duckduckgo.com/y.js are ad tracking links)
                    if (!fixedUrl.Contains("duckduckgo.com/y.js"))
                    {
                        results.AppendLine(fixedUrl + " : " + snippet);
                    }
                }
            }

            return results.ToString();
        }

        // Searches the web with Wiby using their JSON API
        public static string RunWibySearch(string query, int maxSearchResults, out int exitCode)
        {
            string url = "https://wiby.me/json/?q=" + HttpUtility.UrlEncode(query);
            return ExecuteSearch(url, ParseWibyResults, out exitCode, maxSearchResults);
        }

        // Parses Wiby JSON results (array at root level)
        private static string ParseWibyResults(string json, out int exitCode)
        {
            exitCode = 0;

            JArray resultsArray = JArray.Parse(json);

            StringBuilder results = new StringBuilder();
            if (resultsArray == null || resultsArray.Count == 0)
            {
                return "";
            }

            foreach (JToken result in resultsArray)
            {
                string url = result["URL"]?.ToString() ?? "";
                string title = result["Title"]?.ToString() ?? "";
                string snippet = result["Snippet"]?.ToString() ?? "";

                if (!string.IsNullOrEmpty(url))
                {
                    results.AppendLine(url + " : " + title + " - " + snippet);
                }
            }

            if (results.Length == 0)
            {
                return "";
            }

            return results.ToString();
        }

        // Searches the web with Firecrawl /v2/search (POST; same parse/truncate path as GET engines).
        // No configured endpoint means the public keyless cloud API.
        public static string RunFirecrawlSearch(string query, string endpoint, string apiKey,
            int maxSearchResults, out int exitCode)
        {
            string response = "";
            try
            {
                string baseUrl = string.IsNullOrWhiteSpace(endpoint)
                    ? "https://api.firecrawl.dev" : endpoint.TrimEnd('/');
                string searchUrl = baseUrl + "/v2/search";
                JObject payload = new JObject
                {
                    ["query"] = query,
                    ["limit"] = maxSearchResults > 0 ? maxSearchResults : 20
                };

                // The key is only for a configured endpoint; the keyless cloud
                // API must not receive it.
                string[] authHeaders = string.IsNullOrWhiteSpace(endpoint)
                    ? new string[0] : CurlHelper.FirecrawlAuthHeaders(apiKey);
                response = CurlHelper.PostJson(
                    searchUrl, payload.ToString(Formatting.None), out exitCode,
                    connectTimeoutSeconds: 10, maxTimeSeconds: 20, authHeaders);
            }
            catch (Exception ex)
            {
                exitCode = -1;
                return "";
            }

            return FinalizeSearch(response, ParseFirecrawlResults, out exitCode, maxSearchResults);
        }

        // Parses Firecrawl search JSON (data.web[] with url/title/description)
        private static string ParseFirecrawlResults(string json, out int exitCode)
        {
            exitCode = 0;

            JObject root = JObject.Parse(json);
            if (root["success"] != null && root["success"].Type == JTokenType.Boolean
                && !(bool)root["success"])
            {
                exitCode = -1;
                return "";
            }

            JArray webResults = null;
            JToken data = root["data"];
            if (data is JObject)
                webResults = data["web"] as JArray;
            else if (data is JArray)
                webResults = (JArray)data;

            if (webResults == null || webResults.Count == 0)
                return "";

            StringBuilder results = new StringBuilder();
            foreach (JToken result in webResults)
            {
                string url = (result["url"]?.ToString() ?? "").Trim();
                string title = ToolHelper.NormalizeWhitespace(result["title"]?.ToString());
                string content = ToolHelper.NormalizeWhitespace(
                    ToolHelper.FirstNonEmpty(
                        result["description"]?.ToString(),
                        result["snippet"]?.ToString(),
                        result["content"]?.ToString()));

                if (!string.IsNullOrEmpty(url))
                    results.AppendLine(url + " : " + title + " - " + content);
            }

            if (results.Length == 0)
                return "";

            return results.ToString();
        }

        // Searches the web with SearXNG
        public static string RunSearXNGSearch(string query, string searxngInstance, int maxSearchResults, out int exitCode)
        {
            string url = searxngInstance + "/search?q=" + HttpUtility.UrlEncode(query) + "&format=json";
            return ExecuteSearch(url, ParseSearXNGResults, out exitCode, maxSearchResults);
        }

        // Parses SearXNG JSON results (object with "results" array)
        private static string ParseSearXNGResults(string json, out int exitCode)
        {
            exitCode = 0;

            JArray sngResults = JToken.Parse(json)["results"] as JArray;

            StringBuilder results = new StringBuilder();

            if (sngResults == null)
            {
                return "";
            }

            foreach (JToken result in sngResults)
            {
                string title = result["title"]?.ToString() ?? "";
                string url = result["url"]?.ToString() ?? "";
                string content = result["content"]?.ToString() ?? "";

                if (!string.IsNullOrEmpty(url))
                {
                    results.AppendLine(url + " : " + title + " - " + content);
                }
            }

            if (results.Length == 0)
            {
                return "";
            }

            return results.ToString();
        }

        // Truncates a parsed result block to maxSearchResults lines (0 = no cap).
        private static string CapLines(string parsed, int maxSearchResults)
        {
            if (string.IsNullOrEmpty(parsed) || maxSearchResults <= 0)
                return parsed ?? "";
            string[] lines = parsed.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length <= maxSearchResults)
                return parsed;
            return string.Join("\n", lines, 0, maxSearchResults) + "\n";
        }

        // Searches the web with Brave Search (free tier, API key required).
        public static string RunBraveSearch(string query, string apiKey,
            int maxSearchResults, out int exitCode)
        {
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                exitCode = -1;
                return "";
            }
            int count = maxSearchResults > 0 ? Math.Min(maxSearchResults, 20) : 20;
            string url = "https://api.search.brave.com/res/v1/web/search?q="
                + HttpUtility.UrlEncode(query) + "&count=" + count;
            return ExecuteSearch(url, ParseBraveResults, out exitCode, maxSearchResults,
                "X-Subscription-Token: " + apiKey.Trim(), "Accept: application/json");
        }

        // Parses Brave Search JSON (web.results[] with url/title/description).
        internal static string ParseBraveResults(string json, out int exitCode)
        {
            exitCode = 0;
            JArray webResults = JToken.Parse(json)?["web"]?["results"] as JArray;
            if (webResults == null)
                return "";
            StringBuilder results = new StringBuilder();
            foreach (JToken result in webResults)
            {
                string url = (result["url"]?.ToString() ?? "").Trim();
                string title = ToolHelper.NormalizeWhitespace(result["title"]?.ToString());
                string description = ToolHelper.NormalizeWhitespace(result["description"]?.ToString());
                if (!string.IsNullOrEmpty(url))
                    results.AppendLine(url + " : " + title + " - " + description);
            }
            return results.ToString();
        }

        // POSTs a JSON body and parses/truncates like the GET engines.
        private static string ExecutePostSearch(string url, string jsonBody, ResultParser parser,
            out int exitCode, int maxSearchResults, params string[] headers)
        {
            string response = "";
            try
            {
                response = CurlHelper.PostJson(url, jsonBody, out exitCode,
                    connectTimeoutSeconds: 10, maxTimeSeconds: 20, headers);
            }
            catch (Exception ex)
            {
                exitCode = -1;
                return "";
            }
            return FinalizeSearch(response, parser, out exitCode, maxSearchResults);
        }

        // Calls an MCP endpoint (JSON-RPC tools/call, no session handshake) and
        // returns the first text content item from the reply, plain JSON or SSE.
        private static string McpCallText(string url, string toolName, JObject arguments,
            out int exitCode)
        {
            exitCode = 0;
            JObject payload = new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = toolName, ["arguments"] = arguments }
            };
            string response = "";
            try
            {
                response = CurlHelper.PostJson(url, payload.ToString(Formatting.None),
                    out exitCode, connectTimeoutSeconds: 10, maxTimeSeconds: 20,
                    "Accept: application/json, text/event-stream");
            }
            catch (Exception ex)
            {
                exitCode = -1;
                return "";
            }
            if (string.IsNullOrWhiteSpace(response))
            {
                exitCode = -1;
                return "";
            }
            foreach (string candidate in McpCandidates(response))
            {
                try
                {
                    JObject envelope = JObject.Parse(candidate);
                    if (envelope["error"] != null)
                        continue;
                    JObject result = envelope["result"] as JObject;
                    if (result == null)
                        continue;
                    JToken isError = result["isError"];
                    if (isError != null && isError.Type == JTokenType.Boolean && (bool)isError)
                        continue;
                    JArray content = result?["content"] as JArray;
                    if (content != null)
                    {
                        foreach (JToken item in content)
                        {
                            string text = item?["text"]?.ToString();
                            if (!string.IsNullOrEmpty(text))
                                return text;
                        }
                    }
                }
                catch
                {
                    // Not JSON; try the next candidate.
                }
            }
            exitCode = -1;
            return "";
        }

        // Plain body when it starts with '{', plus SSE payloads. Consecutive
        // "data:" lines join into one payload (SSE spec), so a multi-line
        // JSON frame is not split apart.
        internal static string[] McpCandidates(string body)
        {
            System.Collections.Generic.List<string> candidates = new System.Collections.Generic.List<string>();
            string trimmed = body.Trim();
            if (trimmed.StartsWith("{"))
                candidates.Add(trimmed);
            StringBuilder current = new StringBuilder();
            foreach (string line in Regex.Split(body, "\r\n|\r|\n"))
            {
                if (line.StartsWith("data:"))
                {
                    if (current.Length > 0)
                        current.Append("\n");
                    current.Append(line.Substring(5).TrimStart());
                }
                else if (current.Length > 0)
                {
                    candidates.Add(current.ToString());
                    current.Length = 0;
                }
            }
            if (current.Length > 0)
                candidates.Add(current.ToString());
            return candidates.ToArray();
        }

        // Searches the web with Exa's keyless MCP endpoint (web_search_exa).
        public static string RunExaSearch(string query, int maxSearchResults, out int exitCode)
        {
            JObject arguments = new JObject
            {
                ["query"] = query,
                ["numResults"] = maxSearchResults > 0 ? maxSearchResults : 5
            };
            string text = McpCallText("https://mcp.exa.ai/mcp", "web_search_exa", arguments, out exitCode);
            if (string.IsNullOrWhiteSpace(text))
            {
                exitCode = -1;
                return "";
            }
            return CapLines(ParseExaSearchText(text, out exitCode), maxSearchResults);
        }

        // Parses Exa's "---"-separated Title:/URL:/Highlights: text blocks.
        internal static string ParseExaSearchText(string text, out int exitCode)
        {
            exitCode = 0;
            string[] labels = { "Title:", "URL:", "Highlights:", "Published:", "Author:" };
            StringBuilder results = new StringBuilder();
            foreach (string block in text.Replace("\r\n", "\n").Split(new[] { "\n---\n" }, StringSplitOptions.None))
            {
                string title = "", url = "";
                StringBuilder highlights = new StringBuilder();
                bool inHighlights = false;
                foreach (string rawLine in block.Split('\n'))
                {
                    string line = rawLine.Trim();
                    if (line.StartsWith("Title:"))
                    {
                        title = line.Substring(6).Trim();
                    }
                    else if (line.StartsWith("URL:"))
                    {
                        url = line.Substring(4).Trim();
                    }
                    else if (line.StartsWith("Highlights:"))
                    {
                        string inline = line.Substring(11).Trim();
                        if (inline.Length > 0)
                        {
                            if (highlights.Length > 0)
                                highlights.Append(" ");
                            highlights.Append(inline);
                        }
                    }
                    else if (inHighlights && line.Length > 0 && !StartsWithAny(line, labels))
                    {
                        if (highlights.Length > 0)
                            highlights.Append(" ");
                        highlights.Append(line);
                    }
                    if (StartsWithAny(line, labels))
                        inHighlights = line.StartsWith("Highlights:");
                }
                if (!string.IsNullOrEmpty(url))
                    results.AppendLine(url + " : " + title + " - " + highlights.ToString());
            }
            return results.ToString();
        }

        private static bool StartsWithAny(string value, string[] prefixes)
        {
            foreach (string prefix in prefixes)
            {
                if (value.StartsWith(prefix))
                    return true;
            }
            return false;
        }

        // Searches the web with Parallel's keyless MCP endpoint (web_search).
        public static string RunParallelSearch(string query, int maxSearchResults, out int exitCode)
        {
            JObject arguments = new JObject
            {
                ["objective"] = query,
                ["search_queries"] = new JArray { query },
                ["session_id"] = Guid.NewGuid().ToString("N")
            };
            string text = McpCallText("https://search.parallel.ai/mcp", "web_search", arguments, out exitCode);
            if (string.IsNullOrWhiteSpace(text))
            {
                exitCode = -1;
                return "";
            }
            try
            {
                return CapLines(ParseParallelResults(text, out exitCode), maxSearchResults);
            }
            catch
            {
                // Malformed payload: let the next engine in the chain run.
                exitCode = -1;
                return "";
            }
        }

        // Parses Parallel's JSON text payload (results[] with url/title/excerpts[]).
        internal static string ParseParallelResults(string json, out int exitCode)
        {
            exitCode = 0;
            JArray rawResults = JToken.Parse(json)?["results"] as JArray;
            if (rawResults == null)
                return "";
            StringBuilder results = new StringBuilder();
            foreach (JToken result in rawResults)
            {
                string url = (result["url"]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(url))
                    continue;
                string title = ToolHelper.NormalizeWhitespace(result["title"]?.ToString());
                string snippet = "";
                JToken excerptsToken = result["excerpts"];
                if (excerptsToken is JArray)
                {
                    StringBuilder joined = new StringBuilder();
                    foreach (JToken excerpt in (JArray)excerptsToken)
                    {
                        if (joined.Length > 0)
                            joined.Append(" ");
                        joined.Append(excerpt.ToString());
                    }
                    snippet = ToolHelper.NormalizeWhitespace(joined.ToString());
                }
                else if (excerptsToken != null)
                {
                    snippet = ToolHelper.NormalizeWhitespace(excerptsToken.ToString());
                }
                results.AppendLine(url + " : " + title + " - " + snippet);
            }
            return results.ToString();
        }

        // Searches the web with Keenable's public API (no key; X-Keenable-Title app id).
        public static string RunKeenableSearch(string query, int maxSearchResults, out int exitCode)
        {
            JObject payload = new JObject
            {
                ["query"] = query,
                ["max_results"] = maxSearchResults > 0 ? maxSearchResults : 5
            };
            return ExecutePostSearch("https://api.keenable.ai/v1/search/public",
                payload.ToString(Formatting.None), ParseKeenableResults, out exitCode,
                maxSearchResults, "X-Keenable-Title: SuperSimpleAgent");
        }

        // Parses Keenable JSON (results[] with url/title/snippet).
        internal static string ParseKeenableResults(string json, out int exitCode)
        {
            exitCode = 0;
            JArray rawResults = JToken.Parse(json)?["results"] as JArray;
            if (rawResults == null)
                return "";
            StringBuilder results = new StringBuilder();
            foreach (JToken result in rawResults)
            {
                string url = (result["url"]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(url))
                    continue;
                string title = ToolHelper.NormalizeWhitespace(result["title"]?.ToString());
                string snippet = ToolHelper.NormalizeWhitespace(
                    ToolHelper.FirstNonEmpty(result["snippet"]?.ToString(), result["description"]?.ToString()));
                results.AppendLine(url + " : " + title + " - " + snippet);
            }
            return results.ToString();
        }
    }
}
