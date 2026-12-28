using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using SuperSimpleAgentCLI.RAG;

namespace SuperSimpleAgentCLI
{
    internal class Program
    {
        public static ConfigHandler Config;
        public static StatusPipeServer StatusPipe;
        public static ControlPipeServer ControlPipe;

        // Print interactive CLI instructions
        private static readonly string[] ValidReasoningEfforts =
        {
            "none", "minimal", "low", "medium", "high", "xhigh"
        };

        static void PrintCliInstructions()
        {
            ChatOutput.WriteLine("Commands (/help repeats this, Tab completes):");
            ChatOutput.WriteLine("  context    /clear  /compact  /compactfull");
            ChatOutput.WriteLine("  knowledge  /buildindex  /clearindex");
            ChatOutput.WriteLine("  modes      /approval <ask|auto|config|plan>  /plan [on|off]  /reasoning [effort]");
            ChatOutput.WriteLine("  sessions   /save [name]  /load keyword  /sessions  /delete name  /rename old new");
            ChatOutput.WriteLine("  media      /image \"path\" prompt");
            ChatOutput.WriteLine("  app        /reload  /exit");
        }

        static bool TryParseImageCommand(string input, out string imagePath, out string textPrompt)
        {
            imagePath = null;
            textPrompt = null;

            if (input.Length < 8 || !input.StartsWith("/image "))
                return false;

            int quoteStart = input.IndexOf('"', 7);
            int quoteEnd = input.IndexOf('"', quoteStart + 1);

            if (quoteStart == -1 || quoteEnd == -1)
                return false;

            imagePath = input.Substring(quoteStart + 1, quoteEnd - quoteStart - 1);
            textPrompt = (quoteEnd + 1 < input.Length)
                ? input.Substring(quoteEnd + 1).TrimStart(' ', '\t')
                : string.Empty;
            return true;
        }

