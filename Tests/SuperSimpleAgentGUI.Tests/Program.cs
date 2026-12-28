using SuperSimpleAgentGUI;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace SuperSimpleAgentGUI.Tests
{
    internal static class Program
    {
        static int Main(string[] args)
        {
            return SuiteMain.Run("SuperSimpleAgentGUI", args, Run);
        }

      // The reply keeps streaming for several seconds after the marker, so the
      // check has a real window in which the text must already be on screen. A
      // flush that only happened at the end of the turn would miss it.
      const string SlowPrefix = "progressive-render-check-part-one-";
      const string SlowSuffix =
          "-part-two-continues-streaming-for-a-while-so-the-marker-must-appear-early-" +
          "not-at-the-end-third-section-of-the-same-reply-keeps-coming-and-coming-" +
          "and-still-coming-so-the-turn-is-unambiguously-still-running-when-the-" +
          "marker-is-found-on-screen-fourth-and-final-section-of-the-long-reply.";

      static void Run()
      {
            TestRunner.Run("SettingsIniWriter.escape", () =>
            {
                string escaped = SettingsIniWriter.EscapePromptForStorage("a\\b\nc\td");
                TestAssert.Contains(escaped, "\\\\", "backslash");
                TestAssert.Contains(escaped, "\\n", "newline");
                TestAssert.Contains(escaped, "\\t", "tab");
            });

            TestRunner.Run("SettingsIniWriter.write_roundtrip", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-ini"))
                {
                    string path = ws.Combine("LLMSettings.ini");
                    SettingsIniWriter.WriteInitialConfig(
                        path, "key", "http://127.0.0.1:9", "test-model", "Hello", 4096);
                    TestAssert.True(File.Exists(path), "exists");
                    string text = File.ReadAllText(path);
                    TestAssert.Contains(text, "llmserver=http://127.0.0.1:9", "server");
                    TestAssert.Contains(text, "model=test-model", "model");
                    TestAssert.Contains(text, "toolsrequiringapproval=run_shell_command,download_file,run_python_script", "default approval tools");
                    TestAssert.Contains(text, "showjevconfidence=1", "jev confidence display default");
                    TestAssert.Contains(text, "jevscreenask=1", "jev screen-switch ask default");
                    TestAssert.Contains(text, "jevscreenconfig=1", "jev screen-switch config default");
                    TestAssert.Contains(text, "jevscreenauto=1", "jev screen-switch auto default");
                    TestAssert.Contains(text, "jevretrylimit=3", "jev auto retry budget default");
                    TestAssert.Contains(text, "approvalmode=config", "approval mode default");
                    TestAssert.Contains(text, "apikey=dpapi:", "api key encrypted on disk");
                    TestAssert.True(!text.Contains("apikey=key"), "api key not in plaintext");
                    TestAssert.Equal("key", new ConfigHandler(path).GetConfigValue("apikey"), "api key decrypts on read");
                }
            });

            TestRunner.Run("SettingsIniWriter.chatpath_roundtrip", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-ini-chatpath"))
                {
                    string path = ws.Combine("LLMSettings.ini");
                    // A fresh install must leave the key present but empty: the CLI then
                    // detects the path from llmserver. Dropping the line entirely would
                    // lose the user's setting the next time Options rewrites the file.
                    SettingsIniWriter.WriteInitialConfig(
                        path, "key", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "Hello", 4096);
                    string text = File.ReadAllText(path);
                    TestAssert.Contains(text, "chatpath=\r\n", "chatpath written empty on a fresh install");
                    TestAssert.Equal("", new ConfigHandler(path).GetConfigValue("chatpath"), "reads back empty");

                    // The Options save path carries an explicit value through unchanged.
                    List<string> lines = SettingsIniWriter.GetSystemSettings(
                        "key", "https://open.bigmodel.cn/api/paas/v4", " /chat/completions ",
                        "glm-4-flash", "Hello", 4096);
                    string chatLine = null;
                    foreach (string line in lines)
                        if (line.StartsWith("chatpath=", StringComparison.Ordinal))
                            chatLine = line;
                    TestAssert.Equal("chatpath=/chat/completions", chatLine, "explicit chatpath trimmed and kept");
                }
            });

            TestRunner.Run("SettingsIniWriter.approval_mode_roundtrip", () =>
            {
                // The Options save rewrites the whole file, so the approval mode
                // must be carried over: dropping it reset the mode the user had
                // picked with the GUI button, because the CLI reads the key back
                // on every /reload.
                List<string> lines = SettingsIniWriter.GetSystemSettings(
                    "key", "https://open.bigmodel.cn/api/paas/v4", "",
                    "glm-4-flash", "Hello", 4096, approvalMode: "auto");
                string modeLine = null;
                foreach (string line in lines)
                    if (line.StartsWith("approvalmode=", StringComparison.Ordinal))
                        modeLine = line;
                TestAssert.Equal("approvalmode=auto", modeLine, "the mode is carried over");

                // A fresh install starts in the default mode, stated in the file.
                using (TempWorkspace ws = new TempWorkspace("gui-ini-approval"))
                {
                    string path = ws.Combine("LLMSettings.ini");
                    SettingsIniWriter.WriteInitialConfig(
                        path, "key", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "Hello", 4096);
                    TestAssert.Equal("config", new ConfigHandler(path).GetConfigValue("approvalmode"),
                        "a fresh install starts in config mode");
                }
            });

            TestRunner.Run("SettingsIniWriter.repetition_guard_off_on_a_fresh_install", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-ini-guard"))
                {
                    // A new install must not have the guard running: whether a model
                    // loops is a property of the model, and the user is the one who
                    // decides. The key is written explicitly so the value is visible
                    // and editable instead of appearing only when something goes wrong.
                    string path = ws.Combine("LLMSettings.ini");
                    SettingsIniWriter.WriteInitialConfig(
                        path, "key", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash", "Hello", 4096);

                    string text = File.ReadAllText(path);
                    TestAssert.Contains(text, "repetitionguard=0\r\n", "written, off");
                    TestAssert.Equal("0", new ConfigHandler(path).GetConfigValue("repetitionguard"), "reads back off");
                }
            });

            TestRunner.Run("readme_documents_every_ini_key", () =>
            {
                // Nothing in the build compares the README to the keys the app
                // actually writes, so a key can ship undocumented and nothing
                // notices - which is how chatpath, the two timeouts and the
                // presets all went missing. The key list is taken from a real
                // config rather than a hand-kept one, so the test cannot drift
                // along with the code.
                using (TempWorkspace ws = new TempWorkspace("gui-readme"))
                {
                    string path = ws.Combine("LLMSettings.ini");
                    SettingsIniWriter.WriteInitialConfig(
                        path, "key", "https://example.invalid/api/v1", "a-model", "Hello", 4096);

                    string readme = ReadRepoFile("README.md");
                    List<string> missing = new List<string>();
                    foreach (string line in File.ReadAllLines(path))
                    {
                        int eq = line.IndexOf('=');
                        if (eq <= 0)
                        {
                            continue;
                        }

                        string key = line.Substring(0, eq).Trim();
                        if (key.Length == 0 || key.StartsWith("[", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        // Dynamic keys carry a per-tool suffix and are documented
                        // by pattern, so match on the part before the dot.
                        int dot = key.IndexOf('.');
                        if (dot > 0)
                        {
                            key = key.Substring(0, dot);
                        }

                        if (readme.IndexOf("`" + key + "`", StringComparison.Ordinal) < 0)
                        {
                            missing.Add(key);
                        }
                    }

                    TestAssert.Equal(0, missing.Count,
                        missing.Count == 0
                            ? "every written key is in the README Configuration list"
                            : "undocumented INI keys: " + string.Join(", ", missing.ToArray()));
                }
            });

            TestRunner.Run("PresetStore.roundtrip", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-preset"))
                {
                    string path = ws.Combine(PresetStore.FileName);
                    var first = new LlmPreset
                    {
                        Name = "GLM-4.7-Flash - bigmodel",
                        ServerUrl = "https://open.bigmodel.cn/api/paas/v4",
                        ApiKey = "glm-key",
                        ChatPath = string.Empty,
                        Model = "glm-4.7-flash",
                        ContextWindowSize = 131072,
                    };
                    var second = new LlmPreset
                    {
                        Name = "Local ollama",
                        ServerUrl = "http://127.0.0.1:11434",
                        Model = "qwen2.5:14b",
                        EmbeddingsEndpoint = "https://api.openai.com/v1",
                        EmbeddingsApiKey = "emb-key",
                        EmbeddingsModel = "text-embedding-3-small",
                    };

                    PresetStore.Save(path, new List<LlmPreset> { first, second });
                    List<LlmPreset> loaded = PresetStore.Load(path);

                    TestAssert.Equal(2, loaded.Count, "both presets read back");
                    TestAssert.Equal("GLM-4.7-Flash - bigmodel", loaded[0].Name, "file order preserved");
                    TestAssert.Equal("https://open.bigmodel.cn/api/paas/v4", loaded[0].ServerUrl, "server url");
                    TestAssert.Equal("glm-key", loaded[0].ApiKey, "api key round-trips through DPAPI");
                    TestAssert.Equal("glm-4.7-flash", loaded[0].Model, "model");
                    TestAssert.Equal(131072, loaded[0].ContextWindowSize, "context window");
                    // An empty chatpath means "detect from llmserver" and must stay empty:
                    // baking the resolved path in would freeze today's detection rule.
                    TestAssert.Equal("", loaded[0].ChatPath, "empty chatpath stays empty");

                    TestAssert.Equal("Local ollama", loaded[1].Name, "second preset name");
                    // No api key on this one, which is legitimate for a local server.
                    TestAssert.Equal("", loaded[1].ApiKey, "absent api key stays empty");
                    // 0 keeps the CLI sizing its budget from real usage instead of a
                    // percentage of a window.
                    TestAssert.Equal(0, loaded[1].ContextWindowSize, "unset context window stays 0");
                    TestAssert.Equal("https://api.openai.com/v1", loaded[1].EmbeddingsEndpoint, "embeddings endpoint");
                    TestAssert.Equal("emb-key", loaded[1].EmbeddingsApiKey, "embeddings key");
                    TestAssert.Equal("text-embedding-3-small", loaded[1].EmbeddingsModel, "embeddings model");
                }
            });

            TestRunner.Run("PresetStore.secrets_are_encrypted", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-preset-secret"))
                {
                    string path = ws.Combine(PresetStore.FileName);
                    PresetStore.Save(path, new List<LlmPreset>
                    {
                        new LlmPreset { Name = "p", ApiKey = "sk-live-PLAINTEXT-abc123", EmbeddingsApiKey = "sk-emb-PLAINTEXT-def456" },
                    });

                    string text = File.ReadAllText(path);
                    TestAssert.True(!text.Contains("sk-live-PLAINTEXT-abc123"), "api key is not on disk in the clear");
                    TestAssert.True(!text.Contains("sk-emb-PLAINTEXT-def456"), "embeddings key is not on disk in the clear");
                    TestAssert.Contains(text, "apikey=" + SecretProtector.Prefix, "api key stored with the dpapi prefix");
                    TestAssert.Contains(text, "embeddingsapikey=" + SecretProtector.Prefix, "embeddings key stored with the dpapi prefix");

                    LlmPreset loaded = PresetStore.Load(path)[0];
                    TestAssert.Equal("sk-live-PLAINTEXT-abc123", loaded.ApiKey, "still decrypts for the app");
                    TestAssert.Equal("sk-emb-PLAINTEXT-def456", loaded.EmbeddingsApiKey, "embeddings key still decrypts");
                }
            });

            TestRunner.Run("PresetStore.value_with_equals_survives", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-preset-equals"))
                {
                    string path = ws.Combine(PresetStore.FileName);
                    // Both an INI value and a query string can contain '='; the parser
                    // must split on the first one only.
                    PresetStore.Save(path, new List<LlmPreset>
                    {
                        new LlmPreset
                        {
                            Name = "p",
                            ServerUrl = "https://host/v1?a=b&c=d",
                            Model = "m=1",
                            ApiKey = "key=with=equals",
                        },
                    });

                    LlmPreset loaded = PresetStore.Load(path)[0];
                    TestAssert.Equal("https://host/v1?a=b&c=d", loaded.ServerUrl, "url with query string survives");
                    TestAssert.Equal("m=1", loaded.Model, "model with '=' survives");
                    TestAssert.Equal("key=with=equals", loaded.ApiKey, "key with '=' survives");
                }
            });

            TestRunner.Run("PresetStore.upsert_and_delete", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-preset-upsert"))
                {
                    string path = ws.Combine(PresetStore.FileName);
                    var presets = new List<LlmPreset>
                    {
                        new LlmPreset { Name = "a", Model = "first" },
                        new LlmPreset { Name = "b", Model = "second" },
                    };
                    PresetStore.Save(path, presets);

                    // Re-saving the same name overwrites in place instead of duplicating.
                    // Located by name, because the list is re-read and holds new instances.
                    List<LlmPreset> current = PresetStore.Load(path);
                    int index = current.FindIndex(p => string.Equals(p.Name, "a", StringComparison.OrdinalIgnoreCase));
                    TestAssert.Equal(0, index, "FindIndex locates the preset by name");

                    LlmPreset updated = current[index];
                    updated.Model = "updated";
                    current[index] = updated;
                    PresetStore.Save(path, current);

                    List<LlmPreset> afterUpdate = PresetStore.Load(path);
                    TestAssert.Equal(2, afterUpdate.Count, "overwrite did not add a third section");
                    TestAssert.Equal("updated", afterUpdate[0].Model, "same-name preset was overwritten");
                    TestAssert.Equal("second", afterUpdate[1].Model, "the other preset is untouched");

                    TestAssert.True(PresetStore.Delete(path, "a"), "delete reports success");
                    TestAssert.Equal(1, PresetStore.Load(path).Count, "one preset left");
                    TestAssert.Equal("b", PresetStore.Load(path)[0].Name, "the right one is left");
                    TestAssert.Equal("second", PresetStore.Load(path)[0].Model, "with its fields intact");
                    TestAssert.True(!PresetStore.Delete(path, "a"), "deleting a missing preset reports failure");
                    TestAssert.True(PresetStore.Load(path).FindIndex(p => string.Equals(p.Name, "a", StringComparison.OrdinalIgnoreCase)) < 0, "FindIndex reports a missing preset as -1");
                }
            });

            TestRunner.Run("PresetStore.skips_unusable_section", () =>
            {
                using (TempWorkspace ws = new TempWorkspace("gui-preset-badname"))
                {
                    string path = ws.Combine(PresetStore.FileName);
                    // A name becomes a section header, so brackets cannot be part of it.
                    // A hand-edited file must not throw on the next read either.
                    File.WriteAllLines(path, new List<string>
                    {
                        "[good]",
                        "model=m1",
                        "[bad]name]",
                        "model=m2",
                    });

                    List<LlmPreset> loaded = PresetStore.Load(path);
                    TestAssert.Equal(1, loaded.Count, "only the usable section is read");
                    TestAssert.Equal("good", loaded[0].Name, "usable section kept");
                    // Still m1, so the unreadable section's model=m2 did not bleed into it.
                    TestAssert.Equal("m1", loaded[0].Model, "unread section does not leak keys into it");

                    PresetStore.Save(path, new List<LlmPreset> { new LlmPreset { Name = "also bad]name", Model = "m3" } });
                    TestAssert.Equal(0, PresetStore.Load(path).Count, "an unusable name is not written back");
                }
            });

            TestRunner.Run("ToolApproval.parse", () =>
            {
                string msg = ToolApproval.FormatApprovalMessage("shell", "echo hi");
                string tool, arguments;
                TestAssert.True(ToolApproval.TryParseApprovalPrompt(
                    msg + ToolApproval.ApprovalPrompt, out tool, out arguments), "parse");
                TestAssert.Equal("shell", tool, "tool");
                TestAssert.Contains(arguments, "echo hi", "args");

                string withConfidence = ToolApproval.FormatApprovalMessage(
                    "shell", "echo hi", "0.30") + ToolApproval.ApprovalPrompt;
                string confidence;
                TestAssert.True(ToolApproval.TryParseApprovalPrompt(
                    withConfidence, out tool, out arguments, out confidence), "parse with confidence");
                TestAssert.Equal("0.30", confidence, "confidence carried to the GUI dialog");
                TestAssert.Contains(arguments, "echo hi", "args after confidence line");
            });

            TestRunner.Run("ColorHelper.palettes_cover_configured_colors", () =>
            {
                var expected = new HashSet<string>(StringComparer.Ordinal);
                foreach (var config in ColorHelper.ColorConfigs.Values)
                    expected.Add(config.ResourceKey);

                TestAssert.Equal(14, expected.Count, "configured brush resources");
                TestAssert.Equal(ColorHelper.ColorConfigs.Count, expected.Count, "no two settings share a resource");

                foreach (var palette in ColorHelper.ThemePalettes)
                {
                    foreach (string key in expected)
                        TestAssert.True(palette.Value.ContainsKey(key),
                            palette.Key + " defines " + key);
                    TestAssert.Equal(expected.Count, palette.Value.Count,
                        palette.Key + " has no extra/duplicate entries");
                }

                foreach (string theme in ColorHelper.ThemeOrder)
                    TestAssert.Equal(ColorHelper.ColorConfigs.Count,
                        ColorHelper.GetThemedResourceKeys(theme).Count,
                        theme + " themes every configured color");
            });

            TestRunner.Run("ColorHelper.button_border_is_a_configured_color", () =>
            {
                // Regression: ButtonBorderBrush was in every palette but had no
                // ColorConfig, so ApplyTheme never painted it.
                var config = ColorHelper.GetConfig("ButtonBorderBrush");
                TestAssert.True(config != null, "ButtonBorderBrush has a config");
                TestAssert.Equal("buttonbordercolor", config.Key, "config key");
                TestAssert.Equal("Button Border", config.DisplayName, "dialog label");

                foreach (var palette in ColorHelper.ThemePalettes)
                    TestAssert.True(palette.Value.ContainsKey("ButtonBorderBrush"),
                        palette.Key + " border color is applied");
            });

            TestRunner.Run("ColorHelper.theme_order_matches_palettes", () =>
            {
                foreach (string theme in ColorHelper.ThemeOrder)
                {
                    if (theme != ColorHelper.ThemeSystem)
                        TestAssert.True(ColorHelper.ThemePalettes.ContainsKey(theme),
                            theme + " has a palette");
                }
                TestAssert.Equal(ColorHelper.ThemeOrder.Length,
                    ColorHelper.ThemePalettes.Count + 1,
                    "order covers every palette plus system");
            });

            TestRunner.Run("ColorHelper.custom_color_overrides_theme", () =>
            {
                var custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                custom["chattextcolor"] = "#FFFF00FF";

                TestAssert.Equal("#FFFF00FF",
                    HexColor(ColorHelper.ResolveColor("ChatTextColorBrush", ColorHelper.ThemeDark, custom)),
                    "custom color wins over the palette");

                var cleared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                cleared["chattextcolor"] = "   ";
                TestAssert.Equal(
                    HexColor(ColorHelper.ThemePalettes[ColorHelper.ThemeDark]["ChatTextColorBrush"]),
                    HexColor(ColorHelper.ResolveColor("ChatTextColorBrush", ColorHelper.ThemeDark, cleared)),
                    "blank value falls back to the palette");

                TestAssert.Equal(
                    HexColor(ColorHelper.GetConfig("ChatTextColorBrush").DefaultSystemColor),
                    HexColor(ColorHelper.ResolveColor("ChatTextColorBrush", ColorHelper.ThemeSystem,
                        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))),
                    "system theme uses system colors");
            });

            TestRunner.Run("ColorHelper.solarized_controls_differ_from_chat_background", () =>
            {
                // Regression: buttons and the user bubble were the same color as
                // the chat background, so they were invisible.
                var palette = ColorHelper.ThemePalettes[ColorHelper.ThemeSolarizedDark];
                foreach (string key in new[]
                    { "ButtonBackgroundBrush", "UserBubbleBackgroundBrush", "CodeBlockBackgroundColorBrush" })
                {
                    TestAssert.True(palette[key] != palette["ChatBackgroundColorBrush"],
                        key + " differs from the chat background");
                }
            });

            TestRunner.Run("ColorHelper.every_theme_is_visible_against_system", () =>
            {
                // Regression: a theme that resolves to the system colors looks
                // like "nothing happened" when the user picks it.
                var noCustom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                foreach (string theme in ColorHelper.ThemeOrder)
                {
                    if (theme == ColorHelper.ThemeSystem)
                        continue;

                    foreach (string key in new[] { "WindowBackgroundColorBrush", "ChatTextColorBrush" })
                    {
                        var themed = ColorHelper.ResolveColor(key, theme, noCustom);
                        var system = ColorHelper.ResolveColor(key, ColorHelper.ThemeSystem, noCustom);
                        TestAssert.True(themed != system,
                            theme + " changes " + key + " (both were " + themed + ")");
                    }
                }
            });

            TestRunner.Run("ColorHelper.theme_is_read_from_colors_ini", () =>
            {
                // Regression: theme=claudecode in colors.ini must survive parsing.
                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                settings["theme"] = "claudecode";
                TestAssert.Equal("claudecode", ColorHelper.GetThemeName(settings), "theme from ini");

                var file = Path.Combine(Path.GetTempPath(), "colors-" + Guid.NewGuid().ToString("N") + ".ini");
                File.WriteAllText(file, "theme=claudecode\r\n");
                try
                {
                    TestAssert.Equal("claudecode", ColorHelper.GetTheme(file), "theme from file on disk");
                    TestAssert.Equal("claudecode",
                        ColorHelper.GetThemeName(IniFileHandler.LoadIni(file)), "theme via ini loader");
                }
                finally
                {
                    File.Delete(file);
                }
            });

            TestRunner.Run("theme_xp_roundtrip", () =>
            {
                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                settings["theme"] = "xp";
                TestAssert.Equal("xp", ColorHelper.GetThemeName(settings), "xp theme from ini");
                TestAssert.Equal("Windows XP", ColorHelper.GetThemeDisplayName("xp"),
                    "xp theme display name");
                TestAssert.True(!ColorHelper.IsDarkTheme("xp"), "xp is a light-family theme");
                TestAssert.True(ColorHelper.GetPalette("xp") != null, "xp palette exists");

                var file = Path.Combine(Path.GetTempPath(),
                    "colors-xp-" + Guid.NewGuid().ToString("N") + ".ini");
                File.WriteAllText(file, "theme=xp\r\n");
                try
                {
                    TestAssert.Equal("xp", ColorHelper.GetTheme(file), "xp theme from file on disk");
                    TestAssert.Equal("xp", ColorHelper.GetThemeName(IniFileHandler.LoadIni(file)),
                        "xp theme via ini loader");
                }
                finally
                {
                    File.Delete(file);
                }
            });


            TestRunner.Run("ModelsClient.list_models", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                {
                    IList<string> models = ModelsClient.ListModels(server.BaseUrl, "test-key");
                    TestAssert.True(models.Count >= 1, "count");
                    TestAssert.Equal("test-model", models[0], "id");
                }
            });

            TestRunner.Run("ModelsClient.empty_url", () =>
            {
                bool threw = false;
                try { ModelsClient.ListModels("", ""); }
                catch (Exception) { threw = true; }
                TestAssert.True(threw, "should throw");
            });

            TestRunner.Run("gui.stop_button_interrupts", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    // Long slow reply: a natural completion (~15s) cannot beat the stop.
                    server.FixedReply = new string('z', 3000);
                    server.StreamDelayMs = 300;
                    server.StreamChunkChars = 60;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        Process cli = null;
                        Stopwatch ready = Stopwatch.StartNew();
                        while (ready.ElapsedMilliseconds < 15000 && cli == null)
                        {
                            cli = gui.FindCliProcess();
                            if (cli == null)
                                Thread.Sleep(100);
                        }
                        TestAssert.True(cli != null, "CLI process started");

                        gui.StartTurn("please stream", 10000);

                        // Wait out the double-click guard before clicking Stop.
                        Thread.Sleep(800);
                        TestAssert.Equal("Stop", gui.SendButtonName(),
                            "button shows Stop while generating; transcript tail: " + Tail(gui.GetAllText()));
                        gui.ClickSend();

                        gui.WaitUntilIdle(20000);
                        TestAssert.Equal("Send", gui.SendButtonName(), "button back to Send after stop");
                        TestAssert.True(gui.FindCliProcess() != null, "CLI still running after stop");
                    }
                }
            });

            TestRunner.Run("gui.approval_dialog_shows_call", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    server.ToolCallRoundsRemaining = 1;
                    server.ToolCallName = "run_shell_command";
                    server.ToolCallArguments = "{\"command\":\"echo approval-probe\"}";
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    PackageShellToolsForApproval(ws);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.StartTurn("run the approval probe", 30000);

                        TestAssert.True(
                            GuiDriver.FindWindowByTitle("Tool Call", 10000) != null,
                            "tool call dialog opened");
                        List<string> names = gui.ElementNamesInWindow("Tool Call", 10000);
                        TestAssert.True(names.Exists(delegate(string name)
                            {
                                return name.IndexOf("run_shell_command", StringComparison.Ordinal) >= 0;
                            }), "tool name visible in the dialog");
                        TestAssert.True(names.Exists(delegate(string name)
                            {
                                return name.IndexOf("approval-probe", StringComparison.Ordinal) >= 0;
                            }), "full arguments visible in the dialog");

                        gui.ClickButtonInWindow("Tool Call", "approvalYesButton", 10000);
                        gui.WaitUntilIdle(30000);
                    }
                }
            });

            TestRunner.Run("gui.approval_dialog_no_denies", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    server.ToolCallRoundsRemaining = 1;
                    server.ToolCallName = "run_shell_command";
                    server.ToolCallArguments = "{\"command\":\"echo should-not-run\"}";
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    PackageShellToolsForApproval(ws);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.StartTurn("run the denied probe", 30000);
                        gui.ClickButtonInWindow("Tool Call", "approvalNoButton", 10000);
                        gui.WaitUntilIdle(30000);

                        TestAssert.Contains(gui.GetAllText(), "cancelled by the user",
                            "the denied tool was not executed");
                        TestAssert.True(
                            GuiDriver.FindWindowByTitle("Tool Call", 2000) == null,
                            "dialog closed after the answer");
                    }
                }
            });

            TestRunner.Run("gui.approval_dialog_confidence_shown", () =>
            {
                using (FakeJevServer jev = new FakeJevServer())
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    server.ToolCallRoundsRemaining = 1;
                    server.ToolCallName = "run_shell_command";
                    server.ToolCallArguments = "{\"command\":\"echo confidence-probe\"}";
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    PackageShellToolsForApproval(ws);
                    // The System One gate is called through curl.exe, not HttpWebRequest.
                    string curl = Path.GetFullPath(Path.Combine(
                        AppDomain.CurrentDomain.BaseDirectory, "..", "..", "deps", "curl.exe"));
                    TestAssert.True(File.Exists(curl), "bundled curl.exe for the gate: " + curl);
                    File.Copy(curl, Path.Combine(ws.Path, "curl.exe"), true);
                    File.AppendAllText(Path.Combine(ws.Path, "LLMSettings.ini"),
                        "\r\n[System]\r\njevbaseurl=" + jev.BaseUrl + "\r\n"
                        + "jevmodel=test-model\r\nshowjevconfidence=1\r\n");

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.StartTurn("run the confidence probe", 30000);
                        TestAssert.True(
                            GuiDriver.FindWindowByTitle("Tool Call", 10000) != null,
                            "tool call dialog opened");
                        List<string> names = gui.ElementNamesInWindow("Tool Call", 10000);
                        TestAssert.True(names.Exists(delegate(string name)
                            {
                                return name.IndexOf("Jev confidence: 0.30", StringComparison.Ordinal) >= 0;
                            }), "gate confidence is visible in the dialog; jevRequests="
                                + jev.RequestCount + "; names=" + string.Join(" | ", names.ToArray()));
                        gui.ClickButtonInWindow("Tool Call", "approvalNoButton", 10000);
                        gui.WaitUntilIdle(30000);
                    }
                }
            });

            TestRunner.Run("gui.approval_mode_button", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    // The bottom-left button shows the current tool-approval mode and
                    // cycles config -> plan -> ask -> auto -> config; each click sends
                    // /approval <mode> to the CLI. With no approvalmode in the INI the
                    // default is config.
                    server.FixedReply = "ok";
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        TestAssert.Equal("config", gui.MainButtonName("approvalModeButton"), "default mode");
                        gui.ClickMainButton("approvalModeButton");
                        TestAssert.Equal("plan", gui.MainButtonName("approvalModeButton"), "after first click");
                        TestAssert.Contains(
                            File.ReadAllText(Path.Combine(ws.Path, "LLMSettings.ini")),
                            "approvalmode=plan",
                            "the mode is written to the file, so a reload cannot drop it");
                        gui.ClickMainButton("approvalModeButton");
                        TestAssert.Equal("ask", gui.MainButtonName("approvalModeButton"), "after second click");
                        gui.ClickMainButton("approvalModeButton");
                        TestAssert.Equal("auto", gui.MainButtonName("approvalModeButton"), "after third click");
                        gui.ClickMainButton("approvalModeButton");
                        TestAssert.Equal("config", gui.MainButtonName("approvalModeButton"), "cycles back");
                        TestAssert.Contains(
                            File.ReadAllText(Path.Combine(ws.Path, "LLMSettings.ini")),
                            "approvalmode=config",
                            "the file follows the button");

                        // The CLI must have received the mode (a shell tool call in
                        // config mode would otherwise open the approval dialog).
                        gui.SendTurn("what is your approval mode", 30000);
                        TestAssert.Equal("Send", gui.SendButtonName(), "turn completed");
                    }
                }
            });

            TestRunner.Run("gui.cli_stderr_shown_as_turn", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "ok";
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        // The CLI reports this on stderr: without the stderr pipe
                        // the line never reached the transcript.
                        gui.SendTurn("/approval bogus", 30000);
                        TestAssert.Equal("Send", gui.SendButtonName(), "turn completed");
                        TestAssert.Contains(gui.GetAllText(), "Error: Invalid approval mode",
                            "CLI stderr line is shown in the transcript");
                    }
                }
            });

            TestRunner.Run("gui.cli_found_with_foreign_cwd", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                using (TempWorkspace foreign = new TempWorkspace("gui-foreign-cwd"))
                {
                    server.FixedReply = "ok";
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    // A shortcut with a Start-in folder other than the install
                    // directory makes the GUI's working directory foreign; the
                    // CLI must still be found next to the GUI EXE.
                    using (GuiDriver gui = new GuiDriver(ws.Path, foreign.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("hi", 30000);
                        TestAssert.Contains(gui.GetAllText(), "ok", "reply rendered");
                    }
                }
            });

            TestRunner.Run("gui.reply_contains_you_prompt", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    // The reply quotes the user mid-line: only the CLI's own
                    // blank-line-anchored "You: " prompt may end the generation.
                    server.FixedReply = "To answer as You: phrased it, the answer is 42.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("answer the question", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "as You: phrased it", "mid-line You: text stays in the reply");
                        TestAssert.Contains(text, "the answer is 42.", "reply not truncated at the quote");
                        TestAssert.Equal("Send", gui.SendButtonName(), "idle after the turn");
                    }
                }
            });

              TestRunner.Run("gui.streamed_text_is_not_lost_in_batching", () =>
              {
                  using (FakeOpenAiServer server = new FakeOpenAiServer())
                  using (TempWorkspace ws = PackageGuiWorkspace())
                  {
                      // Streamed text is now buffered and flushed on a timer instead of
                      // rendered per chunk. Two things can go wrong that way: the tail
                      // of a turn can be lost if the buffer is not flushed at the
                      // boundary, and characters can be dropped when the reader thread
                      // and the flush timer touch the buffer at the same time. The reply
                      // ends in a marker and has no internal newlines, so a lost
                      // character shows up as a mismatch against the exact string.
                      StringBuilder reply = new StringBuilder();
                      for (int i = 0; i < 120; i++)
                          reply.Append("chunk" + i + " ");
                      reply.Append("END-OF-REPLY");
                      server.FixedReply = reply.ToString();
                      server.StreamDelayMs = 1;
                      server.StreamChunkChars = 7;
                      WriteGuiIni(ws.Path, server.BaseUrl);

                      using (GuiDriver gui = new GuiDriver(ws.Path))
                      {
                          gui.WaitUntilReady(30000);
                          gui.SendTurn("stream a long reply", 30000);

                          string text = gui.GetAllText();
                          TestAssert.Contains(text, "END-OF-REPLY",
                              "last streamed chunk flushed at the turn boundary");
                          TestAssert.Contains(text, "chunk0 ", "first chunk rendered");
                          TestAssert.Contains(text, "chunk119 ", "last numbered chunk rendered");

                          // Every chunk must survive intact and in order; the reader
                          // thread and the UI flush share the buffer under a lock.
                          int expected = 0;
                          for (int i = 0; i < 120; i++)
                          {
                              int at = text.IndexOf("chunk" + i + " ", StringComparison.Ordinal);
                              TestAssert.True(at >= 0, "chunk" + i + " present");
                              if (at >= 0 && expected >= 0)
                                  TestAssert.True(at > expected, "chunk" + i + " in order");
                              expected = at;
                          }

                          TestAssert.Equal("Send", gui.SendButtonName(), "idle after the turn");
                      }
                  }
              });

              TestRunner.Run("gui.second_turn_still_streams", () =>
              {
                  using (FakeOpenAiServer server = new FakeOpenAiServer())
                  using (TempWorkspace ws = PackageGuiWorkspace())
                  {
                      // The flush timer is parked at every turn boundary, so the
                      // second turn is the one that proves it gets started again.
                      // The symptom to catch is the reply arriving in one lump at the
                      // end instead of progressively: the marker is only reachable
                      // while the turn is still streaming, so it can never be found by
                      // a final flush.
                      server.StreamDelayMs = 60;
                      server.StreamChunkChars = 8;
                      WriteGuiIni(ws.Path, server.BaseUrl);

                      using (GuiDriver gui = new GuiDriver(ws.Path))
                      {
                          gui.WaitUntilReady(30000);

                          server.FixedReply = "FIRST-TURN-MARKER-END";
                          gui.SendTurn("first question", 30000);
                          TestAssert.Contains(gui.GetAllText(), "FIRST-TURN-MARKER-END", "first turn rendered");

                          server.FixedReply = SlowPrefix + "SECOND-STREAMING-MARKER" + SlowSuffix;
                          gui.StartTurn("second question", 30000);

                          // Must already be on screen while the turn is still running:
                          // finding it only after the turn ended would just mean the
                          // end-of-turn flush worked, which it always does.
                          Stopwatch sw = Stopwatch.StartNew();
                          bool seenWhileStreaming = false;
                          while (sw.ElapsedMilliseconds < 30000)
                          {
                              if (gui.GetAllText().Contains("SECOND-STREAMING-MARKER"))
                              {
                                  seenWhileStreaming = gui.SendButtonName() == "Stop";
                                  break;
                              }
                              Thread.Sleep(100);
                          }

                          TestAssert.True(seenWhileStreaming,
                              "second turn rendered progressively, not only at the end");

                          gui.WaitUntilIdle(30000);
                          TestAssert.Contains(gui.GetAllText(), "SECOND-STREAMING-MARKER", "marker persisted");
                          TestAssert.Equal("Send", gui.SendButtonName(), "idle after the second turn");
                      }
                  }
              });

              TestRunner.Run("gui.reply_you_colon_no_space", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    // "You:" not followed by a space can never be the CLI's
                    // prompt (it always emits "You: "); the old code held such
                    // text back forever and never finished the turn.
                    server.FixedReply = "The macro You:assign expands to 1.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("expand the macro", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "You:assign", "non-prompt You: text shown");
                        TestAssert.Contains(text, "expands to 1.", "reply completes");
                        TestAssert.Equal("Send", gui.SendButtonName(), "idle after the turn");
                    }
                }
            });

            TestRunner.Run("gui.save_load_dialogs", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "Saved nicely.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        gui.SendTurn("hello dialogs", 30000);

                        gui.ClickMainButton("saveButton");
                        gui.SetTextBoxInWindow("Save Session", "saveNameInput", "gui_sess", 10000);
                        gui.ClickButtonInWindow("Save Session", "dialogOkButton", 10000);

                        string sessionFile = Path.Combine(ws.Path, "sessions", "gui_sess.json");
                        Stopwatch sw = Stopwatch.StartNew();
                        while (sw.ElapsedMilliseconds < 10000 && !File.Exists(sessionFile))
                            Thread.Sleep(100);
                        TestAssert.True(File.Exists(sessionFile), "session file saved");
                        string json = File.ReadAllText(sessionFile, Encoding.UTF8);
                        TestAssert.Contains(json, "hello dialogs", "user content preserved");

                        gui.WaitUntilIdle(15000);

                        gui.ClickMainButton("loadButton");
                        gui.SelectListItemInWindow("Load Session", "sessionListBox", "gui_sess", 10000);
                        gui.ClickButtonInWindow("Load Session", "dialogOkButton", 10000);

                        gui.WaitUntilIdle(15000);
                    }
                }
            });

            // A session file stores what was sent to the model, and a user turn is the
            // user's message plus the context the app baked into it (the memory and
            // skills snapshots). Showing that verbatim makes it look like the user
            // typed a wall of memory dumps into their own message.
            TestRunner.Run("gui.loaded_session_hides_baked_context", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "Done.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    const string typed = "напиши ок";
                    string baked = typed + "\n\nCurrent Memories:\ncurrent_date: 29 сентября 2026\n"
                        + "\n\nSkills:\nSkills are located in C:\\skills.\n(no skills installed)";

                    // New files keep the typed text in UserText; old ones only have the
                    // combined Content and have to be split on the snapshot headers.
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "baked_new.json"),
                        SessionJson(baked, "\"UserText\":\"" + JsonText(typed) + "\","), Encoding.UTF8);
                    File.WriteAllText(Path.Combine(sessionsDir, "baked_old.json"),
                        SessionJson(baked, ""), Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        foreach (string name in new string[] { "baked_new", "baked_old" })
                        {
                            gui.ClickMainButton("loadButton");
                            gui.SelectListItemInWindow("Load Session", "sessionListBox", name, 10000);
                            gui.ClickButtonInWindow("Load Session", "dialogOkButton", 10000);
                            gui.WaitUntilIdle(15000);

                            string text = gui.GetAllText();
                            TestAssert.Contains(text, typed, name + ": the user's own message is shown");
                            TestAssert.True(!text.Contains("Current Memories:"),
                                name + ": the memory snapshot is not shown as user text");
                            TestAssert.True(!text.Contains("Skills:"),
                                name + ": the skills snapshot is not shown as user text");
                        }
                    }
                }
            });

            TestRunner.Run("gui.history_sidebar_lists_sessions", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    string[] titles = { "First history chat", "Second history chat" };
                    for (int i = 0; i < titles.Length; i++)
                    {
                        File.WriteAllText(Path.Combine(sessionsDir, "hist" + i + ".json"),
                            "{\"Version\":1,\"Title\":\"" + titles[i] + "\","
                            + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                            + "{\"Role\":\"user\",\"Content\":\"prompt " + i + "\"}]}", Encoding.UTF8);
                    }

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        List<string> items = gui.ListItemNamesInWindow(
                            "Super Simple Agent", "historyList", 10000);
                        foreach (string title in titles)
                        {
                            TestAssert.True(items.Exists(delegate(string item)
                                {
                                    return item.IndexOf(title, StringComparison.Ordinal) >= 0;
                                }), "sidebar lists " + title + ": " + string.Join(" | ", items.ToArray()));
                        }
                    }
                }
            });

            TestRunner.Run("gui.history_sidebar_loads_session", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "Done.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "hist0.json"),
                        "{\"Version\":1,\"Title\":\"First history chat\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"first chat prompt\"}]}", Encoding.UTF8);
                    File.WriteAllText(Path.Combine(sessionsDir, "hist1.json"),
                        "{\"Version\":1,\"Title\":\"Second history chat\","
                        + "\"SavedAtUtc\":\"2026-01-02T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"second chat prompt\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SelectListItemInWindow("Super Simple Agent", "historyList",
                            "Second history chat", 10000);
                        gui.WaitUntilIdle(15000);
                        TestAssert.Contains(gui.GetAllText(), "second chat prompt",
                            "picked chat is rendered in the transcript");
                        TestAssert.True(
                            GuiDriver.FindWindowByTitle(
                                "Super Simple Agent — Second history chat", 10000) != null,
                            "window title follows the picked chat");
                    }
                }
            });

            TestRunner.Run("gui.history_sidebar_switch_keeps_untouched_chat", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "Done.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    string firstPath = Path.Combine(sessionsDir, "hist0.json");
                    File.WriteAllText(firstPath,
                        "{\"Version\":1,\"Title\":\"First history chat\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"first chat prompt\"}]}", Encoding.UTF8);
                    File.WriteAllText(Path.Combine(sessionsDir, "hist1.json"),
                        "{\"Version\":1,\"Title\":\"Second history chat\","
                        + "\"SavedAtUtc\":\"2026-01-02T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"second chat prompt\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SelectListItemInWindow("Super Simple Agent", "historyList",
                            "First history chat", 10000);
                        gui.WaitUntilIdle(15000);
                        DateTime openedWrite = File.GetLastWriteTimeUtc(firstPath);
                        Thread.Sleep(1300);
                        // Switching away without writing anything must not rewrite
                        // the chat being left: that rewrite bumped its save time and
                        // moved it into today's group in the sidebar. The window
                        // title now carries the first chat's name, so look it up
                        // by the full title.
                        gui.SelectListItemInWindow("Super Simple Agent — First history chat",
                            "historyList", "Second history chat", 10000);
                        gui.WaitUntilIdle(15000);
                        TestAssert.True(openedWrite == File.GetLastWriteTimeUtc(firstPath),
                            "leaving a chat without writing to it keeps its file untouched");
                        TestAssert.Contains(gui.GetAllText(), "second chat prompt",
                            "the picked chat is still rendered");
                    }
                }
            });

            TestRunner.Run("gui.history_sidebar_guard_while_generating", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "A very long answer that keeps the turn running.";
                    server.StreamDelayMs = 20;
                    server.StreamChunkChars = 8;
                    server.LongMarkdownReplies = true;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "other.json"),
                        "{\"Version\":1,\"Title\":\"Other chat\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"other chat prompt\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.StartTurn("keep this turn running", 30000);
                        gui.SelectListItemInWindow("Super Simple Agent", "historyList",
                            "Other chat", 10000);
                        // The refusal is rendered through Dispatcher.BeginInvoke,
                        // so poll instead of reading once after the selection.
                        string text = gui.GetAllText();
                        DateTime noticeDeadline = DateTime.UtcNow.AddSeconds(5);
                        while (text.IndexOf("Stop the current answer before switching chats.",
                                   StringComparison.Ordinal) < 0
                            && DateTime.UtcNow < noticeDeadline)
                        {
                            Thread.Sleep(250);
                            text = gui.GetAllText();
                        }
                        TestAssert.Contains(text, "Stop the current answer before switching chats.",
                            "the switch is refused with an explanation");
                        TestAssert.True(text.IndexOf("other chat prompt", StringComparison.Ordinal) < 0,
                            "the other chat was not loaded mid-turn");
                        TestAssert.Equal("Stop", gui.SendButtonName(), "the original turn still runs");
                        gui.WaitUntilIdle(30000);
                    }
                }
            });

            TestRunner.Run("gui.history_sidebar_toggle", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "one.json"),
                        "{\"Version\":1,\"Title\":\"Sidebar probe chat\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"probe\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.WaitForMainElementOffscreen("historyList", false, 10000);
                        gui.ClickMainButton("historyButton");
                        gui.WaitForMainElementOffscreen("historyList", true, 10000);

                        // The click's handler writes the INI before the UI thread
                        // can answer; the sidebar wait above already proves it
                        // finished, so a short retry is enough for a transient
                        // share violation.
                        string sidebarValue = null;
                        Exception lastError = null;
                        DateTime iniDeadline = DateTime.UtcNow.AddSeconds(5);
                        while (DateTime.UtcNow < iniDeadline)
                        {
                            try
                            {
                                sidebarValue = new ConfigHandler(Path.Combine(ws.Path, "LLMSettings.ini"))
                                    .GetConfigValue("historysidebar");
                            }
                            catch (Exception ex) { lastError = ex; }
                            if (sidebarValue == "0")
                                break;
                            Thread.Sleep(200);
                        }
                        TestAssert.Equal("0", sidebarValue,
                            "hidden state written to the INI"
                                + (lastError == null ? "" : " (last read error: " + lastError.Message + ")"));
                    }

                    // Restart: the hidden state must survive.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.WaitForMainElementOffscreen("historyList", true, 10000);
                        gui.ClickMainButton("historyButton");
                        gui.WaitForMainElementOffscreen("historyList", false, 10000);
                    }
                }
            });

            TestRunner.Run("gui.history_clear_forgets_session", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "keepme.json"),
                        "{\"Version\":1,\"Title\":\"Keep me chat\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"keep me marker\"},"
                        + "{\"Role\":\"assistant\",\"Content\":\"kept answer\"}]}", Encoding.UTF8);
                    File.WriteAllText(Path.Combine(sessionsDir, "otherchat.json"),
                        "{\"Version\":1,\"Title\":\"Other chat\","
                        + "\"SavedAtUtc\":\"2026-01-02T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"other marker\"},"
                        + "{\"Role\":\"assistant\",\"Content\":\"other answer\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SelectListItemInWindow("Super Simple Agent", "historyList",
                            "Keep me chat", 10000);
                        gui.WaitUntilIdle(15000);
                        TestAssert.True(
                            GuiDriver.FindWindowByTitle(
                                "Super Simple Agent — Keep me chat", 10000) != null,
                            "window title follows the sidebar chat");

                        gui.ClickMainButton("clearButton");
                        TestAssert.True(GuiDriver.FindWindowByTitle("Super Simple Agent", 15000) != null,
                            "Clear forgets the loaded session instead of keeping its name");

                        // If Clear had kept the name, this switch would first send
                        // "/save keepme" and overwrite the saved chat with the
                        // cleared conversation.
                        gui.SelectListItemInWindow("Super Simple Agent", "historyList",
                            "Other chat", 10000);
                        gui.WaitUntilIdle(15000);
                        string keepme = File.ReadAllText(Path.Combine(sessionsDir, "keepme.json"));
                        TestAssert.Contains(keepme, "keep me marker",
                            "Clear did not let the next switch overwrite the old chat");
                    }
                }
            });

            TestRunner.Run("gui.session_dialog_shows_title", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply = "Done.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string sessionsDir = Path.Combine(ws.Path, "sessions");
                    Directory.CreateDirectory(sessionsDir);
                    File.WriteAllText(Path.Combine(sessionsDir, "titled.json"),
                        "{\"Version\":1,\"Title\":\"A readable chat title\","
                        + "\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":["
                        + "{\"Role\":\"user\",\"Content\":\"hello\"},"
                        + "{\"Role\":\"assistant\",\"Content\":\"Done.\"}]}", Encoding.UTF8);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("loadButton");
                        List<string> items = gui.ListItemNamesInWindow(
                            "Load Session", "sessionListBox", 10000);
                        TestAssert.True(items.Exists(delegate(string item)
                            {
                                return item.IndexOf("A readable chat title", StringComparison.Ordinal) >= 0;
                            }), "session list shows the chat title");

                        gui.SelectListItemInWindow("Load Session", "sessionListBox", "titled", 10000);
                        gui.ClickButtonInWindow("Load Session", "dialogOkButton", 10000);
                        gui.WaitUntilIdle(15000);
                        TestAssert.True(
                            GuiDriver.FindWindowByTitle(
                                "Super Simple Agent — A readable chat title", 10000) != null,
                            "window title follows the chat title");
                    }
                }
            });

            TestRunner.Run("gui.markdown_table", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply =
                        "Here is the table.\n\n" +
                        "| Name | Value |\n" +
                        "|:-----|------:|\n" +
                        "| alpha | 1 |\n" +
                        "| beta  | 22 |";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("show the table", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "alpha", "table cell rendered");
                        TestAssert.True(!text.Contains(":-----"), "separator row consumed into WPF table");
                    }
                }
            });

            TestRunner.Run("gui.markdown_crash_cases", () =>
            {
                // Ragged table row (Markdig pads it with an empty childless cell)
                // and a link whose label holds an autolink (WPF forbids a
                // Hyperlink inside a Hyperlink) — both used to crash Render.
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply =
                        "Table with a short row:\n\n" +
                        "| Name | Value |\n" +
                        "|:-----|------:|\n" +
                        "| alpha |\n" +
                        "\n" +
                        "Nested link: [<http://inner.example>](http://outer.example)";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("show the crash cases", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "alpha", "ragged-row table rendered");
                        TestAssert.True(!text.Contains(":-----"), "separator row consumed");
                        TestAssert.Contains(text, "http://inner.example", "autolink text preserved");
                        TestAssert.Contains(text, "http://outer.example", "outer url preserved");
                    }
                }
            });

            TestRunner.Run("gui.markdown_lists_blockquote", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply =
                        "Here are the items:\n\n" +
                        "- alpha\n" +
                        "- beta\n\n" +
                        "1. first\n" +
                        "2. second\n\n" +
                        "> quoted line";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("show the list", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "alpha", "unordered item rendered");
                        TestAssert.Contains(text, "\u2022", "bullet marker rendered");
                        TestAssert.Contains(text, "first", "ordered item rendered");
                        TestAssert.Contains(text, "2.", "ordered marker rendered");
                        TestAssert.Contains(text, "quoted line", "blockquote text rendered");
                        TestAssert.True(!text.Contains("- alpha"), "list marker consumed");
                        TestAssert.True(!text.Contains("> quoted"), "blockquote marker consumed");
                    }
                }
            });

            TestRunner.Run("gui.code_block_copy", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply =
                        "Here is the code:\n\n" +
                        "```python\n" +
                        "print('hello')\n" +
                        "print('world')\n" +
                        "```\n\n" +
                        "Done.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("show the code", 30000);

                        string text = gui.GetAllText();
                        TestAssert.Contains(text, "print('hello')", "code text rendered");
                        TestAssert.Contains(text, "python", "language label rendered");
                        TestAssert.Contains(text, "Done.", "text after code block preserved");
                        TestAssert.True(!text.Contains("```"), "fence markers consumed");
                        TestAssert.True(!text.Contains("Copy"), "copy buttons are icons, not text labels");

                        gui.ClearClipboard();
                        gui.ClickMainButton("codeCopyButton");
                        string copied = gui.ReadClipboardContaining("print('hello')", 5000);
                        TestAssert.Contains(copied, "print('hello')", "code copied");
                        TestAssert.True(!copied.Contains("```"), "fence markers excluded from copied code");
                        TestAssert.True(!copied.Contains("Done."), "surrounding text excluded from copied code");

                        // Index 1 = the assistant turn's message copy button (index 0 is the user turn).
                        gui.ClickMainButton("copyButton", 1);
                        string message = gui.ReadClipboardContaining("```python", 5000);
                        TestAssert.Contains(message, "Done.", "message copy includes full reply");
                        TestAssert.Contains(message, "```python", "message copy keeps raw markdown");
                    }
                }
            });

            TestRunner.Run("gui.markdown_edge_cases", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.FixedReply =
                        "Mixed **bold**, *italic*, ~~strike~~ and `code` in one line.\n" +
                        "\n" +
                        "- top one\n" +
                        "  - nested one\n" +
                        "- top two\n" +
                        "\n" +
                        "1. step one\n" +
                        "2. step two\n" +
                        "\n" +
                        "- [x] done item\n" +
                        "- [ ] open item\n" +
                        "\n" +
                        "> note **inside** quote\n" +
                        "\n" +
                        "| Left | Right |\n" +
                        "|:-----|------:|\n" +
                        "| `a1` | **b2** |\n" +
                        "\n" +
                        "---\n" +
                        "\n" +
                        "See [docs](https://example.com/docs) and [mail](mailto:x@y.z) for more.\n" +
                        "\n" +
                        "2.4.1. dotted paragraph line.";
                    server.StreamDelayMs = 5;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.SendTurn("show the edge cases", 30000);

                        string text = gui.GetAllText();

                        // Inline styles: rendered without raw markers.
                        TestAssert.True(!text.Contains("**bold**"), "bold markers consumed");
                        TestAssert.True(!text.Contains("*italic*"), "italic markers consumed");
                        TestAssert.True(!text.Contains("~~strike~~"), "strikethrough markers consumed");
                        TestAssert.True(!text.Contains("`code`"), "code span markers consumed");

                        // Lists: nested and ordered, markers consumed.
                        TestAssert.Contains(text, "nested one", "nested list item rendered");
                        TestAssert.Contains(text, "step two", "ordered item rendered");
                        TestAssert.True(!text.Contains("- top one"), "unordered marker consumed");

                        // Task list.
                        TestAssert.Contains(text, "[x]", "checked task rendered");
                        TestAssert.Contains(text, "[ ]", "unchecked task rendered");

                        // Blockquote with inline bold.
                        TestAssert.Contains(text, "inside", "blockquote inline text rendered");
                        TestAssert.True(!text.Contains("> note"), "blockquote marker consumed");

                        // Table with inline code and bold cells.
                        TestAssert.Contains(text, "a1", "code cell rendered");
                        TestAssert.Contains(text, "b2", "bold cell rendered");
                        TestAssert.True(!text.Contains(":-----"), "table separator consumed");

                        // Links: http as hyperlink label, mailto as plain label.
                        TestAssert.Contains(text, "docs", "link label rendered");
                        TestAssert.Contains(text, "mail", "mailto label rendered");
                        TestAssert.True(!text.Contains("mailto:"), "mailto url not displayed");
                        TestAssert.True(!text.Contains("(https://"), "raw link syntax not displayed");

                        // A dotted version line must stay a paragraph, not a list.
                        TestAssert.Contains(text, "2.4.1. dotted paragraph line.", "dotted line stays plain text");
                    }
                }
            });

            TestRunner.Run("gui.window_and_long_chat", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    server.LongMarkdownReplies = true;
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    string sessionPerf = Path.Combine(
                        Path.GetDirectoryName(TestLog.LogPath) ?? ".",
                        "gui-session.perf.tsv");
                    using (StreamWriter perf = new StreamWriter(sessionPerf, false, Encoding.UTF8))
                    {
                        perf.WriteLine("turn\twait_ms\tgui_workingset_mb\tcli_workingset_mb");

                        using (GuiDriver gui = new GuiDriver(ws.Path))
                        {
                            gui.WaitUntilReady(30000);

                            Process cli = null;
                            Stopwatch ready = Stopwatch.StartNew();
                            while (ready.ElapsedMilliseconds < 15000 && cli == null)
                            {
                                cli = gui.FindCliProcess();
                                if (cli == null)
                                    System.Threading.Thread.Sleep(100);
                            }
                            TestAssert.True(cli != null, "CLI process started under work dir");

                            const int turns = 50;
                            for (int i = 1; i <= turns; i++)
                            {
                                Stopwatch turnSw = Stopwatch.StartNew();
                                gui.SendTurn("turn " + i, 60000);
                                turnSw.Stop();

                                long guiMb = WorkingSetMb(gui.GuiProcess);
                                Process cliProc = gui.FindCliProcess() ?? cli;
                                long cliMb = WorkingSetMb(cliProc);
                                perf.WriteLine(string.Format("{0}\t{1}\t{2}\t{3}",
                                    i, turnSw.ElapsedMilliseconds, guiMb, cliMb));
                                perf.Flush();
                                TestLog.Detail(string.Format(
                                    "turn {0} wait_ms={1} gui_mb={2} cli_mb={3}",
                                    i, turnSw.ElapsedMilliseconds, guiMb, cliMb));
                            }
                        }
                    }
                    TestLog.Info("gui-session.perf.tsv=" + sessionPerf);
                }
            });

            TestRunner.Run("gui.repetition_guard_box_survives_a_restart", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string iniPath = Path.Combine(ws.Path, "LLMSettings.ini");

                    // How prone a model is to loop is the user's call, so the key must
                    // reach the INI the CLI reads. A box that only worked for the
                    // session it was ticked in would silently leave the guard off.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        // Off on a config that never mentions the key.
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.True(
                            !gui.GetCheckBoxStateInWindow("Options", "RepetitionGuardCheckBox", 10000),
                            "unchecked on a fresh config");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);

                        // Reopening Options starts on the first category, so the box
                        // only exists to the driver once the System page is shown.
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.True(
                            gui.SetCheckBoxInWindow("Options", "RepetitionGuardCheckBox", true, 10000),
                            "ticked");
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                        TestAssert.Equal("1", new ConfigHandler(iniPath).GetConfigValue("repetitionguard"),
                            "saved as enabled");
                    }

                    // And it is still ticked when the app is started again.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.True(
                            gui.GetCheckBoxStateInWindow("Options", "RepetitionGuardCheckBox", 10000),
                            "still ticked after a restart");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    // Ticking it back off has to be saved too, otherwise the setting
                    // could only ever be turned on.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        gui.SetCheckBoxInWindow("Options", "RepetitionGuardCheckBox", false, 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    TestAssert.Equal("0", new ConfigHandler(iniPath).GetConfigValue("repetitionguard"),
                        "saved as disabled again");
                }
            });

            TestRunner.Run("gui.auto_review_box_survives_a_restart", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string iniPath = Path.Combine(ws.Path, "LLMSettings.ini");
                    // Non-default advanced values: saving Options must carry
                    // them through, not reset them to defaults.
                    File.AppendAllText(iniPath,
                        "autoreviewtools=run_shell_command,run_python_script\r\n" +
                        "autoreviewtimeoutms=12345\r\n" +
                        "autoreviewmaxdenials=2\r\n" +
                        "autoreviewmodel=reviewer-model\r\n", Encoding.UTF8);

                    // The exec auto-reviewer is an auto-mode safety layer, so
                    // its toggle must reach the INI the CLI reads. A box that
                    // only worked for the session it was ticked in would
                    // silently leave the layer off.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        // On for a fresh config: the initial writer enables it
                        // for new installs.
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.True(
                            gui.GetCheckBoxStateInWindow("Options", "AutoReviewEnabledCheckBox", 10000),
                            "checked on a fresh config");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);

                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        gui.SetCheckBoxInWindow("Options", "AutoReviewEnabledCheckBox", false, 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                        TestAssert.Equal("0", new ConfigHandler(iniPath).GetConfigValue("autoreviewenabled"),
                            "saved as disabled");
                        TestAssert.Equal("run_shell_command,run_python_script",
                            new ConfigHandler(iniPath).GetConfigValue("autoreviewtools"),
                            "autoreviewtools carried through Options save");
                        TestAssert.Equal("12345",
                            new ConfigHandler(iniPath).GetConfigValue("autoreviewtimeoutms"),
                            "autoreviewtimeoutms carried through Options save");
                        TestAssert.Equal("2",
                            new ConfigHandler(iniPath).GetConfigValue("autoreviewmaxdenials"),
                            "autoreviewmaxdenials carried through Options save");
                        TestAssert.Equal("reviewer-model",
                            new ConfigHandler(iniPath).GetConfigValue("autoreviewmodel"),
                            "autoreviewmodel carried through Options save");
                    }

                    // And it is still unticked when the app is started again.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.True(
                            !gui.GetCheckBoxStateInWindow("Options", "AutoReviewEnabledCheckBox", 10000),
                            "still unticked after a restart");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    // Ticking it back on has to be saved too.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        gui.SetCheckBoxInWindow("Options", "AutoReviewEnabledCheckBox", true, 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    TestAssert.Equal("1", new ConfigHandler(iniPath).GetConfigValue("autoreviewenabled"),
                        "saved as enabled again");
                }
            });

            TestRunner.Run("gui.mcp_options_page", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string mcpPath = Path.Combine(ws.Path, "mcp.json");
                    try
                    {
                        using (GuiDriver gui = new GuiDriver(ws.Path))
                        {
                            gui.WaitUntilReady(30000);
                            gui.ClickMainButton("optionsButton");
                            gui.SelectListItemInWindow("Options", "CategoryListBox", "MCP", 10000);
                            gui.ClickButtonInWindow("Options", "mcpAddButton", 10000);
                            gui.SetTextBoxInWindow("Options", "mcpName", "GuiTestSrv", 10000);
                            gui.SelectComboItemInWindow("Options", "mcpTransport", "stdio", 10000);
                            gui.SetTextBoxInWindow("Options", "mcpCommand", @"C:\dummy\server.exe", 10000);
                            gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                            gui.WaitForDialogClosed("Options", 10000);
                        }
                        TestAssert.True(File.Exists(mcpPath), "Options save wrote mcp.json");
                        var saved = JObject.Parse(File.ReadAllText(mcpPath));
                        TestAssert.Equal(@"C:\dummy\server.exe",
                            (string)saved["mcpServers"]["GuiTestSrv"]["command"], "server saved");
                        TestAssert.True(saved["mcpServers"]["GuiTestSrv"]["type"] == null,
                            "stdio entry stays portable");
                    }
                    finally
                    {
                        if (File.Exists(mcpPath)) File.Delete(mcpPath);
                        if (File.Exists(Path.Combine(ws.Path, "mcp-oauth-tokens.json")))
                            File.Delete(Path.Combine(ws.Path, "mcp-oauth-tokens.json"));
                        string mcpDir = Path.Combine(ws.Path, "MCP");
                        if (Directory.Exists(mcpDir)) Directory.Delete(mcpDir, true);
                    }
                }
            });

            TestRunner.Run("gui.mcp_tools_appear", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string mcpPath = Path.Combine(ws.Path, "mcp.json");
                    try
                    {
                        var settings = new McpSettings(ws.Path);
                        var srv = new McpServer { Name = "GuiCacheSrv", Transport = "stdio",
                            Command = @"C:\dummy\server.exe" };
                        srv.Validate(ws.Path);
                        settings.Servers.Add(srv);
                        settings.Save();
                        Directory.CreateDirectory(Path.GetDirectoryName(srv.CachePath));
                        File.WriteAllText(srv.CachePath,
                            "{\"name\":\"GuiCacheSrv\",\"tools\":[{\"name\":\"search\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}}}}]}",
                            Encoding.UTF8);
                        using (GuiDriver gui = new GuiDriver(ws.Path))
                        {
                            gui.WaitUntilReady(30000);
                            gui.ClickMainButton("optionsButton");
                            gui.SelectListItemInWindow("Options", "CategoryListBox", "Tools", 10000);
                            var names = gui.ListItemNamesInWindow("Options", "ToolsListBox", 10000);
                            TestAssert.True(names.Contains("GuiCacheSrv/search"),
                                "cached MCP tool listed on the Tools page");
                            gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                            gui.WaitForDialogClosed("Options", 10000);
                        }
                    }
                    finally
                    {
                        if (File.Exists(mcpPath)) File.Delete(mcpPath);
                        if (File.Exists(Path.Combine(ws.Path, "mcp-oauth-tokens.json")))
                            File.Delete(Path.Combine(ws.Path, "mcp-oauth-tokens.json"));
                        string mcpDir = Path.Combine(ws.Path, "MCP");
                        if (Directory.Exists(mcpDir)) Directory.Delete(mcpDir, true);
                    }
                }
            });

            TestRunner.Run("gui.workspace_page_survives_a_restart", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string iniPath = Path.Combine(ws.Path, "LLMSettings.ini");
                    string proj = Path.Combine(ws.Path, "proj");
                    Directory.CreateDirectory(proj);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);

                        // Fresh config: the page shows the defaults and the
                        // effective launch folder without any keys in the INI.
                        TestAssert.True(
                            gui.GetCheckBoxStateInWindow("Options", "WorkspaceEnabledCheckBox", 10000),
                            "instructions reading is on by default");
                        TestAssert.Equal("32", gui.GetTextBoxTextInWindow("Options", "WorkspaceMaxKbTextBox", 10000),
                            "32 KB default");

                        gui.SetTextBoxInWindow("Options", "WorkspacePathTextBox", proj, 10000);
                        gui.SetTextBoxInWindow("Options", "WorkspaceMaxKbTextBox", "8", 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    // The keys must land in the INI the CLI reads.
                    ConfigHandler saved = new ConfigHandler(iniPath);
                    TestAssert.Equal(proj, saved.GetConfigValue("workspacepath"), "workspace path saved");
                    TestAssert.Equal("8", saved.GetConfigValue("workspacemaxkb"), "size budget saved");
                    TestAssert.Equal("1", saved.GetConfigValue("workspaceenabled"), "enabled saved");

                    // And the page shows the same values after a restart.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);
                        TestAssert.Equal(proj, gui.GetTextBoxTextInWindow("Options", "WorkspacePathTextBox", 10000),
                            "path survives a restart");
                        TestAssert.Equal("8", gui.GetTextBoxTextInWindow("Options", "WorkspaceMaxKbTextBox", 10000),
                            "budget survives a restart");
                        var status = gui.FindByIdInWindow("Options", "WorkspaceStatusText", 10000);
                        TestAssert.True(status != null, "workspace status is visible");
                        TestAssert.True((status.Current.Name ?? string.Empty).Contains(proj),
                            "status names the configured workspace root");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    // Turning the feature off must reach the INI too.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);
                        gui.SetCheckBoxInWindow("Options", "WorkspaceEnabledCheckBox", false, 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    TestAssert.Equal("0", new ConfigHandler(iniPath).GetConfigValue("workspaceenabled"),
                        "switch off saved");
                }
            });

            TestRunner.Run("gui.workspace_directory_options_are_hidden_on_tool_pages", () =>
            {
                // The tool manifests still declare the two directory options (the CLI
                // passes them to the tool processes), but the GUI must not render
                // them on the per-tool pages any more.
                string toolsDir = Path.GetFullPath(Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Tools"));
                if (!Directory.Exists(toolsDir))
                {
                    TestRunner.Skip("tool manifests not found: " + toolsDir);
                    return;
                }

                List<ToolOptionDefinition> options = ToolOptionsRegistry.LoadOptionsFromDirectory(toolsDir);
                ToolOptionDefinition memories = null;
                ToolOptionDefinition skills = null;
                foreach (ToolOptionDefinition option in options)
                {
                    if (string.Equals(option.Name, "memoriesDirectory", StringComparison.OrdinalIgnoreCase))
                        memories = option;
                    if (string.Equals(option.Name, "skillsDirectory", StringComparison.OrdinalIgnoreCase))
                        skills = option;
                }

                TestAssert.True(memories != null, "memoriesDirectory option declared");
                TestAssert.True(memories != null && memories.Hidden,
                    "memoriesDirectory is hidden from the tool pages");
                TestAssert.True(skills != null, "skillsDirectory option declared");
                TestAssert.True(skills != null && skills.Hidden,
                    "skillsDirectory is hidden from the tool pages");

                // And the running window agrees: the tool page shows the other
                // memory options but not the directory, and a package whose only
                // option is hidden no longer gets a category at all. The skill
                // tool still gets a page now: it has a visible selfImprovement
                // option, but the hidden skillsDirectory must not be on it.
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string packageTools = Path.Combine(ws.Path, "tools");
                    Directory.CreateDirectory(packageTools);
                    File.Copy(Path.Combine(toolsDir, "MemoryTools", "MemoryTools.json"),
                        Path.Combine(packageTools, "MemoryTools.json"), true);
                    File.Copy(Path.Combine(toolsDir, "SkillTools", "SkillTools.json"),
                        Path.Combine(packageTools, "SkillTools.json"), true);
                    // A synthetic package whose only option is hidden: it must
                    // get no category at all.
                    File.WriteAllText(Path.Combine(packageTools, "HiddenOnlyTools.json"),
                        "{\"name\":\"Hidden Only Tools\",\"executable\":\"HiddenOnlyTools.exe\"," +
                        "\"options\":[{\"name\":\"hiddenOption\",\"label\":\"Hidden Option\"," +
                        "\"type\":\"string\",\"default\":\"\",\"hidden\":true}]," +
                        "\"tools\":[{\"name\":\"noop\",\"description\":\"No-op.\",\"parameters\":[]}]}");

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);

                        List<string> categories = gui.ListItemNamesInWindow("Options", "CategoryListBox", 10000);
                        TestAssert.True(CategoryExists(categories, "Memory Tools"),
                            "the memory tool still has its own page");
                        TestAssert.True(CategoryExists(categories, "Skill Tools"),
                            "the skill tool still has its own page: it has a visible selfImprovement option");
                        TestAssert.True(!CategoryExists(categories, "Hidden Only Tools"),
                            "a package whose only option is hidden gets no page at all");

                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Memory Tools", 10000);
                        List<string> names = gui.ElementNamesInWindow("Options", 10000);
                        // The manifest label is the giveaway: it only appears when
                        // the option is rendered on the tool page.
                        TestAssert.True(!NameExists(names, "Memories Directory override (blank"),
                            "the memories directory field is not on the tool page");
                        TestAssert.True(NameExists(names, "Max Memory Content Length"),
                            "the other memory options are still on the tool page");

                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Skill Tools", 10000);
                        names = gui.ElementNamesInWindow("Options", 10000);
                        TestAssert.True(!NameExists(names, "Skills Directory override (blank"),
                            "the skills directory field is not on the tool page");
                        TestAssert.True(NameExists(names, "Self-improvement"),
                            "the visible self-improvement option is on the tool page");

                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }
                }
            });

            TestRunner.Run("gui.workspace_state_folders_and_overrides", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string iniPath = Path.Combine(ws.Path, "LLMSettings.ini");
                    string proj = Path.Combine(ws.Path, "proj");
                    string sharedMemories = Path.Combine(ws.Path, "shared-memories");
                    string sharedSkills = Path.Combine(ws.Path, "shared-skills");
                    Directory.CreateDirectory(proj);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);

                        // The directory overrides live on this page now.
                        TestAssert.Equal("",
                            gui.GetTextBoxTextInWindow("Options", "MemoriesDirectoryOverrideTextBox", 10000),
                            "no memories override by default");
                        TestAssert.Equal("",
                            gui.GetTextBoxTextInWindow("Options", "SkillsDirectoryOverrideTextBox", 10000),
                            "no skills override by default");

                        gui.SetTextBoxInWindow("Options", "WorkspacePathTextBox", proj, 10000);
                        gui.SetTextBoxInWindow("Options", "MemoriesDirectoryOverrideTextBox", sharedMemories, 10000);
                        gui.SetTextBoxInWindow("Options", "SkillsDirectoryOverrideTextBox", sharedSkills, 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    ConfigHandler saved = new ConfigHandler(iniPath);
                    TestAssert.Equal(sharedMemories, saved.GetConfigValue("memoriesdirectory"),
                        "memories override saved");
                    TestAssert.Equal(sharedSkills, saved.GetConfigValue("skillsdirectory"),
                        "skills override saved");

                    // The whole state structure exists, empty, right after the save.
                    string[] folders = { "sessions", "memories", "skills", "plans", "knowledge", "rag-index" };
                    foreach (string folder in folders)
                    {
                        TestAssert.True(Directory.Exists(Path.Combine(proj, ".ssa", folder)),
                            folder + " folder created");
                    }

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "Workspace", 10000);
                        TestAssert.Equal(sharedMemories,
                            gui.GetTextBoxTextInWindow("Options", "MemoriesDirectoryOverrideTextBox", 10000),
                            "memories override survives a restart");
                        TestAssert.Equal(sharedSkills,
                            gui.GetTextBoxTextInWindow("Options", "SkillsDirectoryOverrideTextBox", 10000),
                            "skills override survives a restart");

                        var effective = gui.FindByIdInWindow("Options", "MemoriesEffectiveText", 10000);
                        TestAssert.True(effective != null
                            && (effective.Current.Name ?? string.Empty).Contains(sharedMemories),
                            "the effective memories path shows the override");

                        var foldersText = gui.FindByIdInWindow("Options", "StateFoldersText", 10000);
                        TestAssert.True(foldersText != null
                            && (foldersText.Current.Name ?? string.Empty).Contains("rag-index"),
                            "the state folder list names every store");

                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }
                }
            });

            TestRunner.Run("gui.response_timeout_boxes_survive_a_restart", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string iniPath = Path.Combine(ws.Path, "LLMSettings.ini");

                    // A slow local model can blow past the 120 s stall / 300 s request
                    // caps, so the user must be able to raise them in Options and have
                    // the value reach the INI the CLI reads.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.Equal("120", gui.GetTextBoxTextInWindow("Options", "StreamStallTimeoutTextBox", 10000),
                            "stall default");
                        TestAssert.Equal("300", gui.GetTextBoxTextInWindow("Options", "ResponseTimeoutTextBox", 10000),
                            "request default");
                        gui.SetTextBoxInWindow("Options", "StreamStallTimeoutTextBox", "240", 10000);
                        gui.SetTextBoxInWindow("Options", "ResponseTimeoutTextBox", "500", 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }

                    // The values must land in the INI the CLI reads.
                    ConfigHandler saved = new ConfigHandler(iniPath);
                    TestAssert.Equal("240", saved.GetConfigValue("streamstalltimeout"), "stall saved");
                    TestAssert.Equal("500", saved.GetConfigValue("requesttimeout"), "request saved");

                    // ...and come back when the app starts again.
                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.SelectListItemInWindow("Options", "CategoryListBox", "System", 10000);
                        TestAssert.Equal("240", gui.GetTextBoxTextInWindow("Options", "StreamStallTimeoutTextBox", 10000),
                            "stall after restart");
                        TestAssert.Equal("500", gui.GetTextBoxTextInWindow("Options", "ResponseTimeoutTextBox", 10000),
                            "request after restart");
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }
                }
            });

            TestRunner.Run("gui.colors_dialog_exposes_every_setting", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);
                        gui.ClickMainButton("optionsButton");
                        gui.ClickButtonInWindow("Options", "chooseColorsButton", 15000);

                        // Every configurable color must be reachable in the dialog;
                        // keys used to be dropped silently when a row had no preview.
                        List<string> chooseIds = gui.AutomationIdsInWindow("Colors", "chooseButton_", 10000);
                        TestAssert.Equal(ColorHelper.ColorConfigs.Count, chooseIds.Count,
                            "one Choose button per configurable color");
                        foreach (string key in ColorHelper.ColorConfigs.Keys)
                            TestAssert.True(chooseIds.Contains("chooseButton_" + key),
                                "Colors dialog has a row for " + key);

                        gui.ClickButtonInWindow("Colors", "colorsCancelButton", 10000);
                        gui.WaitForDialogClosed("Colors", 10000);
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                    }
                }
            });

            TestRunner.Run("gui.theme_selection_saves_and_cancel_keeps_it", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string colorsPath = Path.Combine(ws.Path, "colors.ini");

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        gui.ClickMainButton("optionsButton");
                        gui.SelectComboItemInWindow("Options", "themeComboBox", "Solarized Dark", 10000);
                        gui.ClickButtonInWindow("Options", "optionsOkButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                        TestAssert.Equal("solarizeddark", ThemeSetting(colorsPath), "theme saved on OK");

                        // Previewing another theme and cancelling must not persist it.
                        gui.ClickMainButton("optionsButton");
                        gui.SelectComboItemInWindow("Options", "themeComboBox", "Dracula", 10000);
                        gui.ClickButtonInWindow("Options", "optionsCancelButton", 10000);
                        gui.WaitForDialogClosed("Options", 10000);
                        TestAssert.Equal("solarizeddark", ThemeSetting(colorsPath), "theme unchanged after cancel");
                    }
                }
            });

            TestRunner.Run("gui.scheduled_tasks_window_and_add", () =>
            {
                using (FakeOpenAiServer server = new FakeOpenAiServer())
                using (TempWorkspace ws = PackageGuiWorkspace())
                {
                    WriteGuiIni(ws.Path, server.BaseUrl);
                    string storePath = Path.Combine(ws.Path, "scheduled-tasks.json");

                    using (GuiDriver gui = new GuiDriver(ws.Path))
                    {
                        gui.WaitUntilReady(30000);

                        gui.ClickMainButton("scheduledButton");
                        GuiDriver.FindWindowByTitle("Scheduled tasks", 10000);

                        // Add a task through the form. The schedule editor defaults to a
                        // valid "every 15m", so only name + prompt need to be filled in.
                        gui.SetTextBoxInWindow("Scheduled tasks", "newTaskName", "Nightly digest", 10000);
                        gui.SetTextBoxInWindow("Scheduled tasks", "newTaskPrompt", "Summarize the day.", 10000);
                        gui.ClickButtonInWindow("Scheduled tasks", "addTaskButton", 10000);

                        // It shows up in the task list.
                        gui.SelectListItemInWindow("Scheduled tasks", "scheduledTasksList", "Nightly digest", 10000);

                        // Persisted to the job store next to the GUI exe.
                        string storeText = string.Empty;
                        for (int i = 0; i < 50; i++)
                        {
                            if (File.Exists(storePath))
                                storeText = File.ReadAllText(storePath);
                            if (storeText.IndexOf("Nightly digest", StringComparison.Ordinal) >= 0)
                                break;
                            Thread.Sleep(100);
                        }
                        TestAssert.True(storeText.IndexOf("Nightly digest", StringComparison.Ordinal) >= 0,
                            "job store written: " + Tail(storeText));

                        // Disable it: the row stays selected and gains a "(disabled)"
                        // marker once the scheduler persists the change + refreshes.
                        gui.ClickButtonInWindow("Scheduled tasks", "toggleEnableButton", 10000);
                        gui.SelectListItemInWindow("Scheduled tasks", "scheduledTasksList", "(disabled)", 10000);

                        // Remove it: the selected task disappears from the store.
                        gui.ClickButtonInWindow("Scheduled tasks", "removeTaskButton", 10000);
                        string afterRemove = string.Empty;
                        for (int i = 0; i < 50; i++)
                        {
                            if (File.Exists(storePath))
                                afterRemove = File.ReadAllText(storePath);
                            if (afterRemove.IndexOf("Nightly digest", StringComparison.Ordinal) < 0)
                                break;
                            Thread.Sleep(100);
                        }
                        TestAssert.True(afterRemove.IndexOf("Nightly digest", StringComparison.Ordinal) < 0,
                            "task removed from the store: " + Tail(afterRemove));

                        gui.ClickButtonInWindow("Scheduled tasks", "closeButton", 10000);
                        gui.WaitForDialogClosed("Scheduled tasks", 10000);
                    }
                }
            });
        }

        static string ThemeSetting(string colorsPath)
        {
            var settings = IniFileHandler.LoadIni(colorsPath);
            string theme;
            return settings.TryGetValue("theme", out theme) ? (theme ?? "").Trim() : "";
        }

        static string HexColor(System.Windows.Media.Color color)
        {
            return string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", color.A, color.R, color.G, color.B);
        }

        static long WorkingSetMb(Process p)
        {
            try
            {
                if (p == null || p.HasExited) return 0;
                p.Refresh();
                return p.WorkingSet64 / (1024 * 1024);
            }
            catch
            {
                return 0;
            }
        }

        static TempWorkspace PackageGuiWorkspace()
        {
            TempWorkspace ws = new TempWorkspace("gui-run");
                string[] files = { "SuperSimpleAgentGUI.exe", "SuperSimpleAgentCLI.exe", "Newtonsoft.Json.dll", "Markdig.dll", "guardrules.json" };
            foreach (string f in files)
            {
                string src = ToolClient.ProductExe(f);
                if (!File.Exists(src) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new TestFailureException("Missing packaged file: " + src);
                if (File.Exists(src))
                    File.Copy(src, Path.Combine(ws.Path, f), true);
            }
            return ws;
        }

        /// <summary>Minimal System One decision endpoint: always answers CONFIRM 0.30.</summary>
        private sealed class FakeJevServer : IDisposable
        {
            private readonly System.Net.HttpListener _listener;
            private readonly Thread _thread;
            private volatile bool _running;
            private int _requestCount;

            public string BaseUrl { get; private set; }
            public int RequestCount { get { return _requestCount; } }

            public FakeJevServer()
            {
                string url;
                _listener = TestHttpListener.StartLoopback(out url);
                BaseUrl = url;
                _running = true;
                _thread = new Thread(ListenLoop) { IsBackground = true };
                _thread.Start();
            }

            private void ListenLoop()
            {
                byte[] bytes = Encoding.UTF8.GetBytes(
                    "{\"answers\":{\"gate\":{\"choice\":\"confirm\",\"confidence\":0.30}}}");
                while (_running)
                {
                    System.Net.HttpListenerContext context;
                    try { context = _listener.GetContext(); }
                    catch
                    {
                        // A transient listener error must not silently kill the
                        // fake gate for the rest of the test, nor spin the CPU.
                        if (!_running)
                            return;
                        Thread.Sleep(50);
                        continue;
                    }
                    Interlocked.Increment(ref _requestCount);
                    try
                    {
                        using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                            reader.ReadToEnd();
                        context.Response.ContentType = "application/json";
                        context.Response.ContentLength64 = bytes.Length;
                        context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                        context.Response.Close();
                    }
                    catch { }
                }
            }

            public void Dispose()
            {
                _running = false;
                try { _listener.Stop(); } catch { }
                try { _listener.Close(); } catch { }
                if (_thread != null && _thread.IsAlive)
                    _thread.Join(2000);
            }
        }

        /// <summary>
        /// Approval prompts only exist for enabled tools, so give the GUI a real
        /// ShellTools package and enable run_shell_command in its INI.
        /// </summary>
        static void PackageShellToolsForApproval(TempWorkspace ws)
        {
            string srcDir = Path.GetFullPath(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "..", "..", "Tools", "ShellTools", "bin", "Release"));
            string exe = Path.Combine(srcDir, "ShellTools.exe");
            if (!File.Exists(exe))
                throw new TestFailureException("ShellTools.exe not built: " + exe);

            string destDir = Path.Combine(ws.Path, "tools");
            Directory.CreateDirectory(destDir);
            string[] files = { "ShellTools.exe", "ShellTools.json", "Newtonsoft.Json.dll", "Ude.dll" };
            foreach (string file in files)
            {
                string src = Path.Combine(srcDir, file);
                if (!File.Exists(src))
                    throw new TestFailureException("missing packaged tool file: " + src);
                File.Copy(src, Path.Combine(destDir, file), true);
            }
            File.AppendAllText(Path.Combine(ws.Path, "LLMSettings.ini"),
                "\r\n[Tools]\r\ntools=run_shell_command\r\n");
        }

        static void WriteGuiIni(string dir, string llmServer)
        {
            string path = Path.Combine(dir, "LLMSettings.ini");
            SettingsIniWriter.WriteInitialConfig(
                path,
                "test-key",
                llmServer,
                "test-model",
                "You are a test assistant.",
                8192);
        }

        /// <summary>
        /// A session file shaped like the CLI's: one user turn carrying
        /// <paramref name="content"/> plus whatever extra fields the caller needs.
        /// </summary>
        static string SessionJson(string content, string extraFields)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("{\"Version\":1,\"SavedAtUtc\":\"2026-01-01T00:00:00Z\",\"Messages\":[");
            sb.Append("{\"Role\":\"user\",\"Content\":\"" + JsonText(content) + "\"");
            if (extraFields.Length > 0)
                sb.Append(',').Append(extraFields);
            sb.Append('}');
            sb.Append("]}");
            return sb.ToString();
        }

        // True when a list box entry contains the given text.
        static bool CategoryExists(List<string> categories, string needle)
        {
            foreach (string category in categories)
            {
                if ((category ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        // True when any automation element name contains the given text.
        static bool NameExists(List<string> names, string needle)
        {
            foreach (string name in names)
            {
                if ((name ?? "").IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        // The suite runs from Tests-Build\<Suite>\, so the README is a couple of
        // levels up. Walking up beats hardcoding a depth: a run from a different
        // output folder should not turn a documentation gap into a crash.
        static string ReadRepoFile(string name)
        {
            DirectoryInfo dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, name);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate);
                }

                dir = dir.Parent;
            }

            throw new FileNotFoundException("not found above " + name, name);
        }

        // The last part of the window text: enough to tell a truncated reply from
        // an error message from a missing request, which is what a failing wait
        // otherwise cannot say.
        static string Tail(string text)
        {
            if (text == null)
                return "<null>";
            string flat = text.Replace("\r\n", " ").Replace("\n", " ").Replace("\r", " ");
            return flat.Length <= 400 ? flat : flat.Substring(flat.Length - 400);
        }

        static string JsonText(string text)
        {
            return text
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r\n", "\\n")
                .Replace("\r", "\\n")
                .Replace("\n", "\\n");
        }
    }
}
