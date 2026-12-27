using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// JSON session persistence for SuperSimpleAgent. Stores a chat conversation as a
/// versioned envelope so a future schema change can migrate old files.
///
/// The GUI never serializes messages itself (the CLI owns the authoritative
/// conversation); it uses this store only to list sessions next to the exe.
/// </summary>
public static class SessionStore
{
    public const int CurrentVersion = 1;

    /// <summary>
    /// Hard size limit for the auto-mirrored "lastsession" file. Long chats would
    /// otherwise grow it without bound (each auto-save re-serializes the whole
    /// conversation), which is expensive to write and read on constrained
    /// 32-bit machines.
    /// </summary>
    public const long MaxLastSessionBytes = 1048576;

    /// <summary>Marker prefix carried on the synthetic summary user message after compaction.</summary>
    public const string SummaryMarker = "[Previous conversation summary]";

    public class SessionInfo
    {
        public string Name;          // file name without ".json"
        public string Title;         // human-readable title of the chat
        public string FullPath;
        public DateTime SavedAtUtc;
        public DateTime LastSavedAtUtc;
        public int MessageCount;
        public long SizeBytes;
    }

    public static string DefaultDirectory(string baseDir)
    {
        return Path.Combine(baseDir ?? ".", "sessions");
    }

    /// <summary>Sanitizes a user-supplied session name to a safe file-name base.</summary>
    public static string SanitizeName(string name)
    {
        if (name == null)
            return "session";

        name = name.Trim();
        if (name.Length == 0)
            return "session";

        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            sb.Append(Array.IndexOf(invalid, name[i]) >= 0 ? '_' : name[i]);
        }