        static bool IsValidReasoningEffort(string effort)
        {
            foreach (string valid in ValidReasoningEfforts)
            {
                if (string.Equals(valid, effort, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Reads an image file into base64. On failure prints the error and
        /// returns false.
        /// </summary>
        static bool TryEncodeImage(string path, out string base64, out string mime)
        {
            try
            {
                base64 = ImageEncoder.ImageFileToBase64(path, out mime);
                return true;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Error processing image: " + e.Message);
                base64 = null;
                mime = null;
                return false;
            }
        }

        /// <summary>
        /// Applies an approval mode and keeps the token/status figures honest.
        /// The tools array and the system prompt both shrink or grow when plan
        /// mode goes on or off, so the cached overhead has to be recomputed.
        /// </summary>
        static void ApplyApprovalMode(LLMClient client, string mode, List<string> enabledTools, List<LLMClient.ChatMessage> conversation)
        {
            bool wasPlan = ToolApproval.IsPlanMode(client.ApprovalMode);
            client.ApprovalMode = mode;
            bool isPlan = ToolApproval.IsPlanMode(mode);

            // The GUI shows the mode on its button: tell it the new value, so the
            // button shows what the CLI really does even when the mode was
            // changed from the CLI prompt instead of the GUI.
            if (StatusPipe != null)
                StatusPipe.PublishApprovalMode(mode);

            if (wasPlan != isPlan && conversation != null)
            {
                string marker = isPlan ? PlanMode.EnterPlanMessage() : PlanMode.ExitPlanMessage();

                // Back-to-back toggles (no chat between them) must not stack two
                // synthetic "user" messages: some OpenAI-compatible endpoints reject
                // non-alternating roles, which would break the user's next message.
                LLMClient.ChatMessage last = conversation.Count > 0
                    ? conversation[conversation.Count - 1]
                    : default(LLMClient.ChatMessage);
                if (last.Content == PlanMode.EnterPlanMessage() || last.Content == PlanMode.ExitPlanMessage())
                {
                    LLMClient.ChatMessage replaced = last;
                    replaced.Content = marker;
                    conversation[conversation.Count - 1] = replaced;
                }
                else
                {
                    conversation.Add(new LLMClient.ChatMessage
                    {
                        Role = "user",
                        Content = marker
                    });
                }
            }

            if (enabledTools == null)
                return;

            try
            {
                client.RefreshBaseCharacterOverhead(enabledTools);
            }
            catch (Exception ex)
            {
                // The status figures are cosmetic; never fail the mode change over
                // them, but leave a trace so a persistently stale figure is explainable.
                Console.Error.WriteLine("note: could not refresh context overhead: " + ex.Message);
            }
        }

        /// <summary>
        /// Resolves a /load argument to an existing session name: exact match first,
        /// then a case-insensitive prefix match on the listed sessions. Returns null
        /// when nothing matches.
        /// </summary>
        static string ResolveSessionName(string sessionsDir, string keyword)
        {
            keyword = (keyword ?? string.Empty).Trim();
            List<SessionStore.SessionInfo> sessions = SessionStore.List(sessionsDir);
            if (sessions.Count == 0)
                return null;

            if (keyword.Length > 0)
            {
                foreach (SessionStore.SessionInfo info in sessions)
                {
                    if (string.Equals(info.Name, keyword, StringComparison.OrdinalIgnoreCase))
                        return info.Name;
                }
                foreach (SessionStore.SessionInfo info in sessions)
                {
                    if (info.Name.StartsWith(keyword, StringComparison.OrdinalIgnoreCase))
                        return info.Name;
                }
                return null;
            }

            // No keyword: load the most recent session.
            return sessions[0].Name;
        }

        static void PrintSessionList(string sessionsDir)
        {
            List<SessionStore.SessionInfo> sessions = SessionStore.List(sessionsDir);
            if (sessions.Count == 0)
            {
                ChatOutput.WriteLine("No saved sessions.");
                return;
            }

            foreach (SessionStore.SessionInfo info in sessions)
            {
                DateTime savedUtc = SessionStore.EffectiveSavedAtUtc(info);
                string when = savedUtc != DateTime.MinValue
                    ? savedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                    : "unknown";
                double kb = (double)info.SizeBytes / 1024.0;
                string titled = string.IsNullOrEmpty(info.Title) ? string.Empty : "  -  " + info.Title;
                ChatOutput.WriteLine("  " + info.Name + titled + "  (" + when + ", " + info.MessageCount + " messages, " + kb.ToString("F1") + " KB)");
            }
        }

        // Windows XP (5.x) has no UTF-8 console code page; its console decodes
        // byte streams with the OEM code page (CP866 on Russian systems).
        private static bool IsWindowsXpOrEarlier()
        {
            return Environment.OSVersion.Platform == PlatformID.Win32NT
                && Environment.OSVersion.Version.Major < 6;
        }

        // .NET 4.0 has no Console.IsOutputRedirected. GetStdHandle resolves the
        // real stdout handle (the CRT descriptor number 1 is not a Windows
        // handle and is invalid in a fresh process, so it must not be passed
        // to kernel32 directly); GetFileType then says whether it is a live
        // console (FILE_TYPE_CHAR) or a pipe/file.
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U4)]
        private static extern uint GetFileType(IntPtr hFile);

        // The system's OEM code page (e.g. 866 on Russian installs). On XP we
        // reset the console to this instead of leaving it on UTF-8.
        [DllImport("kernel32.dll")]
        private static extern int GetOEMCP();

        private static bool StdoutIsConsole()
        {
            const uint FileTypeChar = 2;
            const int StdOutputHandle = -11;
            return GetFileType(GetStdHandle(StdOutputHandle)) == FileTypeChar;
        }

        static void Main(string[] args)
        {
            // Windows XP's console does not support UTF-8 (65001) as a console
            // code page: Cyrillic input and display diverge, and an earlier CLI
            // build forced 65001 and left it set on the console even after exit.
            // When stdout is a live console on XP-or-earlier, explicitly reset both
            // input and output to the system OEM code page (866 on Russian installs)
            // so Cyrillic round-trips no matter what state the console is in. The
            // GUI always pipes stdout, and on every later OS the UTF-8 path below
            // stays active.
            if (StdoutIsConsole() && IsWindowsXpOrEarlier())
            {
                int oemCp = GetOEMCP();
                Console.InputEncoding = Encoding.GetEncoding(oemCp);
                Console.OutputEncoding = Encoding.GetEncoding(oemCp);
            }
            else
            {
                Console.InputEncoding = Encoding.UTF8;
                // Keep the console itself in UTF-8 mode so Cyrillic banners render
                // when the CLI is run standalone (no-op when stdout is a pipe).
                Console.OutputEncoding = Encoding.UTF8;
                // Route stdout through a plain UTF-8 StreamWriter (no BOM). Relying
                // on Console.OutputEncoding alone is unsafe for surrogate-pair
                // characters on older consoles. A plain StreamWriter encodes via
                // UTF8Encoding (pure managed code), so the GUI's UTF-8 pipe reader
                // always sees the true code points on every OS.
                Console.SetOut(new StreamWriter(
                    Console.OpenStandardOutput(), new UTF8Encoding(false)));
            }
            TlsConfig.EnsureModernProtocols();

            // Load configuration
            Config = new ConfigHandler(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "LLMSettings.ini"));
            Workspace.Bind(Config);
            // Best effort only: an unwritable workspace is reported on Options ->
            // Workspace rather than turned into a CLI error turn by the GUI.
            Workspace.EnsureStateFoldersBestEffort();

            // Always-on status pipe for GUI (and optional external monitors)
            StatusPipe = new StatusPipeServer();
            StatusPipe.Start();

            // Control pipe: lets the GUI abort the current generation.
            ControlPipe = new ControlPipeServer();
            ControlPipe.Start();

            try
            {
                using (var registry = new ToolRegistry(Config))
                    Run(args, registry);
            }
            finally
            {
                StatusPipe.Dispose();
                StatusPipe = null;
                ControlPipe.Dispose();
                ControlPipe = null;
            }
        }

        static void Run(string[] args, ToolRegistry registry)
        {
            // Initialize tool registry and load tools from tools/ directory
            string toolsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");
            registry.LoadToolsFromDirectory(toolsDir);

            // Initialize LLMClient
            LLMClient client = new LLMClient(Config, registry);

            // Auto-RAG index check on launch when enabled
            RagHost.Initialize(Config);

            // Get enabled tools
            List<string> enabledTools = Config.GetConfigList("tools");

            // Get tools requiring approval
            List<string> toolsRequiringApproval = Config.GetConfigList(
                "toolsrequiringapproval", AppConstants.DefaultToolsRequiringApproval);

            // Tool approval mode: ask (confirm every call), auto (never confirm),
            // config (confirm only the tools listed above).
            client.ApprovalMode = ToolApproval.NormalizeMode(Config.GetConfigValue("approvalmode"))
                ?? AppConstants.DefaultApprovalMode;

            string assistantName = Config.GetConfigValue("assistantname");
            if (string.IsNullOrWhiteSpace(assistantName))
                assistantName = AppConstants.DefaultAssistantName;

            // Conversation storage
            List<LLMClient.ChatMessage> conversation = new List<LLMClient.ChatMessage>();

            // Token status starts at 0; base overhead is measured on the first real request.
            client.PublishStatusTokens(0);

            // Sessions live beside the EXE, unless an explicit workspace owns
            // the mutable state (workspace\.ssa\sessions).
            string sessionsDir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);

            // An explicit "--session <name>" (used by the in-app scheduler) targets a
            // dedicated session file instead of the reserved "lastsession" mirror. It
            // is scanned before the restore so the right conversation is loaded.
            string sessionTarget = "lastsession";
            bool explicitSession = false;
            string sessionTitle = null;
            int sessionIndex = -1;
            for (int i = 0; i < args.Length; i++)
            {
                string tok = args[i];
                if (tok == "--session")
                {
                    if (i + 1 >= args.Length)
                    {
                        Console.Error.WriteLine("Error: --session flag requires a value.");
                        return;
                    }
                    sessionTarget = args[i + 1];
                    explicitSession = true;
                    sessionIndex = i;
                    break;
                }
                // A flag that consumes the next token: skip both.
                if (tok == "--reasoning-effort" || tok == "--approval" || tok == "--image")
                {
                    i++;
                    continue;
                }
                // Flag that takes no value.
                if (tok == "--no-banners" || tok == "-o" || tok == "--output-only")
                    continue;
                // First prompt word reached: any later "--session" is prompt content,
                // not a flag, so stop scanning for it here.
                break;
            }

            // Restore the most recent session so a freshly reopened app picks up
            // where the user left off instead of silently starting a blank chat
            // (which previously overwrote "lastsession" on the first new message).
            List<LLMClient.ChatMessage> restored = null;
            int restoredCount = 0;
            if (SessionStore.Load(sessionsDir, sessionTarget, out restored, out sessionTitle)
                && restored.Count > 0)
            {
                conversation.AddRange(restored);
                restoredCount = restored.Count;
            }
            // The chat that is open right now: history RAG must never retrieve it
            // as a "past" chat, whichever file it was saved under.
            string activeSessionName = SessionStore.SanitizeName(sessionTarget);
            // Only a rename of the active chat makes the next unnamed /save
            // update that same file instead of creating a -2 copy.
            bool renamedActiveSession = false;

            bool showBanners = true;

            // Check if any command-line arguments were provided
            if (args.Length > 0)
            {
                // List to hold parts of the text prompt
                List<string> promptParts = new List<string>();
                // Flag to indicate if only output should be shown
                bool outputOnly = false;
                // String to store image
                string base64Image = null;
                string base64ImageMime = null;

                // Loop over each command-line argument
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];

                    if (arg == "--no-banners")
                    {
                        showBanners = false;
                        continue;
                    }

                    // "--session <name>" is consumed by the pre-scan above; skip its
                    // value here so it is not mistaken for part of the prompt. Only
                    // the recognized position (sessionIndex) is a flag; a "--session"
                    // that appears after prompt words is prompt content and falls
                    // through to promptParts below.
                    if (arg == "--session" && i == sessionIndex)
                    {
                        i++;
                        continue;
                    }

                    // Check for output-only flag
                    if (arg == "-o" || arg == "--output-only")
                    {
                        outputOnly = true;
                        continue;
                    }

                    if (arg == "--reasoning-effort")
                    {
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("Error: --reasoning-effort flag requires a value.");
                            return;
                        }

                        string effort = args[++i];
                        if (!IsValidReasoningEffort(effort))
                        {
                            Console.Error.WriteLine("Error: Invalid reasoning effort. Valid values: none, minimal, low, medium, high, xhigh.");
                            return;
                        }

                        client.ReasoningEffort = effort;
                        continue;
                    }

