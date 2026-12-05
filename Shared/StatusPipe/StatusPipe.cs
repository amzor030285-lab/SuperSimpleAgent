using System;
using System.Globalization;

/// <summary>
/// Named-pipe status channel: CLI hosts SuperSimpleAgent.Status.{pid}; GUI connects by child PID.
/// Wire format lines (UTF-8, one per message):
///   STATUS tokens=1234
///   STATUS ready
///   STATUS running_tool=read_website
///   STATUS running_tool=
///   STATUS indexing=start total=42
///   STATUS indexing=progress current=7 total=42 file=notes.md
///   STATUS indexing=embedding current=32 total=100
///   STATUS indexing=done files=5
///   STATUS indexing=cleared
///   STATUS indexing=error message=...
///   STATUS approval_mode=auto
/// </summary>
public static partial class StatusPipe
{
    public const string PipeNamePrefix = "SuperSimpleAgent.Status.";

    public static string GetPipeName(int processId)
    {
        return PipeNamePrefix + processId.ToString(CultureInfo.InvariantCulture);
    }

    private static bool TryStripPrefix(string line, string prefix, out string rest)
    {
        rest = null;
        if (string.IsNullOrEmpty(line))
            return false;

        line = line.Trim();
        if (!line.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        rest = line.Substring(prefix.Length).Trim();
        return true;
    }

    private static string SanitizeToken(string value)
    {
        if (value == null)
            return string.Empty;
        return value.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private static int ParseIntArg(string args, string key)
    {
        string raw = ParseStringArg(args, key);
        int value;
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            return value;
        return 0;
    }

    private static string ParseStringArg(string args, string key)
    {
        if (string.IsNullOrEmpty(args))
            return string.Empty;

        string needle = key + "=";
        int start = args.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return string.Empty;

        start += needle.Length;

        // Error messages (and similar free-text) may contain spaces; take the rest of the line.
        if (string.Equals(key, "message", StringComparison.OrdinalIgnoreCase))
            return args.Substring(start).Trim();

        int end = start;
        while (end < args.Length && args[end] != ' ')
            end++;
        return args.Substring(start, end - start);
    }

    public const string ReadyLine = "STATUS ready";

    public static bool TryParseReadyLine(string line)
    {
        if (string.IsNullOrEmpty(line))
            return false;
        return string.Equals(line.Trim(), ReadyLine, StringComparison.Ordinal);
    }

    public const string TokensPrefix = "STATUS tokens=";

    public static bool TryParseStatusLine(string line, out int tokens)
    {
        tokens = 0;
        string value;
        if (!TryStripPrefix(line, TokensPrefix, out value))
            return false;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out tokens);
    }

    public const string RunningToolPrefix = "STATUS running_tool=";

    /// <summary>
    /// Parses "STATUS running_tool=&lt;name&gt;". An empty name means no tool is
    /// running; the tool name never contains spaces.
    /// </summary>
    public static bool TryParseRunningToolLine(string line, out string toolName)
    {
        toolName = null;
        string rest;
        if (!TryStripPrefix(line, RunningToolPrefix, out rest))
            return false;
        toolName = SanitizeToken(rest);
        return true;
    }

    public const string ApprovalModePrefix = "STATUS approval_mode=";

    /// <summary>
    /// Parses "STATUS approval_mode=&lt;mode&gt;". The mode is one of the four
    /// approval modes and never contains spaces.
    /// </summary>
    public static bool TryParseApprovalModeLine(string line, out string mode)
    {
        mode = null;
        string rest;
        if (!TryStripPrefix(line, ApprovalModePrefix, out rest))
            return false;
        mode = SanitizeToken(rest);
        return true;
    }
}
