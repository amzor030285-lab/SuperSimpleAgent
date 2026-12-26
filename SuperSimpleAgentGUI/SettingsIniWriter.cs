using System;
using System.Collections.Generic;
using System.IO;

namespace SuperSimpleAgentGUI
{
    /// <summary>
    /// Shared LLMSettings.ini writer for Options and the first-run onboarding wizard.
    /// </summary>
    public static class SettingsIniWriter
    {
        /// <summary>
        /// Escapes a system prompt for INI storage (backslash, newlines, tabs).
        /// </summary>
        public static string EscapePromptForStorage(string prompt)
        {
            if (string.IsNullOrEmpty(prompt))
                return string.Empty;

            return prompt.Replace("\\", "\\\\")
                        .Replace("\r\n", "\\n")
                        .Replace("\n", "\\n")
                        .Replace("\r", "\\r")
                        .Replace("\t", "\\t");
        }

        private static void AddIniSection(List<string> allLines, string name, List<string> lines)
        {
            lines.Sort(StringComparer.OrdinalIgnoreCase);
            if (allLines.Count > 0)
                allLines.Add(string.Empty);
            allLines.Add("[" + name + "]");
            allLines.AddRange(lines);
        }

        /// <summary>
        /// Writes an INI file from an ordered list of (section name, lines) pairs.
        /// This is the single place that touches disk for LLMSettings.ini.
        /// </summary>
        public static void WriteSections(string path, IEnumerable<KeyValuePair<string, List<string>>> sections)
        {
            var allLines = new List<string>();
            foreach (var section in sections)
                AddIniSection(allLines, section.Key, section.Value);
            File.WriteAllLines(path, allLines);
        }

        /// <summary>
        /// Writes a complete LLMSettings.ini with System values from onboarding
        /// and defaults for Appearance, RAG, and Tools.
        /// </summary>
        public static void WriteInitialConfig(
            string path,
            string apiKey,
            string llmServer,
            string model,
            string sysPrompt,
            int contextWindowSize,
            string approvalMode = "config")
        {
            var sections = new List<KeyValuePair<string, List<string>>>
            {
                new KeyValuePair<string, List<string>>("Appearance", GetDefaultAppearanceSettings()),
                new KeyValuePair<string, List<string>>("RAG", GetDefaultRagSettings()),
                // chatpath stays empty on a fresh install: the CLI detects the path from
                // llmserver, which is right for every provider that keeps the version in
                // the base URL.
                new KeyValuePair<string, List<string>>("System", GetSystemSettings(apiKey, llmServer, string.Empty, model, sysPrompt, contextWindowSize, approvalMode: approvalMode)),
                new KeyValuePair<string, List<string>>("Workspace", GetDefaultWorkspaceSettings()),
                new KeyValuePair<string, List<string>>("Tools", GetDefaultToolSettings()),
            };
            WriteSections(path, sections);
        }

        public static List<string> GetSystemSettings(
            string apiKey,
            string llmServer,
            string chatPath,
            string model,
            string sysPrompt,
            int contextWindowSize,
            bool repetitionGuard = false,
            int requestTimeout = 300,
            int streamStallTimeout = 120,
            string approvalMode = null)
        {
            var lines = new List<string>
            {
                "apikey=" + SecretProtector.Protect(apiKey),
                "chatpath=" + (chatPath ?? string.Empty).Trim(),
                "contextWindowSize=" + contextWindowSize,
                "llmserver=" + (llmServer ?? string.Empty),
                "model=" + (model ?? string.Empty),
                "repetitionguard=" + (repetitionGuard ? "1" : "0"),
                "requesttimeout=" + requestTimeout,
                "streamstalltimeout=" + streamStallTimeout,
                "sysprompt=\"" + EscapePromptForStorage(sysPrompt) + "\"",
            };

            // The tool approval mode lives in the file: the CLI reads it back on
            // /reload, so a save that dropped the key would silently reset the
            // mode the user picked with the GUI button.
            if (!string.IsNullOrEmpty(approvalMode))
                lines.Add("approvalmode=" + approvalMode);

            return lines;
        }

        public static List<string> GetWorkspaceSettings(
            bool enabled,
            string path,
            int maxKb)
        {
            if (maxKb < 1)
                maxKb = Workspace.DefaultMaxKb;
            return new List<string>
            {
                "workspaceenabled=" + (enabled ? "1" : "0"),
                "workspacepath=" + (path ?? string.Empty).Trim(),
                "workspacemaxkb=" + maxKb,
            };
        }

        private static List<string> GetDefaultWorkspaceSettings()
        {
            return GetWorkspaceSettings(true, string.Empty, Workspace.DefaultMaxKb);
        }

        private static List<string> GetDefaultAppearanceSettings()
        {
            return new List<string>
            {
                "assistantname=" + AppConstants.DefaultAssistantName,
                "codeblockfontfamily=",
                "customfontfamily=",
                "fontsize=" + AppConstants.DefaultChatFontSize,
                "historysidebar=1",
                "markdownparsing=1",
                "thinkingdisplay=collapsed",
                "toolcalldisplay=collapsed",
                "tooloutputdisplay=shown",
            };
        }

        private static List<string> GetDefaultRagSettings()
        {
            string allowedExt = RagExtensionList.FormatForStorage(AppConstants.DefaultRagAllowedExtensions);
            return new List<string>
            {
                "ragenabled=0",
                "historyragenabled=0",
                "historyragcount=3",
                "historyragminscore=0.35",
                "ragallowedextensions=" + allowedExt,
                "indexchunkoverlap=10",
                "indexchunklines=60",
                "embeddingsapikey=",
                "embeddingsendpoint=",
                "embeddingsmodel=",
                "ragknowledgepath=",
                "ragmaxsnippetlength=2000",
                "ragmaxresults=5",
                "ragretrievemode=newchat",
            };
        }

        private static List<string> GetDefaultToolSettings()
        {
            return new List<string>
            {
                "tools=",
                "toolsrequiringapproval=" + AppConstants.DefaultToolsRequiringApproval,
                "maxconsecutivefailedtoolcalls=10",
                "autoguardenabled=1",
                // Credential masking of tool output. No UI control yet; the value is
                // carried through by the Options window so saving does not reset it.
                "redactsecrets=1",
                // Jev decision gate: off until a System One endpoint is configured.
                // The screen switches default on: with a configured endpoint the
                // gate answers in every approval mode it can reach.
                "jevapikey=",
                "jevbaseurl=",
                "jevmodel=",
                "showjevconfidence=1",
                "jevscreenask=1",
                "jevscreenconfig=1",
                "jevscreenauto=1",
                // Auto mode hands a gate-declined call back to the model this many
                // times before the human is asked. 0 restores the old behaviour.
                "jevretrylimit=3",
                // Exec auto-reviewer: in auto mode only, the main model judges
                // run_shell_command calls (binding + allow/deny/ask). On by
                // default so auto mode needs no extra setup; off switches the
                // layer out entirely and the Jev gate / guard behave as before.
                "autoreviewenabled=1",
                "autoreviewtools=run_shell_command",
                "autoreviewtimeoutms=30000",
                "autoreviewmaxdenials=3",
                "autoreviewmodel=",
            };
        }
    }
}
