using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;

namespace SuperSimpleAgentCLI.RAG
{
    public class EmbeddingsException : Exception
    {
        public EmbeddingsException(string message) : base(message) { }
    }

    /// <summary>
    /// OpenAI-compatible embeddings client with optional curl HTTPS fallback.
    /// The path is resolved by <see cref="EndpointUrl"/> from the configured base.
    /// </summary>
    public class EmbeddingsClient
    {
        public const int BatchSize = 32;

        private readonly string _endpoint;
        private readonly string _apiKey;
        private readonly string _model;

        /// <summary>Configured embeddings model, used to invalidate stale indexes.</summary>
        public string ModelName { get { return _model; } }

        public EmbeddingsClient(string endpoint, string apiKey, string model)
        {
            _endpoint = (endpoint ?? string.Empty).Trim();
            _apiKey = apiKey ?? string.Empty;
            _model = (model ?? string.Empty).Trim();
        }

        public static EmbeddingsClient CreateFromConfig(ConfigHandler config)
        {
            string endpoint = config.GetConfigValue("embeddingsEndpoint");
            if (string.IsNullOrWhiteSpace(endpoint))
                endpoint = config.GetConfigValue("llmserver");
            string apiKey = config.GetConfigValue("embeddingsApiKey");
            if (string.IsNullOrWhiteSpace(apiKey))
                apiKey = config.GetConfigValue("apikey");
            string model = config.GetConfigValue("embeddingsModel");
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(model))
                return null;
            return new EmbeddingsClient(endpoint, apiKey, model);
        }

        public List<float[]> EmbedBatch(IList<string> texts)
        {
            return EmbedBatch(texts, null);
        }

        /// <summary>
        /// Same as <see cref="EmbedBatch(IList{string})"/>, but reports
        /// (texts done, texts total) after every successful batch. One update per
        /// batch keeps the status pipe from being flooded by per-text messages.
        /// </summary>
        public List<float[]> EmbedBatch(IList<string> texts, Action<int, int> onProgress)
        {
            List<float[]> results = new List<float[]>();
            if (texts == null || texts.Count == 0)
                return results;

            for (int start = 0; start < texts.Count; start += BatchSize)
            {
                int count = Math.Min(BatchSize, texts.Count - start);

                JArray input = new JArray();
                for (int i = 0; i < count; i++)
                    input.Add(texts[start + i] ?? string.Empty);

                JObject payload = new JObject();
                payload["model"] = _model;
                payload["input"] = input;

                string error;
                string json = PostEmbeddings(payload, out error);
                if (json == null)
                    throw new EmbeddingsException(error ?? "Unknown embeddings error.");

                float[][] batch = ParseBatch(json, count);
                for (int i = 0; i < count; i++)
                    results.Add(batch[i]);

                if (onProgress != null)
                    onProgress(start + count, texts.Count);
            }

            return results;
        }

        private static float[][] ParseBatch(string json, int expectedCount)
        {
            JObject root;
            try { root = JObject.Parse(json); }
            catch (Exception ex) { throw new EmbeddingsException("Invalid embeddings response: " + ex.Message); }

            JToken errToken = root["error"];
            if (errToken != null && errToken.Type != JTokenType.Null)
                throw new EmbeddingsException("Embeddings API error: " + errToken.ToString());

            JArray data = root["data"] as JArray;
            if (data == null)
                throw new EmbeddingsException("Embeddings response missing 'data' array.");

            float[][] batch = new float[expectedCount][];
            int sequential = 0;

            foreach (JToken token in data)
            {
                JObject item = token as JObject;
                if (item == null)
                    continue;

                JArray embedding = item["embedding"] as JArray;
                if (embedding == null)
                    continue;

                float[] vector = new float[embedding.Count];
                for (int i = 0; i < embedding.Count; i++)
                    vector[i] = (float)embedding[i];

                int index;
                JToken indexToken = item["index"];
                if (indexToken != null && indexToken.Type == JTokenType.Integer)
                    index = (int)indexToken;
                else
                    index = sequential;

                if (index >= 0 && index < expectedCount)
                    batch[index] = vector;

                sequential++;
            }

            for (int i = 0; i < expectedCount; i++)
            {
                if (batch[i] == null)
                    throw new EmbeddingsException("Embeddings response returned fewer vectors than requested.");
            }

            return batch;
        }

        private string PostEmbeddings(JObject payload, out string error)
        {
            error = null;
            string url = EndpointUrl.Embeddings(_endpoint);

            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
                request.Method = "POST";
                request.ContentType = "application/json";
                if (!string.IsNullOrEmpty(_apiKey))
                    request.Headers.Add("Authorization", "Bearer " + _apiKey);
                request.Timeout = 120000;
                request.ReadWriteTimeout = 120000;

                byte[] bytes = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
                request.ContentLength = bytes.Length;
                using (Stream stream = request.GetRequestStream())
                    stream.Write(bytes, 0, bytes.Length);

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream responseStream = response.GetResponseStream())
                using (StreamReader reader = new StreamReader(responseStream, Encoding.UTF8))
                    return reader.ReadToEnd();
            }
            catch (Exception ex)
            {
                if (TlsCurlFallback.CanAttempt(url, ex))
                {
                    int exitCode;
                    // Same 120 s cap as the direct request above.
                    string body = CurlClient.PostJson(url, _apiKey, payload, 120, out exitCode);
                    if (exitCode == 0 && !string.IsNullOrEmpty(body))
                        return body;
                    error = "Embeddings request failed (curl): " + (body ?? ex.Message);
                    return null;
                }

                error = "Embeddings request failed: " + ex.Message;
                return null;
            }
        }

    }
}