        string result = sb.ToString().Trim();
        return result.Length == 0 ? "session" : result;
    }

    private sealed class Envelope<T>
    {
        public int Version;
        public string Title;
        public DateTime SavedAtUtc;
        public DateTime LastSavedAtUtc;
        public List<T> Messages;
    }

    private const int TitleMaxLength = 60;

    /// <summary>
    /// A one-line title from what the user typed: whitespace collapsed to single
    /// spaces, cut at a word boundary (or hard at 60 characters) with an ellipsis.
    /// Null for an empty or image-only message. No model call involved.
    /// </summary>
    public static string MakeTitle(string prompt)
    {
        string text = Regex.Replace(prompt ?? string.Empty, @"\s+", " ").Trim();
        if (text.Length == 0)
            return null;
        if (text.Length <= TitleMaxLength)
            return text;

        int cut = text.LastIndexOf(' ', TitleMaxLength);
        if (cut < TitleMaxLength / 2)
            cut = TitleMaxLength;
        return text.Substring(0, cut).TrimEnd() + "...";
    }

    /// <summary>Directory, sanitized name and the full file path for a session file.</summary>
    private static string SessionPath(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, SanitizeName(name) + ".json");
    }

    public static bool Save<T>(string dir, string name, List<T> messages, out string fullPath)
    {
        return Save(dir, name, messages, null, out fullPath);
    }

    /// <summary>Saves with a human-readable chat title carried in the envelope.</summary>
    public static bool Save<T>(string dir, string name, List<T> messages, string title, out string fullPath)
    {
        fullPath = null;
        try
        {
            fullPath = SessionPath(dir, name);

            // Saving content identical to what is already on disk must not rewrite
            // the file: LastSavedAtUtc drives the sidebar's Today/Yesterday/Older
            // grouping, and the GUI saves the chat it leaves on every switch - a
            // pointless rewrite would move an untouched chat into today's group.
            Envelope<T> previous = TryReadEnvelope<T>(fullPath);
            if (SameContent(previous, title, messages))
                return true;

            DateTime savedAtUtc = previous != null && previous.SavedAtUtc != DateTime.MinValue
                ? previous.SavedAtUtc
                : DateTime.UtcNow;

            Envelope<T> envelope = new Envelope<T>
            {
                Version = CurrentVersion,
                Title = string.IsNullOrEmpty(title) ? null : title,
                SavedAtUtc = savedAtUtc,
                LastSavedAtUtc = DateTime.UtcNow,
                Messages = messages ?? new List<T>()
            };
            File.WriteAllText(fullPath, JsonConvert.SerializeObject(envelope, Formatting.Indented), Encoding.UTF8);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Saves like <see cref="Save"/>, but keeps the file within
    /// <paramref name="maxBytes"/>: when the full conversation does not fit, the
    /// oldest messages are dropped (the newest tail is kept, which is what matters
    /// for continuity). Used for the auto-mirrored "lastsession" file.
    /// </summary>
    public static bool SaveCapped<T>(string dir, string name, List<T> messages, long maxBytes, out string fullPath)
    {
        return SaveCapped(dir, name, messages, null, maxBytes, out fullPath);
    }

    /// <summary>Size-capped save that keeps the chat title in the envelope.</summary>
    public static bool SaveCapped<T>(string dir, string name, List<T> messages, string title,
        long maxBytes, out string fullPath)
    {
        fullPath = null;
        try
        {
            fullPath = SessionPath(dir, name);

            Envelope<T> previous = TryReadEnvelope<T>(fullPath);
            DateTime savedAtUtc = previous != null && previous.SavedAtUtc != DateTime.MinValue
                ? previous.SavedAtUtc
                : DateTime.UtcNow;

            int count = messages != null ? messages.Count : 0;

            // Serialize each message once so the oldest can be dropped without
            // re-serializing the whole conversation on every step.
            string[] fragments = new string[count];
            for (int i = 0; i < count; i++)
                fragments[i] = JsonConvert.SerializeObject(messages[i]);

            // Envelope overhead with an empty message list (compact format); the
            // final file is exactly this plus the kept fragments and commas.
            Envelope<T> probe = new Envelope<T>
            {
                Version = CurrentVersion,
                Title = string.IsNullOrEmpty(title) ? null : title,
                SavedAtUtc = savedAtUtc,
                LastSavedAtUtc = DateTime.UtcNow,
                Messages = new List<T>()
            };
            long budget = maxBytes
                - Encoding.UTF8.GetByteCount(JsonConvert.SerializeObject(probe, Formatting.None));

            // Keep the longest suffix (newest messages) that fits the budget.
            int start = count;
            long used = 0;
            for (int i = count - 1; i >= 0; i--)
            {
                long add = Encoding.UTF8.GetByteCount(fragments[i]);
                if (i < count - 1)
                    add++; // separating comma
                if (start < count && used + add > budget)
                    break;
                used += add;
                start = i;
            }

            List<T> kept = new List<T>(count - start);
            for (int i = start; i < count; i++)
                kept.Add(messages[i]);

            Envelope<T> envelope = new Envelope<T>
            {
                Version = CurrentVersion,
                Title = string.IsNullOrEmpty(title) ? null : title,
                SavedAtUtc = savedAtUtc,
                LastSavedAtUtc = DateTime.UtcNow,
                Messages = kept
            };
            File.WriteAllText(fullPath, JsonConvert.SerializeObject(envelope, Formatting.None), Encoding.UTF8);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Reads an existing session file, or null when absent or unreadable. Keeping
    /// the leading SavedAtUtc stable across saves stops the header line from
    /// churning on every write; LastSavedAtUtc tracks the most recent write.
    /// </summary>
    private static Envelope<T> TryReadEnvelope<T>(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath))
                return null;
            return JsonConvert.DeserializeObject<Envelope<T>>(File.ReadAllText(fullPath, Encoding.UTF8));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// True when the messages and title already on disk are exactly what would be
    /// saved now. Messages are compared through their serialized form, so file
    /// formatting and the envelope timestamps never matter - only the content does.
    /// </summary>
    private static bool SameContent<T>(Envelope<T> existing, string title, List<T> messages)
    {
        if (existing == null || existing.Messages == null)
            return false;

        string newTitle = string.IsNullOrEmpty(title) ? null : title;
        if (!string.Equals(existing.Title, newTitle, StringComparison.Ordinal))
            return false;

        List<T> incoming = messages ?? new List<T>();
        if (existing.Messages.Count != incoming.Count)
            return false;
        for (int i = 0; i < incoming.Count; i++)
        {
            if (!string.Equals(JsonConvert.SerializeObject(existing.Messages[i]),
                JsonConvert.SerializeObject(incoming[i]), StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public static bool Load<T>(string dir, string name, out List<T> messages)
    {
        string title;
        return Load(dir, name, out messages, out title);
    }

    /// <summary>
    /// Loads a session and its title. Files saved before titles existed still load:
    /// the title is reconstructed from the first user message in that case.
    /// </summary>
    public static bool Load<T>(string dir, string name, out List<T> messages, out string title)
    {
        messages = null;
        title = null;
        try
        {
            string fullPath = Path.Combine(dir, SanitizeName(name) + ".json");
            if (!File.Exists(fullPath))
                return false;

            string json = File.ReadAllText(fullPath, Encoding.UTF8);
            Envelope<T> envelope = JsonConvert.DeserializeObject<Envelope<T>>(json);
            messages = envelope != null && envelope.Messages != null ? envelope.Messages : new List<T>();
            title = envelope != null ? envelope.Title : null;
            if (string.IsNullOrEmpty(title))
            {
                // The typed T is a concrete struct/class, not JObject, so derive
                // the legacy title from the raw JSON. This never fails the load:
                // a cosmetic title must not discard the messages.
                title = TitleFromRawJson(json);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string TitleFromRawJson(string json)
    {
        try
        {
            JObject root = JObject.Parse(json);
            return TitleFromRawMessages(root["Messages"] as JArray);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Derives a display title from the first real user message of an old file.</summary>
    private static string TitleFromRawMessages(JArray messages)
    {
        if (messages == null)
            return null;
        foreach (JToken token in messages)
        {
            JObject item = token as JObject;
            if (item == null)
                continue;
            JToken role = item["Role"];
            if (role == null || !string.Equals(role.ToString(), "user", StringComparison.OrdinalIgnoreCase))
                continue;
            JToken text = item["UserText"];
            if (text == null || text.Type == JTokenType.Null)
                text = item["Content"];
            string raw = text != null ? text.ToString() : null;
            if (!string.IsNullOrEmpty(raw))
            {
                // Old sessions have no UserText: their Content can carry injected
                // memory/skills snapshots. A title must never expose those.
                int paragraph = raw.IndexOf("\n\n", StringComparison.Ordinal);
                if (paragraph > 0)
                    raw = raw.Substring(0, paragraph);
            }
            string candidate = MakeTitle(raw);
            if (!string.IsNullOrEmpty(candidate)
                && !candidate.StartsWith(SummaryMarker, StringComparison.Ordinal))
                return candidate;
        }
        return null;
    }

    /// <summary>Lists sessions newest-first. Ignores unreadable/corrupt files.</summary>
    public static List<SessionInfo> List(string dir)
    {
        List<SessionInfo> result = new List<SessionInfo>();
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return result;

        foreach (string file in Directory.GetFiles(dir, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(file);
            SessionInfo info = new SessionInfo
            {
                Name = name,
                FullPath = file,
                SavedAtUtc = DateTime.MinValue,
                MessageCount = 0,
                SizeBytes = 0
            };

            try
            {
                info.SizeBytes = new FileInfo(file).Length;
            }
            catch { }

            // Stream the header and count messages without materializing them:
            // a full parse allocates every message (including inline base64
            // images) just to show a row in the sidebar.
            ReadHeaderAndCount(file, info);

            result.Add(info);
        }

        result.Sort((a, b) => EffectiveSavedAtUtc(b).CompareTo(EffectiveSavedAtUtc(a)));
        return result;
    }

    private static bool ReadHeaderAndCount(string path, SessionInfo info)
    {
        try
        {
            using (FileStream file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader stream = new StreamReader(file, Encoding.UTF8))
            using (JsonTextReader reader = new JsonTextReader(stream))
            {
                if (!reader.Read() || reader.TokenType != JsonToken.StartObject)
                    return false;

                bool needTitleFallback = true;
                while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
                {
                    string property = reader.Value as string;
                    if (property == "Title")
                    {
                        reader.Read();
                        info.Title = reader.Value as string;
                        needTitleFallback = string.IsNullOrEmpty(info.Title);
                    }
                    else if (property == "SavedAtUtc" || property == "LastSavedAtUtc")
                    {
                        reader.Read();
                        DateTime when;
                        if (reader.Value is DateTime)
                            when = (DateTime)reader.Value;
                        else
                        {
                            string raw = reader.Value as string;
                            if (raw == null
                                || !DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                                    DateTimeStyles.RoundtripKind, out when))
                                continue;
                        }
                        if (property == "SavedAtUtc")
                            info.SavedAtUtc = when;
                        else
                            info.LastSavedAtUtc = when;
                    }
                    else if (property == "Messages")
                    {
                        reader.Read();
                        if (reader.TokenType != JsonToken.StartArray)
                        {
                            info.MessageCount = 0;
                            return true;
                        }
                        int count = 0;
                        string fallbackTitle = null;
                        while (reader.Read() && reader.TokenType != JsonToken.EndArray)
                        {
                            if (reader.TokenType == JsonToken.StartObject)
                            {
                                count++;
                                if (needTitleFallback && fallbackTitle == null)
                                {
                                    string role = null, userText = null, content = null;
                                    while (reader.Read() && reader.TokenType == JsonToken.PropertyName)
                                    {
                                        string field = reader.Value as string;
                                        reader.Read();
                                        if (field == "Role")
                                            role = reader.Value as string;
                                        else if (field == "UserText")
                                            userText = reader.Value as string;
                                        else if (field == "Content")
                                            content = reader.Value as string;
                                        else if (reader.TokenType == JsonToken.StartObject
                                            || reader.TokenType == JsonToken.StartArray)
                                            reader.Skip();
                                    }
                                    if (!string.IsNullOrEmpty(role)
                                        && string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string rawText = !string.IsNullOrEmpty(userText) ? userText : content;
                                        if (!string.IsNullOrEmpty(rawText))
                                        {
                                            int paragraph = rawText.IndexOf("\n\n", StringComparison.Ordinal);
                                            if (paragraph > 0)
                                                rawText = rawText.Substring(0, paragraph);
                                            string candidate = MakeTitle(rawText);
                                            if (!string.IsNullOrEmpty(candidate)
                                                && !candidate.StartsWith(SummaryMarker, StringComparison.Ordinal))
                                                fallbackTitle = candidate;
                                        }
                                    }
                                }
                            }
                            else if (reader.TokenType == JsonToken.StartObject
                                || reader.TokenType == JsonToken.StartArray)
                            {
                                reader.Skip();
                            }
                        }
                        info.MessageCount = count;
                        if (fallbackTitle != null)
                            info.Title = fallbackTitle;
                        return true;
                    }
                    else
                    {
                        reader.Read();
                        if (reader.TokenType == JsonToken.StartObject
                            || reader.TokenType == JsonToken.StartArray)
                            reader.Skip();
                    }
                }
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Most recent write time; falls back to the stable header time for old files.</summary>
    public static DateTime EffectiveSavedAtUtc(SessionInfo info)
    {
        if (info == null)
            return DateTime.MinValue;
        return info.LastSavedAtUtc != DateTime.MinValue ? info.LastSavedAtUtc : info.SavedAtUtc;
    }

    public static bool Delete(string dir, string name)
    {
        try
        {
            string fullPath = Path.Combine(dir, SanitizeName(name) + ".json");
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
                return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>Renames a session. Returns an error message, or null on success.</summary>
    public static string Rename(string dir, string oldName, string newName)
    {
        try
        {
            string oldPath = Path.Combine(dir, SanitizeName(oldName) + ".json");
            string newPath = Path.Combine(dir, SanitizeName(newName) + ".json");
            if (!File.Exists(oldPath))
                return "Source session not found.";
            if (File.Exists(newPath))
                return "A session with that name already exists.";
            File.Move(oldPath, newPath);

            // The sidebar and the window title prefer the stored Title, so a
            // rename that left it untouched would look like it did nothing.
            // DateParseHandling.None keeps date-like message text byte-identical,
            // and the temp file + replace keeps the session intact on a crash.
            try
            {
                string json = File.ReadAllText(newPath, Encoding.UTF8);
                JObject root;
                using (JsonTextReader reader = new JsonTextReader(new StringReader(json))
                {
                    DateParseHandling = DateParseHandling.None
                })
                {
                    root = JObject.Load(reader);
                }
                root["Title"] = SanitizeName(newName);
                string tempPath = newPath + ".tmp";
                try
                {
                    File.WriteAllText(tempPath, root.ToString(Formatting.Indented), Encoding.UTF8);
                    try
                    {
                        File.Replace(tempPath, newPath, null);
                    }
                    catch
                    {
                        // Never rewrite in place: a failure mid-copy would truncate
                        // the session file over a cosmetic title update.
                    }
                }
                finally
                {
                    // A failed write or replace must not leave an orphan .tmp in
                    // the sessions folder (List/Delete/RAG only look at *.json).
                    if (File.Exists(tempPath))
                    {
                        try { File.Delete(tempPath); } catch { }
                    }
                }
            }
            catch { }
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}