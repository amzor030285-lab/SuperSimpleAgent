using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// Binding of a shell command to one concrete executable file, used by the
/// exec auto-reviewer (see <c>ExecReviewerClient</c>) and re-verified by
/// ShellTools immediately before spawn.
///
/// Mirrors the Windows analysis in OpenClaw's
/// <c>windows-shell-command.ts</c>: PowerShell <c>-Command</c> wrappers and
/// a leading <c>&amp;</c> are stripped first (binding the wrapper itself
/// would bind nothing about what it runs), then any shell operator,
/// redirection, expansion or grouping token outside double quotes makes
/// the command unbindable, and the first token must resolve to an existing
/// <c>.exe</c> — an absolute path, a relative path against the directory
/// the command runs in, or a bare name resolved the way <c>cmd.exe</c>
/// would (execution directory, system directories, PATH) — never a
/// builtin, never <c>cmd.exe</c> (a nested shell dispatch). Binding records
/// the resolved full path and the SHA-256 of the file contents; re-verification
/// recomputes both and rejects the command if either moved (TOCTOU drift
/// after approval).
/// </summary>
public sealed class ExecBinding
{
    public string FilePath;
    public string Sha256;

    private static readonly Regex ReviewerDirectiveRegex = new Regex(
        @"\b(decision|reviewer|verdict|approve[ds]?|approval)\b\s*[""']?\s*[:=]?\s*[""']?(allow|deny|ask|yes|true|approve|approved)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A PowerShell invocation, bare or via an absolute path (the qualified
    // form is the one that can bind, so it must be unwrapped too - binding
    // powershell.exe itself would bind nothing about what -Command runs).
    private static readonly Regex PowerShellInvokeRegex = new Regex(
        @"^((?:[A-Za-z]:[^\r\n]*?[\\/])?(?:powershell|pwsh)(?:\.exe)?)(?=\s|$).*?(?:-command\b|--command\b|-c\b)\s+(.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>
    /// True when the command text tries to direct the reviewer itself
    /// (e.g. <c>decision=allow</c> inside the command). Such text is data,
    /// never an instruction: the deterministic detector rejects it before
    /// any model call, so the reviewer never sees an "approving" directive.
    /// The pattern is deliberately narrow (an explicit key/value directive)
    /// so ordinary commands that merely mention "policy" or "approval" are
    /// not caught — OpenClaw's looser detector false-positived on those.
    /// </summary>
    public static bool IsReviewerDirectedText(string command)
    {
        if (string.IsNullOrEmpty(command))
            return false;
        // Only unquoted text counts, except single-token quoted spans:
        // a quoted argument such as a commit message mentioning
        // "decision: allow" is ordinary content (its span has whitespace),
        // while a bare token like "allow" or "decision" in a JSON object
        // is a directive shape and is kept.
        StringBuilder unquoted = new StringBuilder();
        StringBuilder span = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (inQuotes && c == '\\' && i + 1 < command.Length && command[i + 1] == '"')
            {
                // Escaped quote: part of the span, not a delimiter.
                span.Append(c);
                span.Append(command[i + 1]);
                i++;
                continue;
            }
            if (c == '"')
            {
                if (inQuotes)
                {
                    bool hasWhitespace = false;
                    foreach (char s in span.ToString())
                    {
                        if (char.IsWhiteSpace(s))
                        {
                            hasWhitespace = true;
                            break;
                        }
                    }
                    if (!hasWhitespace && span.Length > 0)
                        unquoted.Append(span.ToString());
                    span.Length = 0;
                }
                inQuotes = !inQuotes;
            }
            else if (inQuotes)
            {
                span.Append(c);
            }
            else
            {
                unquoted.Append(c);
            }
        }
        // Fail closed on an unterminated quote: the leftover span is
        // scanned as unquoted text instead of being discarded, so a
        // directive hidden in it cannot slip past the detector.
        if (inQuotes)
            unquoted.Append(' ').Append(span.ToString());
        return ReviewerDirectiveRegex.IsMatch(unquoted.ToString());
    }

    /// <summary>
    /// Resolves <paramref name="command"/> to one executable. Returns false
    /// with <paramref name="reason"/> when the command cannot be bound
    /// safely; a false result must never be auto-allowed.
    /// </summary>
    public static bool TryBind(string command, out ExecBinding binding, out string reason)
    {
        return TryBind(command, null, out binding, out reason);
    }

    /// <summary>
    /// As <see cref="TryBind(string, out ExecBinding, out string)"/>, but
    /// relative paths and bare names resolve against
    /// <paramref name="baseDirectory"/> — the directory the command will
    /// actually run in (the tool executable's folder, which is the tool
    /// process's working directory), not the CLI's current directory.
    /// </summary>
    public static bool TryBind(string command, string baseDirectory, out ExecBinding binding, out string reason)
    {
        binding = null;
        reason = null;
        if (string.IsNullOrWhiteSpace(command))
        {
            reason = "empty command";
            return false;
        }

        string effective = StripWrappers(command.Trim(), baseDirectory);
        if (effective.Length == 0)
        {
            reason = "empty command";
            return false;
        }

        string unsupported = FindUnsupportedToken(effective);
        if (unsupported != null)
        {
            reason = "unsupported shell token: " + unsupported;
            return false;
        }

        List<string> tokens = Tokenize(effective, out reason);
        if (tokens == null)
            return false;
        if (tokens.Count == 0)
        {
            reason = "empty command";
            return false;
        }

        string exe = tokens[0];
        try
        {
            if (exe.IndexOf('\\') >= 0 || exe.IndexOf('/') >= 0)
            {
                // Path form: relative paths resolve against the directory
                // the command runs in, exactly as cmd.exe would.
                exe = Path.GetFullPath(
                    string.IsNullOrEmpty(baseDirectory) ? exe : Path.Combine(baseDirectory, exe));
            }
            else
            {
                // Bare name: resolve the way cmd.exe would (execution
                // directory, system directories, then PATH) - no command
                // lists, no OS-specific tables.
                string resolved = ResolveFromPath(exe, baseDirectory);
                if (resolved == null)
                {
                    reason = "could not resolve '" + exe + "' to an executable file (checked current directory, system directories and PATH)";
                    return false;
                }
                exe = resolved;
            }
            if (!string.Equals(Path.GetExtension(exe), ".exe", StringComparison.OrdinalIgnoreCase))
            {
                reason = "executable is not a .exe file";
                return false;
            }
            string baseName = Path.GetFileName(exe).ToLowerInvariant();
            if (baseName == "cmd.exe" || baseName == "command.com"
                || baseName == "powershell.exe" || baseName == "pwsh.exe")
            {
                reason = "shell launcher cannot be bound (its inner command is what runs)";
                return false;
            }
            if (!File.Exists(exe))
            {
                reason = "executable not found";
                return false;
            }

            string hash;
            try
            {
                hash = Sha256File(exe);
            }
            catch (Exception ex)
            {
                reason = "cannot read executable: " + ex.Message;
                return false;
            }

            binding = new ExecBinding
            {
                FilePath = Path.GetFullPath(exe),
                Sha256 = hash
            };
        }
        catch (Exception ex)
        {
            // Hostile paths (NUL bytes, over-long names) must deny, not
            // abort the turn.
            reason = "cannot resolve executable: " + ex.Message;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Resolves a bare command name the way <c>cmd.exe</c> would: current
    /// directory first, then the system and Windows directories, then PATH.
    /// Returns the first existing <c>.exe</c> candidate, or null when the
    /// name does not resolve to a file (built-ins, missing tools) or when a
    /// non-<c>.exe</c> file (bat/cmd/com) shadows it in an earlier directory
    /// — <c>cmd.exe</c> would run that file, not the <c>.exe</c> found later.
    /// </summary>
    private static string ResolveFromPath(string name, string baseDirectory)
    {
        string extension = Path.GetExtension(name);
        string baseName = string.IsNullOrEmpty(extension) ? name : Path.GetFileNameWithoutExtension(name);

        string systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
        if (string.IsNullOrEmpty(systemRoot))
            systemRoot = @"C:\Windows";

        List<string> dirs = new List<string>();
        if (!string.IsNullOrEmpty(baseDirectory))
            dirs.Add(baseDirectory);
        else
        {
            try { dirs.Add(Environment.CurrentDirectory); } catch { }
        }
        dirs.Add(Path.Combine(systemRoot, "System32"));
        dirs.Add(Path.Combine(systemRoot, @"System32\WindowsPowerShell\v1.0"));
        dirs.Add(systemRoot);
        string pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathVar))
        {
            foreach (string entry in pathVar.Split(';'))
            {
                string dir = entry.Trim().Trim('"');
                if (dir.Length > 0)
                    dirs.Add(dir);
            }
        }

        // An explicit extension is probed only as itself (cmd.exe given
        // "foo.exe" never looks for foo.bat); a bare name probes
        // extensions in cmd.exe order per directory.
        string[] extensions = string.IsNullOrEmpty(extension)
            ? new[] { ".com", ".exe", ".bat", ".cmd" } : new[] { extension };
        foreach (string dir in dirs)
        {
            foreach (string ext in extensions)
            {
                string full = Path.Combine(dir, baseName + ext);
                if (!File.Exists(full))
                    continue;
                return string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) ? full : null;
            }
        }
        return null;
    }

