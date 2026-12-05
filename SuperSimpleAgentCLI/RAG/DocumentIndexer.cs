using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace SuperSimpleAgentCLI.RAG
{
    public sealed class IndexProgress
    {
        public string Phase;
        public int Current;
        public int Total;
        public int FileCount;
        public string File;
        public string Message;
    }

    /// <summary>
    /// Incremental knowledge-folder indexer: extract, chunk, embed, persist.
    /// Scheduling / single-run serialization lives in <see cref="RagHost"/>.
    /// </summary>
    public class DocumentIndexer
    {
        private readonly ConfigHandler _config;
        private readonly Action<IndexProgress> _onProgress;

        public DocumentIndexer(ConfigHandler config, Action<IndexProgress> onProgress)
        {
            _config = config;
            _onProgress = onProgress;
        }

        public void Reconcile()
        {
            if (!_config.GetConfigBool("ragEnabled", false))
            {
                _onProgress(new IndexProgress { Phase = "error", Message = "RAG is disabled." });
                return;
            }

            string knowledgePath = DocumentIndex.ResolveKnowledgePath(_config);
            if (!Directory.Exists(knowledgePath))
            {
                try { Directory.CreateDirectory(knowledgePath); }
                catch (Exception ex)
                {
                    _onProgress(new IndexProgress { Phase = "error", Message = "Cannot create knowledge folder: " + ex.Message });
                    return;
                }
            }

            EmbeddingsClient embeddings = EmbeddingsClient.CreateFromConfig(_config);
            if (embeddings == null)
            {
                _onProgress(new IndexProgress
                {
                    Phase = "error",
                    Message = "Embeddings model is required when RAG is enabled."
                });
                return;
            }

            DocumentIndex index = DocumentIndex.LoadFor(knowledgePath);
            bool fullRebuild = index.ParamsMismatch(_config);
            if (fullRebuild)
            {
                index.Vectors.Clear();
                index.Manifest.Files.Clear();
            }

            List<string> files = new List<string>(DocumentScanFilter.EnumerateFiles(
                knowledgePath, DocumentScanFilter.GetAllowedExtensions(_config)));
            _onProgress(new IndexProgress { Phase = "start", Total = files.Count });

            int chunkLines = _config.GetConfigInt("indexChunkLines", 60);
            int overlap = _config.GetConfigInt("indexChunkOverlap", 10);
            int maxSnippet = _config.GetConfigInt("ragMaxSnippetLength", 2000);

            var pendingTexts = new List<string>();
            var pendingChunks = new List<ChunkVector>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int current = 0;

            foreach (string file in files)
            {
                current++;
                seen.Add(file);
                _onProgress(new IndexProgress
                {
                    Phase = "progress",
                    Current = current,
                    Total = files.Count,
                    File = Path.GetFileName(file)
                });

                IndexFileEntry existing = null;
                long mtime = SafeMtime(file);
                // Skip unchanged files without reading when mtime matches.
                if (!fullRebuild
                    && mtime != 0
                    && index.Manifest.Files.TryGetValue(file, out existing)
                    && existing != null
                    && existing.Mtime == mtime)
                {
                    continue;
                }

                string content;
                string hash;
                if (!TryReadContent(file, out content, out hash))
                    continue;

                if (!fullRebuild
                    && index.Manifest.Files.TryGetValue(file, out existing)
                    && existing != null
                    && string.Equals(existing.Hash, hash, StringComparison.Ordinal))
                {
                    // Content identical; refresh stored mtime so the next reconcile can skip the read.
                    if (existing.Mtime != mtime)
                        existing.Mtime = mtime;
                    continue;
                }

                index.RemoveFileData(file);

                if (string.IsNullOrWhiteSpace(content))
                    continue;

                string relative = index.ToDisplayPath(file);
                foreach (ChunkInfo ci in Chunk(content, chunkLines, overlap))
                {
                    string text = ci.Text.Length > maxSnippet ? ci.Text.Substring(0, maxSnippet) : ci.Text;
                    if (string.IsNullOrWhiteSpace(text))
                        continue;

                    ChunkVector cv = new ChunkVector
                    {
                        File = file,
                        StartLine = ci.Start,
                        EndLine = ci.End
                    };
                    pendingChunks.Add(cv);
                    pendingTexts.Add("File: " + relative + "\n" + text);
                }

                index.Manifest.Files[file] = new IndexFileEntry
                {
                    Hash = hash,
                    Mtime = mtime
                };
            }

            // Prune removed files
            foreach (string key in new List<string>(index.Manifest.Files.Keys))
            {
                if (!seen.Contains(key))
                    index.RemoveFileData(key);
            }

            if (pendingTexts.Count > 0)
            {
                _onProgress(new IndexProgress
                {
                    Phase = StatusPipe.IndexingPhaseEmbedding,
                    Current = 0,
                    Total = pendingTexts.Count
                });
                try
                {
                    List<float[]> vectors = embeddings.EmbedBatch(pendingTexts,
                        delegate(int done, int all)
                        {
                            _onProgress(new IndexProgress
                            {
                                Phase = StatusPipe.IndexingPhaseEmbedding,
                                Current = done,
                                Total = all
                            });
                        });
                    for (int i = 0; i < pendingChunks.Count; i++)
                    {
                        pendingChunks[i].Embedding = vectors[i];
                        index.Vectors.Add(pendingChunks[i]);
                    }
                }
                catch (EmbeddingsException ex)
                {
                    // Discard this pass: hashes were stamped before embed, so saving would
                    // skip those files forever on the next reconcile.
                    _onProgress(new IndexProgress
                    {
                        Phase = "error",
                        Message = "Embeddings failed: " + ex.Message + " (index not saved)."
                    });
                    return;
                }
            }

            index.Manifest.EmbeddingsModel = _config.GetConfigValue("embeddingsModel");
            index.Manifest.IndexChunkLines = chunkLines;
            index.Manifest.IndexChunkOverlap = overlap;
            index.Manifest.RagMaxSnippetLength = maxSnippet;
            index.Save();
            DocumentIndex.SetCurrent(index);

            _onProgress(new IndexProgress
            {
                Phase = "done",
                FileCount = index.Manifest.Files.Count
            });
        }

        public void ClearIndex()
        {
            string knowledgePath = DocumentIndex.ResolveKnowledgePath(_config);
            DocumentIndex index = DocumentIndex.LoadFor(knowledgePath);
            index.Clear();
            DocumentIndex.SetCurrent(index);
            _onProgress(new IndexProgress { Phase = "cleared" });
        }

        private static bool TryReadContent(string file, out string content, out string hash)
        {
            content = null;
            hash = null;
            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (DocumentScanFilter.LooksBinary(bytes, DocumentScanFilter.BinarySampleBytes))
                    return false;
                using (var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8))
                    content = reader.ReadToEnd();
                hash = DocumentIndex.HashMd5Hex(content, lowercase: false);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static long SafeMtime(string file)
        {
            try { return File.GetLastWriteTimeUtc(file).Ticks; }
            catch { return 0; }
        }

        private struct ChunkInfo
        {
            public int Start;
            public int End;
            public string Text;
        }

        private static IEnumerable<ChunkInfo> Chunk(string content, int chunkLines, int overlap)
        {
            string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (chunkLines < 1) chunkLines = 60;
            int step = chunkLines - overlap;
            if (step < 1) step = chunkLines;

            for (int start = 0; start < lines.Length; start += step)
            {
                int end = Math.Min(start + chunkLines, lines.Length);
                StringBuilder sb = new StringBuilder();
                for (int i = start; i < end; i++)
                    sb.AppendLine(lines[i]);
                string text = sb.ToString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return new ChunkInfo
                    {
                        Start = start + 1,
                        End = end,
                        Text = text
                    };
                }
                if (end >= lines.Length)
                    break;
            }
        }
    }
}