                    if (arg == "--approval")
                    {
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("Error: --approval flag requires a value.");
                            return;
                        }

                        string mode = ToolApproval.NormalizeMode(args[++i]);
                        if (mode == null)
                        {
                            Console.Error.WriteLine("Error: Invalid approval mode. Valid values: ask, auto, config, plan.");
                            return;
                        }

                        client.ApprovalMode = mode;
                        continue;
                    }

                    // Check for image flag
                    if (arg == "--image")
                    {
                        // Ensure there is a next argument for the image path
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("Error: --image flag requires a file path.");
                            return;
                        }

                        string imagePath = args[++i];

                        if (!TryEncodeImage(imagePath, out base64Image, out base64ImageMime))
                            return;
                        continue;
                    }

                    // If not a flag, treat argument as part of the text prompt
                    promptParts.Add(arg);
                }

                // Combine all prompt parts into a single string separated by spaces
                string textPrompt = string.Join(" ", promptParts.ToArray());
                // Keep the title restored from the session file: the prompt is a
                // message in that chat, not a new chat title.
                if (string.IsNullOrEmpty(sessionTitle))
                    sessionTitle = SessionStore.MakeTitle(textPrompt);

                bool runNonInteractive = promptParts.Count > 0 || base64Image != null || outputOnly;
                if (runNonInteractive)
                {
                    client.ProcessConversation(
                        conversation,
                        textPrompt,
                        base64Image,
                        base64ImageMime,
                        assistantName,
                        enabledTools,
                        toolsRequiringApproval,
                        outputOnly,
                        activeSessionName);

                    // A one-shot run targets a dedicated session only when asked to
                    // (the in-app scheduler passes "--session"). The default one-shot
                    // behavior (no "--session") is left untouched.
                    if (explicitSession && conversation != null && conversation.Count > 0)
                        SessionStore.SaveCapped(sessionsDir, sessionTarget, conversation,
                            sessionTitle, SessionStore.MaxLastSessionBytes, out _);
                    return;
                }
            }

            if (showBanners)
            {
                PrintCliInstructions();

                // Workspace notice: what got loaded (files + sizes) and which
                // folder holds the mutable state. Printed only when the feature
                // has something to say, so a stock installation stays quiet.
                // Suppressed by --no-banners, so the GUI pipe stays clean; the
                // GUI shows the same information on Options -> Workspace.
                if (Workspace.IsActive())
                {
                    foreach (string wsLine in Workspace.Describe().Replace("\r\n", "\n").Split('\n'))
                        ChatOutput.WriteLine("[Workspace] " + wsLine);
                }
            }

            // Tell the GUI which approval mode this process actually runs in.
            // The GUI button must show the real state: the CLI can be switched
            // from its own prompt as well, and the GUI is not the only writer.
            // Guarded like the other two publish sites, for consistency.
            if (StatusPipe != null)
                StatusPipe.PublishApprovalMode(client.ApprovalMode);

            // The restore notice is printed only when we actually enter interactive
            // mode: a headless one-shot (the in-app scheduler) returns before this
            // point, keeping its stdout clean for the Output snippet. It is
            // independent of --no-banners, which only suppresses the instructions
            // header above.
            if (restoredCount > 0)
                ChatOutput.WriteLine("\n-- restored " + sessionTarget + ": " + restoredCount + " messages --");

            while (true)
            {
                // Pad to exactly one blank line before the prompt, regardless of
                // how the previous turn's output ended.
                ChatOutput.StartBlock();
                ChatOutput.Write("You: ");
                if (StatusPipe != null)
                    StatusPipe.PublishReady();
                string userInput = ConsoleInput.Read();
                ChatOutput.EndInputLine();

                if (userInput == null)
                {
                    // No Enter was echoed; don't pad the re-prompt.
                    ChatOutput.MarkSeparated();
                    continue;
                }

                // A new turn starts fresh: clear any stop requested during the previous one.
                AbortSupport.Reset();

                userInput = userInput.Replace("<<NEWLINE>>", "\n");

                if (userInput == "/exit")
                    break;

                if (userInput == "/help")
                {
                    PrintCliInstructions();
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/clear")
                {
                    conversation.Clear();
                    sessionTitle = null;
                    // The cleared chat is no longer any saved session.
                    activeSessionName = null;
                    renamedActiveSession = false;
                    // Also wipe the auto-saved last session on disk, otherwise
                    // the next startup (or a restarted GUI CLI process) would
                    // restore the conversation the user just cleared.
                    SessionStore.Delete(sessionsDir, "lastsession");
                    client.PublishStatusTokens(client.GetBaseCharacterOverhead());
                    if (showBanners)
                    {
                        ChatOutput.WriteLine("Context cleared.\n");
                        PrintCliInstructions();
                    }
                    continue;
                }

                if (userInput == "/reload")
                {
                    Config.LoadConfig(Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "LLMSettings.ini"));
                    // The session folder is resolved once per process, so a workspace
                    // change made through Options only reaches the auto-saved mirror on
                    // a reload when it is recomputed here too.
                    sessionsDir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
                    Workspace.EnsureStateFoldersBestEffort();
                    registry.Clear();
                    registry.LoadToolsFromDirectory(toolsDir);
                    enabledTools = Config.GetConfigList("tools");
                    toolsRequiringApproval = Config.GetConfigList(
                        "toolsrequiringapproval", AppConstants.DefaultToolsRequiringApproval);
                    client.ApprovalMode = ToolApproval.NormalizeMode(Config.GetConfigValue("approvalmode"))
                        ?? AppConstants.DefaultApprovalMode;
                    // The mode can change with the file (the GUI writes it there),
                    // so the GUI is told what this process now runs in.
                    if (StatusPipe != null)
                        StatusPipe.PublishApprovalMode(client.ApprovalMode);
                    assistantName = Config.GetConfigValue("assistantname");
                    if (string.IsNullOrWhiteSpace(assistantName))
                        assistantName = AppConstants.DefaultAssistantName;
                    RagHost.OnConfigReloaded(Config);
                    client.RefreshBaseCharacterOverhead(enabledTools);
                    client.PublishStatusTokens(
                        LLMClient.GetConversationCharacterCount(conversation) + client.GetBaseCharacterOverhead());

                    if (showBanners)
                        ChatOutput.WriteLine("Config reloaded.\n");
                    else
                        ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/buildindex")
                {
                    RagHost.BuildIndex();
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/clearindex")
                {
                    RagHost.ClearIndex();
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/reasoning" || userInput.StartsWith("/reasoning "))
                {
                    string effort = userInput.Length > 11 ? userInput.Substring(11).Trim() : string.Empty;
                    if (string.IsNullOrEmpty(effort) || IsValidReasoningEffort(effort))
                        client.ReasoningEffort = string.IsNullOrEmpty(effort) ? null : effort;
                    else
                        Console.Error.WriteLine("Error: Invalid reasoning effort. Valid values: none, minimal, low, medium, high, xhigh.");

                    // Silent command (the GUI sends this programmatically): produce no
                    // stdout, and don't pad the re-prompt with a separator newline.
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/approval" || userInput.StartsWith("/approval "))
                {
                    string requestedMode = userInput.Length > 9 ? userInput.Substring(9).Trim() : string.Empty;
                    if (string.IsNullOrEmpty(requestedMode))
                    {
                        ChatOutput.WriteLine("Approval mode: " + client.ApprovalMode);
                    }
                    else
                    {
                        string mode = ToolApproval.NormalizeMode(requestedMode);
                        if (mode == null)
                            Console.Error.WriteLine("Error: Invalid approval mode. Valid values: ask, auto, config, plan.");
                        else
                            ApplyApprovalMode(client, mode, enabledTools, conversation);
                    }

                    ChatOutput.MarkSeparated();
                    continue;
                }

                // Plan mode is the /approval plan state under a short name, because
                // typing "/plan on" is what you reach for. /plan with no argument
                // reports the state; /plan off lands on ask (same as the GUI button).
                if (userInput == "/plan" || userInput.StartsWith("/plan "))
                {
                    string requested = userInput.Length > 5 ? userInput.Substring(5).Trim() : string.Empty;
                    if (string.IsNullOrEmpty(requested))
                    {
                        ChatOutput.WriteLine(ToolApproval.IsPlanMode(client.ApprovalMode)
                            ? "Plan mode: on (read-only, plan goes to " + PlanMode.PlanFileName + ")"
                            : "Plan mode: off (approval mode is " + client.ApprovalMode + ")");
                    }
                    else if (string.Equals(requested, "on", StringComparison.OrdinalIgnoreCase))
                    {
                        ApplyApprovalMode(client, PlanMode.ModePlan, enabledTools, conversation);
                    }
                    else if (string.Equals(requested, "off", StringComparison.OrdinalIgnoreCase))
                    {
                        // Same landing state as the GUI button cycle, which goes
                        // plan -> ask. ask is the most conservative approval mode,
                        // so leaving plan never silently loosens anything.
                        ApplyApprovalMode(client, ToolApproval.ModeAsk, enabledTools, conversation);
                    }
                    else
                    {
                        Console.Error.WriteLine("Error: Invalid plan argument. Valid values: on, off.");
                    }

                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/compact")
                {
                    int removed = LLMClient.MicroCompact(conversation, 2);
                    if (removed > 0)
                        ChatOutput.WriteLine("Compaction: removed " + removed + " old tool messages.");
                    else
                        ChatOutput.WriteLine("Compaction: nothing to remove.");
                    client.PublishStatusTokens(
                        LLMClient.GetConversationCharacterCount(conversation) + client.GetBaseCharacterOverhead());
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/compactfull")
                {
                    client.PerformFullCompaction(conversation);
                    client.PublishStatusTokens(
                        LLMClient.GetConversationCharacterCount(conversation) + client.GetBaseCharacterOverhead());
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/save" || userInput.StartsWith("/save "))
                {
                    string name = userInput.Length > 6 ? userInput.Substring(6).Trim() : string.Empty;
                    name = SessionStore.SanitizeName(name);
                    bool autoName = string.IsNullOrEmpty(name) || name == "session";
                    if (autoName)
                    {
                        string titled = SessionStore.SanitizeName(sessionTitle ?? string.Empty);
                        name = string.IsNullOrEmpty(titled) || titled == "session"
                            ? "session_" + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                            : titled;
                    }
                    if (autoName && !string.IsNullOrEmpty(sessionTitle))
                    {
                        // Two chats can open with the same line: never overwrite
                        // an earlier save, give the newer one a numeric suffix.
                        // The active chat's own file is the one being updated.
                        string baseName = name;
                        int suffix = 2;
                        while (File.Exists(Path.Combine(sessionsDir, name + ".json"))
                            && !(renamedActiveSession && string.Equals(
                                name, activeSessionName, StringComparison.OrdinalIgnoreCase)))
                            name = baseName + "-" + suffix++;
                    }

                    string fullPath;
                    if (SessionStore.Save(sessionsDir, name, conversation, sessionTitle, out fullPath))
                    {
                        activeSessionName = name;
                        renamedActiveSession = false;
                        ChatOutput.WriteLine("Session saved: " + name);
                    }
                    else
                        ChatOutput.WriteLine("Error: could not save session '" + name + "'.");
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/load" || userInput.StartsWith("/load "))
                {
                    string keyword = userInput.Length > 6 ? userInput.Substring(6).Trim() : string.Empty;
                    string sessionName = ResolveSessionName(sessionsDir, keyword);
                    if (sessionName == null)
                    {
                        ChatOutput.WriteLine("Error: session not found" + (keyword.Length > 0 ? " for '" + keyword + "'." : "."));
                        ChatOutput.MarkSeparated();
                        continue;
                    }

                    List<LLMClient.ChatMessage> loaded;
                    string loadedTitle;
                    if (!SessionStore.Load(sessionsDir, sessionName, out loaded, out loadedTitle))
                    {
                        ChatOutput.WriteLine("Error: could not read session '" + sessionName + "'.");
                        ChatOutput.MarkSeparated();
                        continue;
                    }

                    conversation.Clear();
                    conversation.AddRange(loaded);
                    sessionTitle = loadedTitle;
                    activeSessionName = sessionName;
                    renamedActiveSession = false;
                    ChatOutput.WriteLine("Session loaded: " + sessionName + " (" + loaded.Count + " messages).");
                    client.PublishStatusTokens(
                        LLMClient.GetConversationCharacterCount(conversation) + client.GetBaseCharacterOverhead());
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/sessions")
                {
                    PrintSessionList(sessionsDir);
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/delete" || userInput.StartsWith("/delete "))
                {
                    string name = userInput.Length > 8 ? userInput.Substring(8).Trim() : string.Empty;
                    if (name.Length == 0)
                    {
                        ChatOutput.WriteLine("Usage: /delete name");
                        ChatOutput.MarkSeparated();
                        continue;
                    }
                    if (SessionStore.Delete(sessionsDir, name))
                    {
                        if (string.Equals(activeSessionName, SessionStore.SanitizeName(name),
                            StringComparison.OrdinalIgnoreCase))
                            activeSessionName = null;
                        ChatOutput.WriteLine("Session deleted: " + SessionStore.SanitizeName(name));
                    }
                    else
                        ChatOutput.WriteLine("Error: no session named '" + SessionStore.SanitizeName(name) + "'.");
                    ChatOutput.MarkSeparated();
                    continue;
                }

                if (userInput == "/rename" || userInput.StartsWith("/rename "))
                {
                    string rest = userInput.Length > 8 ? userInput.Substring(8).Trim() : string.Empty;
                    // Session names may contain spaces, so prefer the longest
                    // existing name as the old one: "/rename my chat new name"
                    // renames "my chat" to "new name".
                    string oldName = null;
                    string newName = null;
                    List<SessionStore.SessionInfo> renameCandidates = SessionStore.List(sessionsDir);
                    renameCandidates.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));
                    foreach (SessionStore.SessionInfo candidate in renameCandidates)
                    {
                        if (rest.StartsWith(candidate.Name + " ", StringComparison.OrdinalIgnoreCase))
                        {
                            oldName = candidate.Name;
                            newName = rest.Substring(candidate.Name.Length + 1).Trim();
                            break;
                        }
                    }
                    if (oldName == null)
                    {
                        int space = rest.IndexOf(' ');
                        if (space > 0)
                        {
                            oldName = rest.Substring(0, space).Trim();
                            newName = rest.Substring(space + 1).Trim();
                        }
                    }
                    if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName))
                    {
                        ChatOutput.WriteLine("Usage: /rename old-name new-name");
                        ChatOutput.MarkSeparated();
                        continue;
                    }
                    string error = SessionStore.Rename(sessionsDir, oldName, newName);
                    if (error == null)
                    {
                        string sanitizedNew = SessionStore.SanitizeName(newName);
                        string sanitizedOld = SessionStore.SanitizeName(oldName);
                        bool renamedActive = string.Equals(
                            activeSessionName, sanitizedOld, StringComparison.OrdinalIgnoreCase);
                        // The mirror follows sessionTarget even after /load or
                        // /clear, so retarget it whenever it pointed at this file.
                        if (explicitSession && string.Equals(
                            SessionStore.SanitizeName(sessionTarget), sanitizedOld,
                            StringComparison.OrdinalIgnoreCase))
                            sessionTarget = sanitizedNew;
                        if (renamedActive)
                        {
                            // The next /save writes sessionTitle back into the
                            // file: keep it in step with the renamed active chat.
                            activeSessionName = sanitizedNew;
                            sessionTitle = sanitizedNew;
                            renamedActiveSession = true;
                        }
                        ChatOutput.WriteLine("Session renamed: " + sanitizedNew);
                    }
                    else
                        ChatOutput.WriteLine("Error: rename failed: " + error);
                    ChatOutput.MarkSeparated();
                    continue;
                }

                string textPrompt = null;
                string imageBase64 = null;
                string imageBase64Mime = null;

                string imagePath;
                if (TryParseImageCommand(userInput, out imagePath, out textPrompt))
                {
                    if (!TryEncodeImage(imagePath, out imageBase64, out imageBase64Mime))
                        continue;
                }
                else if (userInput.StartsWith("/"))
                {
                    // A leading "/" that no handler above consumed: show the
                    // help instead of silently sending the text to the model.
                    ChatOutput.WriteLine(
                        "Unknown command \"" + userInput.Split(' ')[0]
                        + "\". /help shows the command list.");
                    ChatOutput.MarkSeparated();
                    continue;
                }
                else
                {
                    // Regular text message
                    textPrompt = userInput;
                }

                if (string.IsNullOrEmpty(sessionTitle) && !string.IsNullOrEmpty(textPrompt))
                    sessionTitle = SessionStore.MakeTitle(textPrompt);

                client.ProcessConversation(conversation,
                                textPrompt,
                                imageBase64,
                                imageBase64Mime,
                                assistantName,
                                enabledTools,
                                toolsRequiringApproval,
                                false,
                                activeSessionName);

                // Keep the last session always available: after every completed turn
                // the current conversation is mirrored into a reserved "lastsession"
                // file so closing the app / starting a new chat never loses it.
                // The mirror is size-capped (oldest messages dropped first) so the
                // file cannot grow without bound in long chats.
                // Mirror to the named session when one was requested (so interactive
                // turns land where the conversation was restored from); otherwise
                // keep the default "lastsession" mirror.
                if (conversation != null && conversation.Count > 0)
                    SessionStore.SaveCapped(sessionsDir,
                        explicitSession ? sessionTarget : "lastsession", conversation,
                        sessionTitle, SessionStore.MaxLastSessionBytes, out _);
            }
        }
    }
}
