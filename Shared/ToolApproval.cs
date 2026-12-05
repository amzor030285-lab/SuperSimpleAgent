using System;

/// <summary>
/// Shared tool-approval prompt text used by CLI output and GUI parsing.
/// </summary>
public static class ToolApproval
{
    public const string RunToolPrefix = "Run tool: ";
    public const string ApprovalPrompt = "Approve? (Y/N): ";
    public const string ConfidencePrefix = "Jev confidence: ";

    /// <summary>
    /// Tool result the model sees when the gate declined an auto-mode call and
    /// the retry budget is not spent yet. It deliberately does not repeat the
    /// gate's verdict or confidence: the model could use them as an oracle to
    /// search for a variant the gate lets through.
    /// </summary>
    public const string GateDeniedFormat =
        "error: the approval gate did not run this call. Rewrite it as a narrower, safer variant and try again ({0} of {1}); do not repeat the same call.";

    public static string UnescapeArguments(string arguments)
    {
        if (string.IsNullOrEmpty(arguments))
            return string.Empty;

        // Collapse literal backslashes first so path fragments like \test
        // are not mistaken for \t / \n / \r escapes.
        return arguments
            .Replace("\\\\", "\u0000")
            .Replace("\\n", "\n")
            .Replace("\\r", "\r")
            .Replace("\\t", "\t")
            .Replace("\\\"", "\"")
            .Replace("\\'", "'")
            .Replace("\u0000", "\\");
    }

    public static string FormatApprovalMessage(string toolName, string arguments, string confidenceText = null)
    {
        string formattedArguments = UnescapeArguments(arguments);
        string message = RunToolPrefix + toolName + "\n";
        if (!string.IsNullOrEmpty(confidenceText))
            message += ConfidencePrefix + confidenceText + "\n";
        message += formattedArguments;
        return message;
    }

    public static bool TryParseApprovalPrompt(string text, out string toolName, out string arguments)
    {
        string confidence;
        return TryParseApprovalPrompt(text, out toolName, out arguments, out confidence);
    }

    /// <summary>
    /// Parses an approval block, keeping the optional Jev confidence line for
    /// callers that render their own dialog instead of reusing the CLI text.
    /// </summary>
    public static bool TryParseApprovalPrompt(string text, out string toolName,
        out string arguments, out string confidence)
    {
        toolName = null;
        arguments = null;
        confidence = null;

        if (string.IsNullOrEmpty(text))
            return false;

        int promptIndex = text.LastIndexOf(ApprovalPrompt, StringComparison.Ordinal);
        if (promptIndex < 0)
            return false;

        string block = text.Substring(0, promptIndex);
        int runIndex = block.LastIndexOf(RunToolPrefix, StringComparison.Ordinal);
        if (runIndex < 0)
            return false;

        int nameStart = runIndex + RunToolPrefix.Length;
        int nameEnd = block.IndexOf('\n', nameStart);
        if (nameEnd < 0)
            return false;

        toolName = block.Substring(nameStart, nameEnd - nameStart).Trim();

        string rest = block.Substring(nameEnd + 1);

        if (rest.StartsWith(ConfidencePrefix, StringComparison.Ordinal))
        {
            int confidenceLineEnd = rest.IndexOf('\n');
            string confidenceLine = confidenceLineEnd >= 0
                ? rest.Substring(0, confidenceLineEnd)
                : rest;
            confidence = confidenceLine.Substring(ConfidencePrefix.Length).Trim();
            rest = confidenceLineEnd >= 0 ? rest.Substring(confidenceLineEnd + 1) : string.Empty;
        }

        arguments = rest.TrimEnd('\r', '\n', ' ');
        return true;
    }

    public const string ModeAsk = "ask";
    public const string ModeAuto = "auto";
    public const string ModeConfig = "config";

    /// <summary>
    /// The four tool-approval modes in GUI cycle order. Plan mode is last, so
    /// leaving plan lands on ask - the most conservative approval mode.
    /// </summary>
    private static readonly string[] ModeCycle =
    {
        ModeAsk,
        ModeAuto,
        ModeConfig,
        PlanMode.ModePlan,
    };

    /// <summary>
    /// Validates a tool-approval mode name: ask = confirm every tool call,
    /// auto = never confirm, config = confirm only the toolsRequiringApproval tools,
    /// plan = read-only except for the plan file.
    /// </summary>
    public static bool IsValidMode(string mode)
    {
        return string.Equals(mode, ModeAsk, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, ModeAuto, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, ModeConfig, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, PlanMode.ModePlan, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The mode following <paramref name="mode"/> in the GUI cycle.</summary>
    public static string NextModeInCycle(string mode)
    {
        string normalized = NormalizeMode(mode);
        if (normalized == null)
            return ModeAsk;

        for (int i = 0; i < ModeCycle.Length; i++)
        {
            if (string.Equals(ModeCycle[i], normalized, StringComparison.Ordinal))
                return ModeCycle[(i + 1) % ModeCycle.Length];
        }

        return ModeAsk;
    }

    /// <summary>True while the read-only plan mode is selected.</summary>
    public static bool IsPlanMode(string mode)
    {
        return string.Equals(mode, PlanMode.ModePlan, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Canonical lowercase mode name, or null when the input is not a mode.</summary>
    public static string NormalizeMode(string mode)
    {
        return IsValidMode(mode) ? mode.ToLowerInvariant() : null;
    }
}