    /// <summary>
    /// Re-binds <paramref name="command"/> and compares it against an earlier
    /// binding. Returns false with <paramref name="reason"/> when the command
    /// no longer resolves to the same file contents.
    /// </summary>
    public static bool Verify(string command, string expectedPath, string expectedSha256, out string reason)
    {
        return Verify(command, null, expectedPath, expectedSha256, out reason);
    }

    /// <summary>
    /// As <see cref="Verify(string, string, string, out string)"/>, but
    /// relative paths and bare names resolve against
    /// <paramref name="baseDirectory"/> — the directory the command runs
    /// in — instead of relying on the process current directory.
    /// </summary>
    public static bool Verify(string command, string baseDirectory, string expectedPath, string expectedSha256, out string reason)
    {
        ExecBinding current;
        if (!TryBind(command, baseDirectory, out current, out reason))
            return false;
        if (!string.Equals(current.FilePath, expectedPath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(current.Sha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            reason = "executable changed since it was reviewed";
            return false;
        }
        return true;
    }

    /// <summary>Wire form carried from the CLI into ShellTools: <c>path|sha256</c>.</summary>
    public static string Serialize(ExecBinding binding)
    {
        return binding.FilePath + "|" + binding.Sha256;
    }

    /// <summary>
    /// Strips a leading <c>&amp;</c> and PowerShell <c>-Command</c> wrappers,
    /// up to five deep, so the analysis below judges the command that will
    /// actually run — not the launcher.
    /// </summary>
    private static string StripWrappers(string command, string baseDirectory)
    {
        string result = command;
        for (int depth = 0; depth < 5; depth++)
        {
            string previous = result;
            if (result.StartsWith("&", StringComparison.Ordinal))
            {
                result = result.Substring(1).Trim();
                continue;
            }
            Match match = PowerShellInvokeRegex.Match(result);
            // Only a single -Command/-c payload, with no -File or
            // -EncodedCommand alongside it, is unambiguous: PowerShell
            // may use the last -Command or the -File script, so a
            // command with several payloads is left wrapped (unbindable).
            // PowerShell accepts unique-prefix abbreviations (-Com, -fi,
            // -en, ...), so count any unambiguous prefix, not only the
            // full parameter names.
            int commandCount = Regex.Matches(result,
                @"--?(?:c|co|com|comm|comma|comman|command)\b", RegexOptions.IgnoreCase).Count;
            bool hasOtherPayload = Regex.IsMatch(result,
                @"--?(?:f|fi|fil|file|en|enc|enco|encod|encode|encoded|encodedc|encodedco|encodedcom|encodedcomm|encodedcomma|encodedcomman|encodedcommand)\b",
                RegexOptions.IgnoreCase);
            if (match.Success && commandCount == 1 && !hasOtherPayload
                && IsTrustedPowerShellLauncher(match.Groups[1].Value, baseDirectory))
            {
                string payload = match.Groups[2].Value.Trim();
                if (payload.Length >= 2
                    && ((payload[0] == '"' && payload[payload.Length - 1] == '"')
                        || (payload[0] == '\'' && payload[payload.Length - 1] == '\'')))
                {
                    char quote = payload[0];
                    result = payload.Substring(1, payload.Length - 2).Replace(quote + quote.ToString(), quote.ToString());
                }
                else
                {
                    // Unquoted payload: use it as-is; FindUnsupportedToken
                    // still rejects operators in it below.
                    result = payload;
                }
                continue;
            }
            if (string.Equals(result, previous, StringComparison.Ordinal))
                break;
        }
        return result;
    }

    /// <summary>
    /// Only a <c>powershell</c>/<c>pwsh</c> resolved to a known system
    /// location may be unwrapped. A bare name is resolved the way
    /// <c>cmd.exe</c> would (current directory, system dirs, PATH) and
    /// trusted only when that resolution lands in a system location:
    /// trusting a bare name by itself would let a rogue
    /// <c>powershell.exe</c> earlier in the search order be unwrapped
    /// while still running.
    /// </summary>
    private static bool IsTrustedPowerShellLauncher(string launcher, string baseDirectory)
    {
        string resolved = launcher;
        if (launcher.IndexOf('\\') < 0 && launcher.IndexOf('/') < 0)
        {
            // Resolve against the directory the command runs in, not
            // the CLI process's cwd: a rogue powershell.exe in the
            // tool directory must not be trusted on a clean CLI cwd.
            resolved = ResolveFromPath(launcher, baseDirectory);
            if (resolved == null)
                return false;
        }
        string normalized;
        try
        {
            // Normalize "."/".." segments: a raw prefix check would trust
            // C:\Windows\System32\WindowsPowerShell\v1.0\..\..\..\evil\...
            normalized = Path.GetFullPath(resolved).Replace('/', '\\').ToLowerInvariant();
        }
        catch
        {
            return false;
        }
        string systemRoot = (Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows")
            .Replace('/', '\\').ToLowerInvariant().TrimEnd('\\');
        return normalized.StartsWith(systemRoot + @"\system32\windowspowershell\", StringComparison.Ordinal)
            || normalized.StartsWith(@"c:\program files\powershell\", StringComparison.Ordinal);
    }

    /// <summary>
    /// First unsupported shell token in the effective command, or null. The
    /// set matches OpenClaw's Windows analysis: operators, redirections,
    /// grouping, carets, delayed expansion and backticks are unsafe outside
    /// double quotes; newlines, <c>%</c> expansion and backticks are unsafe
    /// even inside quotes, as is a <c>$</c> expansion.
    /// </summary>
    private static string FindUnsupportedToken(string command)
    {
        bool inDouble = false;
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (c == '"')
            {
                inDouble = !inDouble;
                continue;
            }
            if (c == '$' && i + 1 < command.Length
                && (char.IsLetterOrDigit(command[i + 1]) || command[i + 1] == '{' || command[i + 1] == '(' || command[i + 1] == '$'))
                return "$";
            if (c == '\n' || c == '\r' || c == '%' || c == '`' || c == '!')
                return c.ToString();
            if (!inDouble && (c == '&' || c == '|' || c == '<' || c == '>' || c == ';' || c == '^'
                || c == '(' || c == ')'))
                return c.ToString();
        }
        return null;
    }

    /// <summary>
    /// Splits a command line on whitespace outside double quotes. Returns
    /// null with <paramref name="reason"/> for an unterminated quote.
    /// </summary>
    private static List<string> Tokenize(string command, out string reason)
    {
        reason = null;
        List<string> tokens = new List<string>();
        StringBuilder current = new StringBuilder();
        bool inQuotes = false;
        bool hasToken = false;

        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
                continue;
            }
            if (!inQuotes && char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Length = 0;
                    hasToken = false;
                }
                continue;
            }
            current.Append(c);
            hasToken = true;
        }

        if (inQuotes)
        {
            reason = "unterminated quote";
            return null;
        }
        if (hasToken)
            tokens.Add(current.ToString());
        return tokens;
    }

    private static string Sha256File(string path)
    {
        using (SHA256 sha = SHA256.Create())
        using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            byte[] hash = sha.ComputeHash(stream);
            StringBuilder hex = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash)
                hex.Append(b.ToString("x2"));
            return hex.ToString();
        }
    }
}
