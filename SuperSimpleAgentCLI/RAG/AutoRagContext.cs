using System;
using System.Collections.Generic;

namespace SuperSimpleAgentCLI.RAG
{
    public sealed class AutoRagResult
    {
        public string MergedPrompt;
        public string UserStatusLine;
    }

    /// <summary>
    /// Automatic semantic retrieval for new chats / every turn.
    /// </summary>
    public static class AutoRagContext
    {
        /// <summary>
        /// Automatic semantic retrieval for new chats / every turn. excludeSession
        /// is the chat that is currently open; it is never treated as history.
        /// </summary>
        public static AutoRagResult TryRetrieve(
            ConfigHandler config, string query, string baseUserPrompt, string excludeSession)
        {
            AutoRagResult result = new AutoRagResult
            {
                MergedPrompt = baseUserPrompt
            };

            bool fileRag = config.GetConfigBool("ragEnabled", false);
            bool historyRag = config.GetConfigBool("historyragenabled", false);
            if (!fileRag && !historyRag)
                return result;
            if (string.IsNullOrWhiteSpace(query))
                return result;

            // Collect every retrieved block first and merge once: MergeIntoPrompt
            // is not idempotent when chained on its own separator.
            string blocks = null;
            List<string> sources = new List<string>();

            if (fileRag)
            {
                DocumentIndex index = DocumentIndex.GetCurrent(config);
                if (index.HasIndex)
                {
                    IndexedHitSet hits = SemanticHitFormatter.Search(
                        index, config, query, config.GetConfigInt("ragMaxResults", 5));
                    if (hits != null && !string.IsNullOrWhiteSpace(hits.FormattedText))
                    {
                        blocks = "---Retrieved Context---\n"
                            + hits.FormattedText + "\n---End Retrieved Context---";
                        sources.AddRange(hits.FilePaths);
                    }
                }
            }

            string pastChats = ChatHistoryRag.TryRetrieve(config, query, excludeSession);
            if (!string.IsNullOrEmpty(pastChats))
            {
                blocks = blocks == null ? pastChats : blocks + "\n\n" + pastChats;
                sources.Add("past chats");
            }

            result.MergedPrompt = blocks == null
                ? baseUserPrompt
                : MergeIntoPrompt(baseUserPrompt, blocks);
            result.UserStatusLine = sources.Count == 0
                ? null
                : "[reading " + string.Join(", ", sources) + "]";
            return result;
        }

        private static string MergeIntoPrompt(string basePrompt, string retrievedBlock)
        {
            const string separator = "\n\n---\n\n";
            string baseText = basePrompt ?? string.Empty;
            int idx = baseText.IndexOf(separator, StringComparison.Ordinal);
            if (idx >= 0)
            {
                string before = baseText.Substring(0, idx);
                string after = baseText.Substring(idx); // includes ---
                return before + "\n\n" + retrievedBlock + after;
            }
            return retrievedBlock + separator + baseText;
        }

    }
}
