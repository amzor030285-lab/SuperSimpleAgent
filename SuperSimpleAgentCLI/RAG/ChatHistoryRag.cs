using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace SuperSimpleAgentCLI.RAG
{
    /// <summary>
    /// Optional RAG over saved chats. Each session is cut into user/assistant
    /// pairs, embedded into a separate vector index under the state folder, and
    /// retrieved as hidden context for the next prompt. The current chat mirror
    /// (lastsession) is never indexed, so a chat cannot retrieve itself.
    /// Off by default; the index is refreshed only when a session file changes.
    /// </summary>
    public static class ChatHistoryRag
    {
        private const string CurrentSession = "lastsession";

        private sealed class HistoryManifest
        {
            public string Model;
            public int Count;
            public long BuiltAtUtc;
        }

        /// <summary>Builds or incrementally refreshes the history index. Returns chunk count.</summary>
        public static int IndexNow(ConfigHandler config)
        {
            return IndexNow(config, null);
        }

        /// <summary>
        /// Builds or incrementally refreshes the history index, leaving out the
        /// chat that is currently open (the caller's active session name) so a
        /// conversation can never retrieve itself. Returns the chunk count.
        /// </summary>
        public static int IndexNow(ConfigHandler config, string excludeSession)
        {
            if (config == null || !config.GetConfigBool("historyragenabled", false))
                return 0;

            EmbeddingsClient embeddings = EmbeddingsClient.CreateFromConfig(config);
            if (embeddings == null)
                return 0;

            string sessionsDir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
            string indexDir = HistoryIndexDirectory(sessionsDir);
            string vectorPath = Path.Combine(indexDir, "vectors.bin");
            string manifestPath = Path.Combine(indexDir, "manifest.json");
            HistoryManifest manifest = LoadManifest(manifestPath);
            VectorStore store = VectorStore.Load(vectorPath);

            bool reset = manifest == null
                || !string.Equals(manifest.Model, embeddings.ModelName, StringComparison.Ordinal);
            if (reset)
            {
                store = new VectorStore();
                manifest = new HistoryManifest { Model = embeddings.ModelName, Count = 0 };
            }

            // A model change rebuilds everything: keeping the old timestamps would
            // skip every unchanged session and leave a permanently empty index.
            JObject stamps = reset ? new JObject() : LoadStamps(manifestPath);
            // Stamps over an empty store mean vectors.bin was lost or unreadable:
            // trusting the stamps would keep the index empty until a session changes.
            if (!reset && store.Count == 0 && stamps.Count > 0)
            {
                reset = true;
                stamps = new JObject();
                manifest.Count = 0;
            }

            int maxChars = Math.Max(200, config.GetConfigInt("ragmaxsnippetlength", 2000));
            var texts = new List<string>();
            var owners = new List<string>();
            var pairIndexes = new List<int>();
            var changed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var mtimes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var liveSessions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in Directory.GetFiles(sessionsDir, "*.json"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (string.Equals(name, CurrentSession, StringComparison.OrdinalIgnoreCase))
                    continue;

                liveSessions.Add(name);
                // The open chat is not "past": leave it out of this pass but keep
                // its vectors, so switching between chats does not rebuild them.
                if (!string.IsNullOrEmpty(excludeSession)
                    && string.Equals(name, excludeSession, StringComparison.OrdinalIgnoreCase))
                    continue;

                mtimes[name] = File.GetLastWriteTimeUtc(file).Ticks;
            }

            foreach (KeyValuePair<string, long> pair in mtimes)
            {
                JToken previous = stamps[pair.Key];
                long previousTicks = previous == null ? 0 : previous.Value<long>();
                if (previousTicks != 0 && pair.Value <= previousTicks)
                    continue;

                store.RemoveByFile(pair.Key);
                List<string> chunks = ReadPairs(Path.Combine(sessionsDir, pair.Key + ".json"), maxChars);
                for (int i = 0; i < chunks.Count; i++)
                {
                    texts.Add(chunks[i]);
                    owners.Add(pair.Key);
                    pairIndexes.Add(i + 1);
                }
                stamps[pair.Key] = pair.Value;
                changed[pair.Key] = pair.Value;
            }

            // Drop chunks of sessions that no longer exist.
            bool dropped = false;
            foreach (string name in new List<string>(PropertyNames(stamps)))
            {
                if (!liveSessions.Contains(name))
                {
                    stamps.Remove(name);
                    store.RemoveByFile(name);
                    dropped = true;
                }
            }

            if (texts.Count > 0)
            {
                List<float[]> vectors = embeddings.EmbedBatch(texts, null);
                for (int i = 0; i < vectors.Count; i++)
                {
                    store.Add(new ChunkVector
                    {
                        File = owners[i],
                        // The pair's position inside its own session, not in the
                        // combined batch: retrieval re-reads that one file.
                        StartLine = pairIndexes[i],
                        EndLine = pairIndexes[i],
                        Embedding = vectors[i]
                    });
                }
            }

            if (reset || texts.Count > 0 || changed.Count > 0 || dropped)
            {
                Directory.CreateDirectory(indexDir);
                store.Save(vectorPath);
                manifest.Count = store.Count;
                manifest.BuiltAtUtc = DateTime.UtcNow.Ticks;
                File.WriteAllText(manifestPath,
                    JsonConvert.SerializeObject(new
                    {
                        Model = manifest.Model,
                        Count = manifest.Count,
                        BuiltAtUtc = manifest.BuiltAtUtc,
                        Mtime = stamps
                    }, Formatting.None), Encoding.UTF8);
            }
            return store.Count;
        }

        /// <summary>
        /// Returns hidden context for a prompt, skipping the open chat, or null
        /// when nothing qualifies.
        /// </summary>
        public static string TryRetrieve(ConfigHandler config, string query, string excludeSession)
        {
            if (config == null || !config.GetConfigBool("historyragenabled", false)
                || string.IsNullOrWhiteSpace(query))
                return null;

            try
            {
                int count = IndexNow(config, excludeSession);
                if (count == 0)
                    return null;

                EmbeddingsClient embeddings = EmbeddingsClient.CreateFromConfig(config);
                if (embeddings == null)
                    return null;
                List<float[]> queryVector = embeddings.EmbedBatch(new List<string> { query }, null);
                if (queryVector.Count == 0)
                    return null;

                string sessionsDir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
                string vectorPath = Path.Combine(HistoryIndexDirectory(sessionsDir), "vectors.bin");
                VectorStore store = VectorStore.Load(vectorPath);
                int topK = Math.Max(1, config.GetConfigInt("historyragcount", 3));
                double minScore = ParseScore(config.GetConfigValue("historyragminscore", "0.35"));
                // The open chat's vectors are kept in the index, so ask for extra
                // hits: filtered ones must not crowd out the other chats.
                List<ChunkHit> hits = store.Search(queryVector[0], topK + 32);

                StringBuilder sb = new StringBuilder();
                int accepted = 0;
                foreach (ChunkHit hit in hits)
                {
                    if (accepted >= topK)
                        break;
                    if (hit.Score < minScore || hit.Chunk == null)
                        continue;
                    if (!string.IsNullOrEmpty(excludeSession)
                        && string.Equals(hit.Chunk.File, excludeSession, StringComparison.OrdinalIgnoreCase))
                        continue;
                    List<string> chunks = ReadPairs(
                        Path.Combine(sessionsDir, hit.Chunk.File + ".json"), int.MaxValue);
                    int index = hit.Chunk.StartLine - 1;
                    if (index < 0 || index >= chunks.Count)
                        continue;
                    sb.Append("[").Append(hit.Chunk.File).Append("] ")
                      .Append(chunks[index]).Append("\n");
                    accepted++;
                }
                if (sb.Length == 0)
                    return null;

                return "---Past Chat Context---\n" + sb.ToString()
                    + "---End Past Chat Context---";
            }
            catch
            {
                // A broken history index must never block the chat itself.
                return null;
            }
        }

        private static string HistoryIndexDirectory(string sessionsDir)
        {
            string redirected = Workspace.GetStateDirectory("rag-index");
            if (!string.IsNullOrEmpty(redirected))
                return Path.Combine(redirected, "history");
            return Path.Combine(Path.GetDirectoryName(sessionsDir) ?? ".", "rag-index", "history");
        }

        private static HistoryManifest LoadManifest(string path)
        {
            if (!File.Exists(path))
                return null;
            try
            {
                return JsonConvert.DeserializeObject<HistoryManifest>(File.ReadAllText(path, Encoding.UTF8));
            }
            catch
            {
                return null;
            }
        }

        private static JObject LoadStamps(string path)
        {
            if (!File.Exists(path))
                return new JObject();
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                JToken stamps = root["Mtime"];
                return stamps as JObject ?? new JObject();
            }
            catch
            {
                return new JObject();
            }
        }

        private static IEnumerable<string> PropertyNames(JObject obj)
        {
            var names = new List<string>();
            foreach (KeyValuePair<string, JToken> property in obj)
                names.Add(property.Key);
            return names;
        }

        private static double ParseScore(string value)
        {
            double score;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out score)
                ? score
                : 0.35;
        }

        /// <summary>Cuts a session into "User: ... / Assistant: ..." chunks.</summary>
        private static List<string> ReadPairs(string path, int maxChars)
        {
            var result = new List<string>();
            if (!File.Exists(path))
                return result;
            try
            {
                JObject root = JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
                JArray messages = root["Messages"] as JArray;
                if (messages == null)
                    return result;

                string userText = null;
                foreach (JToken token in messages)
                {
                    JObject message = token as JObject;
                    if (message == null)
                        continue;
                    string role = (string)message["Role"];
                    if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
                    {
                        JToken typed = message["UserText"];
                        if (typed == null || typed.Type == JTokenType.Null)
                            typed = message["Content"];
                        userText = typed == null ? null : typed.ToString();
                    }
                    else if (string.Equals(role, "assistant", StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(userText))
                    {
                        string answer = (string)message["Content"];
                        string pair = "User: " + userText + "\nAssistant: " + (answer ?? string.Empty);
                        result.Add(pair.Length <= maxChars
                            ? pair
                            : pair.Substring(0, maxChars));
                        userText = null;
                    }
                }
            }
            catch
            {
            }
            return result;
        }
    }
}
