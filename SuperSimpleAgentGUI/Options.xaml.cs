using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace SuperSimpleAgentGUI
{
    public partial class Options : Window, INotifyPropertyChanged
    {
        private string _serverUrl;
        private string _chatPath;
        private string _apiKey;
        private string _model;
        private string _sysPrompt;
        private int _contextWindowSize;
        private bool _workspaceEnabled;
        private string _workspacePath;
        private int _workspaceMaxKb;
        private string _memoriesDirectoryOverride;
        private string _skillsDirectoryOverride;
        private bool _repetitionGuardEnabled;
        private int _streamStallTimeout;
        private int _responseTimeout;
        private int _maxConsecutiveFailedToolCalls = 10;
        private string _assistantName;
        private string _thinkingDisplayModeText = "Collapsed";
        private string _toolCallDisplayModeText = "Collapsed";
        private string _toolOutputDisplayModeText = "Shown";
        private bool _markdownParsing;
        private string _codeFontFamily;
        private string _customFontFamily;
        private int _chatFontSize;

        // RAG
        private bool _ragEnabled;
        private string _ragKnowledgePath;
        private int _ragMaxResults;
        private int _indexChunkLines;
        private int _indexChunkOverlap;
        private int _ragMaxSnippetLength;
        private string _ragRetrieveMode;
        private string _ragAllowedExtensions;
        private string _embeddingsEndpoint;
        private string _embeddingsModel;
        private string _embeddingsApiKey;

        // Jev decision gate (keys stay in the [Tools] INI section)
        private string _jevBaseURL;
        private string _jevModel;
        private bool _jevConfidenceVisible;
        private string _jevApiKey;
        private bool _jevScreenAsk;
        private bool _jevScreenConfig;
        private bool _jevScreenAuto;
        private int _jevRetryLimit = 3;
        // Exec auto-reviewer (keys stay in the [Tools] INI section)
        private bool _autoReviewEnabled;
        private readonly ProcessHandler _processHandler;
        /// <summary>Theme currently persisted in colors.ini; restored if the dialog is cancelled.</summary>
        private string _savedTheme;

        public event PropertyChangedEventHandler PropertyChanged;

        private readonly List<string> _availableTools;
        private readonly List<string> _systemFonts;
        private static readonly List<string> DisplayModeOptionList =
            new List<string> { "Shown", "Collapsed", "Hidden" };

        // Dynamic tool options loaded from manifests
        private List<ToolOptionDefinition> _toolOptions;
        private readonly Dictionary<string, FrameworkElement> _toolOptionControls = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        private List<ScrollViewer> _toolGroupPages = new List<ScrollViewer>();

        // Per-tool timeout controls (keyed by tool name)
        private readonly Dictionary<string, TextBox> _toolTimeoutControls = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        private ConfigHandler _timeoutConfig;
        private FrameworkElement _timeoutLabel;
        private FrameworkElement _timeoutGrid;

        private readonly string _toolsDir;

        public List<string> AvailableTools
        {
            get { return _availableTools; }
        }

        public List<string> SystemFonts
        {
            get { return _systemFonts; }
        }

        public string ServerURL
        {
            get { return _serverUrl; }
            set { _serverUrl = value; OnPropertyChanged(nameof(ServerURL)); }
        }

        /// <summary>
        /// Explicit chat-completions path from the chatpath key. Empty means the CLI
        /// detects it from the server URL, which is what almost every provider needs.
        /// </summary>
        public string ChatPath
        {
            get { return _chatPath; }
            set { _chatPath = value; OnPropertyChanged(nameof(ChatPath)); }
        }

        public string ApiKey
        {
            get { return _apiKey; }
            set { _apiKey = value; OnPropertyChanged(nameof(ApiKey)); }
        }

        public string Model
        {
            get { return _model; }
            set { _model = value; OnPropertyChanged(nameof(Model)); }
        }

        public string SysPrompt
        {
            get { return _sysPrompt; }
            set { _sysPrompt = value; OnPropertyChanged(nameof(SysPrompt)); }
        }

        public int ContextWindowSize
        {
            get { return _contextWindowSize; }
            set { _contextWindowSize = value; OnPropertyChanged(nameof(ContextWindowSize)); }
        }

        public bool WorkspaceEnabled
        {
            get { return _workspaceEnabled; }
            set { _workspaceEnabled = value; OnPropertyChanged(nameof(WorkspaceEnabled)); }
        }

        public string WorkspacePath
        {
            get { return _workspacePath; }
            set { _workspacePath = value; OnPropertyChanged(nameof(WorkspacePath)); }
        }

        public int WorkspaceMaxKb
        {
            get { return _workspaceMaxKb; }
            set
            {
                _workspaceMaxKb = value < 1 ? Workspace.DefaultMaxKb : value;
                OnPropertyChanged(nameof(WorkspaceMaxKb));
            }
        }

        /// <summary>
        /// Optional memories folder. Empty means "automatic": workspace\.ssa\memories
        /// when a workspace owns state, otherwise the tool's own memories folder.
        /// </summary>
        public string MemoriesDirectoryOverride
        {
            get { return _memoriesDirectoryOverride ?? string.Empty; }
            set { _memoriesDirectoryOverride = value; OnPropertyChanged(nameof(MemoriesDirectoryOverride)); }
        }

        /// <summary>Optional skills folder, same precedence as memories.</summary>
        public string SkillsDirectoryOverride
        {
            get { return _skillsDirectoryOverride ?? string.Empty; }
            set { _skillsDirectoryOverride = value; OnPropertyChanged(nameof(SkillsDirectoryOverride)); }
        }

        public bool RepetitionGuardEnabled
        {
            get { return _repetitionGuardEnabled; }
            set { _repetitionGuardEnabled = value; OnPropertyChanged(nameof(RepetitionGuardEnabled)); }
        }

        public int StreamStallTimeout
        {
            get { return _streamStallTimeout; }
            set { _streamStallTimeout = value; OnPropertyChanged(nameof(StreamStallTimeout)); }
        }

        public int ResponseTimeout
        {
            get { return _responseTimeout; }
            set { _responseTimeout = value; OnPropertyChanged(nameof(ResponseTimeout)); }
        }

        public int MaxConsecutiveFailedToolCalls
        {
            get { return _maxConsecutiveFailedToolCalls; }
            set
            {
                _maxConsecutiveFailedToolCalls = value < 0 ? 0 : value;
                OnPropertyChanged(nameof(MaxConsecutiveFailedToolCalls));
            }
        }

        public string AssistantName
        {
            get { return _assistantName; }
            set { _assistantName = value; OnPropertyChanged(nameof(AssistantName)); }
        }

        public List<string> DisplayModeOptions
        {
            get { return DisplayModeOptionList; }
        }

        public string ThinkingDisplayModeText
        {
            get { return _thinkingDisplayModeText; }
            set { _thinkingDisplayModeText = value; OnPropertyChanged(nameof(ThinkingDisplayModeText)); }
        }

        public string ToolCallDisplayModeText
        {
            get { return _toolCallDisplayModeText; }
            set { _toolCallDisplayModeText = value; OnPropertyChanged(nameof(ToolCallDisplayModeText)); }
        }

        public string ToolOutputDisplayModeText
        {
            get { return _toolOutputDisplayModeText; }
            set { _toolOutputDisplayModeText = value; OnPropertyChanged(nameof(ToolOutputDisplayModeText)); }
        }

        public bool MarkdownParsing
        {
            get { return _markdownParsing; }
            set { _markdownParsing = value; OnPropertyChanged(nameof(MarkdownParsing)); }
        }

        public string CodeFontFamily
        {
            get { return _codeFontFamily; }
            set { _codeFontFamily = value; OnPropertyChanged(nameof(CodeFontFamily)); }
        }

        public string CustomFontFamily
        {
            get { return _customFontFamily; }
            set { _customFontFamily = value; OnPropertyChanged(nameof(CustomFontFamily)); }
        }

        public int ChatFontSize
        {
            get { return _chatFontSize; }
            set { _chatFontSize = value; OnPropertyChanged(nameof(ChatFontSize)); }
        }

        public bool RagEnabled
        {
            get { return _ragEnabled; }
            set { _ragEnabled = value; OnPropertyChanged(nameof(RagEnabled)); }
        }

        public string RagKnowledgePath
        {
            get { return _ragKnowledgePath; }
            set { _ragKnowledgePath = value; OnPropertyChanged(nameof(RagKnowledgePath)); }
        }

        public int RagMaxResults
        {
            get { return _ragMaxResults; }
            set { _ragMaxResults = value; OnPropertyChanged(nameof(RagMaxResults)); }
        }

        public int IndexChunkLines
        {
            get { return _indexChunkLines; }
            set { _indexChunkLines = value; OnPropertyChanged(nameof(IndexChunkLines)); }
        }

        public int IndexChunkOverlap
        {
            get { return _indexChunkOverlap; }
            set { _indexChunkOverlap = value; OnPropertyChanged(nameof(IndexChunkOverlap)); }
        }

        public int RagMaxSnippetLength
        {
            get { return _ragMaxSnippetLength; }
            set { _ragMaxSnippetLength = value; OnPropertyChanged(nameof(RagMaxSnippetLength)); }
        }

        public string RagRetrieveMode
        {
            get { return _ragRetrieveMode; }
            set { _ragRetrieveMode = value; OnPropertyChanged(nameof(RagRetrieveMode)); }
        }

        public string RagAllowedExtensions
        {
            get { return _ragAllowedExtensions; }
            set { _ragAllowedExtensions = value; OnPropertyChanged(nameof(RagAllowedExtensions)); }
        }

        public string EmbeddingsEndpoint
        {
            get { return _embeddingsEndpoint; }
            set { _embeddingsEndpoint = value; OnPropertyChanged(nameof(EmbeddingsEndpoint)); }
        }

        public string EmbeddingsModel
        {
            get { return _embeddingsModel; }
            set { _embeddingsModel = value; OnPropertyChanged(nameof(EmbeddingsModel)); }
        }

        public string EmbeddingsApiKey
        {
            get { return _embeddingsApiKey; }
            set { _embeddingsApiKey = value; OnPropertyChanged(nameof(EmbeddingsApiKey)); }
        }

        public string JevBaseURL
        {
            get { return _jevBaseURL; }
            set { _jevBaseURL = value; OnPropertyChanged(nameof(JevBaseURL)); }
        }

        public string JevModel
        {
            get { return _jevModel; }
            set { _jevModel = value; OnPropertyChanged(nameof(JevModel)); }
        }

        public bool JevConfidenceVisible
        {
            get { return _jevConfidenceVisible; }
            set { _jevConfidenceVisible = value; OnPropertyChanged(nameof(JevConfidenceVisible)); }
        }

        public string JevApiKey
        {
            get { return _jevApiKey; }
            set { _jevApiKey = value; OnPropertyChanged(nameof(JevApiKey)); }
        }

        /// <summary>Consult the Jev gate in ask mode (default on).</summary>
        public bool JevScreenAsk
        {
            get { return _jevScreenAsk; }
            set { _jevScreenAsk = value; OnPropertyChanged(nameof(JevScreenAsk)); }
        }

        /// <summary>Consult the Jev gate in config mode (default on).</summary>
        public bool JevScreenConfig
        {
            get { return _jevScreenConfig; }
            set { _jevScreenConfig = value; OnPropertyChanged(nameof(JevScreenConfig)); }
        }

        /// <summary>Consult the Jev gate in auto mode (default on).</summary>
        public bool JevScreenAuto
        {
            get { return _jevScreenAuto; }
            set { _jevScreenAuto = value; OnPropertyChanged(nameof(JevScreenAuto)); }
        }

        /// <summary>
        /// How many times auto mode may hand a gate-declined call back to the
        /// model before the human is asked (0 = ask at once).
        /// </summary>
        public int JevRetryLimit
        {
            get { return _jevRetryLimit; }
            set
            {
                _jevRetryLimit = value < 0 ? 0 : value;
                OnPropertyChanged(nameof(JevRetryLimit));
            }
        }

        /// <summary>
        /// Exec auto-reviewer in auto mode: the main model judges shell
        /// commands in the context of the user's goal (default off for
        /// existing installs; new installs write autoreviewenabled=1).
        /// </summary>
        public bool AutoReviewEnabled
        {
            get { return _autoReviewEnabled; }
            set { _autoReviewEnabled = value; OnPropertyChanged(nameof(AutoReviewEnabled)); }
        }

        public Options(ProcessHandler processHandler)
        {
            _processHandler = processHandler;
            _savedTheme = ColorHelper.GetTheme(App.ColorsFileName);
            InitializeComponent();
            DataContext = this;

            _toolsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tools");

            // Discover available tools from manifests in the tools/ directory
            _availableTools = LoadAvailableToolsFromManifests();

            // Discover tool options from manifests
            _toolOptions = ToolOptionsRegistry.LoadOptionsFromDirectory(_toolsDir);

            // Load system fonts
            _systemFonts = Fonts.SystemFontFamilies
                .Select(f => f.Source)
                .OrderBy(f => f)
                .ToList();
            _systemFonts.Insert(0, "Default");

            // MCP tools join _availableTools before Window_Loaded builds the
            // tool-timeout section, so cached MCP tools get timeout rows.
            LoadMcp();
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            // Only report success when the settings actually saved: closing
            // on a failed save would discard every edit silently.
            if (!SaveCurrentSettings())
                return;

            DialogResult = true;
            Close();
        }


        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void ChooseColorsButton_Click(object sender, RoutedEventArgs e)
        {
            var colorsForm = new ColorsForm
            {
                Owner = this
            };
            colorsForm.ShowDialog();
        }

        private void ModelListButton_Click(object sender, RoutedEventArgs e)
        {
            string baseUrl = ServerURL != null ? ServerURL.Trim() : string.Empty;
            string picked = ModelChooserDialog.Pick(
                this,
                baseUrl,
                ApiKeyPasswordBox.Password,
                Model,
                "Enter an LLM server URL before listing models.");
            if (picked != null)
                Model = picked;
        }

        private void EmbeddingsModelListButton_Click(object sender, RoutedEventArgs e)
        {
            string baseUrl = EmbeddingsEndpoint;
            if (string.IsNullOrEmpty(baseUrl))
                baseUrl = ServerURL;
            if (baseUrl != null)
                baseUrl = baseUrl.Trim();

            string apiKey = EmbeddingsApiKeyPasswordBox.Password;
            if (string.IsNullOrEmpty(apiKey))
                apiKey = ApiKeyPasswordBox.Password;

            string picked = ModelChooserDialog.Pick(
                this,
                baseUrl,
                apiKey,
                EmbeddingsModel,
                "Enter an embeddings endpoint (or configure an LLM server) before listing models.");
            if (picked != null)
                EmbeddingsModel = picked;
        }

        private void CategoryListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AppearancePage == null) return;

            AppearancePage.Visibility = Visibility.Collapsed;
            SystemPage.Visibility = Visibility.Collapsed;
            ToolsPage.Visibility = Visibility.Collapsed;
            if (McpPage != null)
                McpPage.Visibility = Visibility.Collapsed;
            if (RagPage != null)
                RagPage.Visibility = Visibility.Collapsed;
            if (WorkspacePage != null)
                WorkspacePage.Visibility = Visibility.Collapsed;
            foreach (var page in _toolGroupPages)
                page.Visibility = Visibility.Collapsed;

            switch (CategoryListBox.SelectedIndex)
            {
                case 0: AppearancePage.Visibility = Visibility.Visible; break;
                case 1:
                    if (RagPage != null)
                        RagPage.Visibility = Visibility.Visible;
                    break;
                case 2: SystemPage.Visibility = Visibility.Visible; break;
                case 3:
                    if (WorkspacePage != null)
                    {
                        WorkspacePage.Visibility = Visibility.Visible;
                        RefreshWorkspaceStatus();
                    }
                    break;
                case 4: ToolsPage.Visibility = Visibility.Visible; break;
                case 5:
                    if (McpPage != null)
                        McpPage.Visibility = Visibility.Visible;
                    break;
                default:
                    int toolIdx = CategoryListBox.SelectedIndex - 6;
                    if (toolIdx >= 0 && toolIdx < _toolGroupPages.Count)
                        _toolGroupPages[toolIdx].Visibility = Visibility.Visible;
                    break;
            }
        }

        /// <summary>
        /// Renders the effective workspace (root, loaded instruction files and
        /// their sizes, state folder) exactly as the CLI resolves it, using the
        /// same Shared/Workspace code.
        /// </summary>
        private void RefreshWorkspaceStatus()
        {
            if (WorkspaceStatusText == null)
                return;

            string ensureError;
            bool ensured = Workspace.EnsureStateFolders(out ensureError);
            string status = Workspace.Describe();
            if (!ensured && !string.IsNullOrEmpty(ensureError))
                status += Environment.NewLine + "Could not create state folders: " + ensureError;
            WorkspaceStatusText.Text = status;

            bool redirected = !string.IsNullOrEmpty(Workspace.StateRoot());
            string rootLabel = redirected ? "workspace .ssa" : "beside the EXE";

            if (StateFoldersText != null)
            {
                StateFoldersText.Text =
                    "sessions: " + ResolvedStateFolder("sessions", "") + Environment.NewLine +
                    "memories: " + ResolvedStateFolder("memories", MemoriesDirectoryOverride) + Environment.NewLine +
                    "skills: " + ResolvedStateFolder("skills", SkillsDirectoryOverride) + Environment.NewLine +
                    "plans: " + ResolvedStateFolder("plans", "") + Environment.NewLine +
                    "knowledge: " + ResolvedStateFolder("knowledge", RagKnowledgePath) + Environment.NewLine +
                    "rag-index: " + ResolvedStateFolder("rag-index", "") + Environment.NewLine +
                    "(" + rootLabel + ")";
            }

            if (MemoriesEffectiveText != null)
            {
                string kind = redirected ? "workspace .ssa" : "tool folder beside the EXE";
                MemoriesEffectiveText.Text = EffectiveLine(
                    MemoriesDirectoryOverride, DefaultStateFolder("memories"), kind);
            }
            if (SkillsEffectiveText != null)
            {
                string kind = redirected ? "workspace .ssa" : "tool folder beside the EXE";
                SkillsEffectiveText.Text = EffectiveLine(
                    SkillsDirectoryOverride, DefaultStateFolder("skills"), kind);
            }
        }

        /// <summary>
        /// The folder a state store actually uses: an explicit override wins over the
        /// workspace default, which in turn wins over the beside-the-EXE location.
        /// </summary>
        private static string ResolvedStateFolder(string name, string overrideValue)
        {
            string trimmed = NormalizeOptionalPath(overrideValue);
            return trimmed.Length > 0 ? trimmed : DefaultStateFolder(name);
        }

        private static string DefaultStateFolder(string name)
        {
            string stateRoot = Workspace.StateRoot();
            if (!string.IsNullOrEmpty(stateRoot))
                return Path.Combine(stateRoot, name);

            string installDir = AppDomain.CurrentDomain.BaseDirectory;
            if (string.Equals(name, "memories", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(installDir, "tools", "MemoryTools", "memories");
            if (string.Equals(name, "skills", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(installDir, "tools", "SkillTools", "skills");
            if (string.Equals(name, "rag-index", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(installDir, "rag-index");
            return Path.Combine(installDir, name);
        }

        private static string EffectiveLine(string overrideValue, string fallback, string kind)
        {
            string trimmed = NormalizeOptionalPath(overrideValue);
            if (trimmed.Length > 0)
                return "Effective: " + trimmed + " (override; default " + fallback + ")";
            return "Effective: " + fallback + " (" + kind + ")";
        }

        private static string NormalizeOptionalPath(string value)
        {
            if (value == null)
                return string.Empty;
            return value.Trim().Trim('"');
        }

        private static bool IsWorkspaceOverrideOption(string name)
        {
            return string.Equals(name, "memoriesdirectory", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "skillsdirectory", StringComparison.OrdinalIgnoreCase);
        }

        private void BrowseWorkspaceButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Select the workspace folder";
                    dialog.ShowNewFolderButton = true;
                    string current = (WorkspacePathTextBox.Text ?? string.Empty).Trim();
                    if (current.Length > 0 && System.IO.Directory.Exists(current))
                        dialog.SelectedPath = current;
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        WorkspacePathTextBox.Text = dialog.SelectedPath;
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the folder picker: " + ex.Message,
                    "Workspace", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void MemoriesDirectoryOverrideTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshWorkspaceStatus();
        }

        private void SkillsDirectoryOverrideTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            RefreshWorkspaceStatus();
        }

        private void BrowseMemoriesOverrideButton_Click(object sender, RoutedEventArgs e)
        {
            BrowseOverrideFolder(MemoriesDirectoryOverrideTextBox, value => MemoriesDirectoryOverride = value);
        }

        private void ClearMemoriesOverrideButton_Click(object sender, RoutedEventArgs e)
        {
            MemoriesDirectoryOverride = string.Empty;
            RefreshWorkspaceStatus();
        }

        private void BrowseSkillsOverrideButton_Click(object sender, RoutedEventArgs e)
        {
            BrowseOverrideFolder(SkillsDirectoryOverrideTextBox, value => SkillsDirectoryOverride = value);
        }

        private void ClearSkillsOverrideButton_Click(object sender, RoutedEventArgs e)
        {
            SkillsDirectoryOverride = string.Empty;
            RefreshWorkspaceStatus();
        }

        private void OpenStateFolderButton_Click(object sender, RoutedEventArgs e)
        {
            string root = Workspace.StateRoot();
            if (string.IsNullOrEmpty(root))
            {
                MessageBox.Show(this, "No workspace is configured.", "Workspace",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            try
            {
                Workspace.EnsureStateFoldersBestEffort();
                System.Diagnostics.Process.Start("explorer.exe", "\"" + root + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the state folder: " + ex.Message,
                    "Workspace", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BrowseOverrideFolder(TextBox target, Action<string> assign)
        {
            try
            {
                using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dialog.Description = "Select a folder";
                    dialog.ShowNewFolderButton = true;
                    string current = NormalizeOptionalPath(target.Text);
                    if (current.Length > 0 && Directory.Exists(current))
                        dialog.SelectedPath = current;
                    if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                        assign(dialog.SelectedPath);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not open the folder picker: " + ex.Message,
                    "Workspace", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            FontHandler.ApplyFontToWindow(this);

            foreach (string themeKey in ColorHelper.ThemeOrder)
                ThemeComboBox.Items.Add(ColorHelper.GetThemeDisplayName(themeKey));

            var config = App.Config;
            LoadSettings(config);
            LoadToolSelections(config);
            BuildToolOptionsUI(config);
            BuildToolTimeoutsUI(config);
            MakeDigitsOnly(MaxConsecutiveFailedToolCallsTextBox);
            MakeDigitsOnly(JevRetryLimitTextBox);
            RefreshPresetCombo(null);
            RefreshWorkspaceStatus();

            IndexingStatusHub.Updated += RefreshIndexingStatusUi;
            RefreshIndexingStatusUi();
                Closed += Options_Closed;
            }

        /// <summary>
        /// Allows digits only: typed characters are filtered and a paste with
        /// anything else in it is cancelled.
        /// </summary>
        private static void MakeDigitsOnly(TextBox box)
        {
            box.PreviewTextInput += (s, e) => { e.Handled = !e.Text.All(char.IsDigit); };
            DataObject.AddPastingHandler(box, (s, e) =>
            {
                if (e.DataObject.GetDataPresent(DataFormats.Text))
                {
                    string text = (string)e.DataObject.GetData(DataFormats.Text);
                    if (!text.All(char.IsDigit)) e.CancelCommand();
                }
                else e.CancelCommand();
            });
        }

        /// <summary>
        /// Repopulates the preset list from disk. Pass a name to select it afterwards.
        /// The name box is a separate input and is left alone here.
        /// </summary>
        private void RefreshPresetCombo(string selectName)
        {
            List<string> names = PresetStore.Load(PresetStore.DefaultPath)
                .Select(preset => preset.Name).ToList();
            PresetComboBox.ItemsSource = names;
            PresetComboBox.SelectedItem =
                (string.IsNullOrEmpty(selectName) || !names.Contains(selectName)) ? null : selectName;
        }

        private void PresetLoadButton_Click(object sender, RoutedEventArgs e)
        {
            string selected = PresetComboBox.SelectedItem as string;
            if (string.IsNullOrEmpty(selected))
            {
                MessageBox.Show(this, "Select a preset to load.", "Presets", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            List<LlmPreset> presets = PresetStore.Load(PresetStore.DefaultPath);
            int index = presets.FindIndex(p => string.Equals(p.Name, selected, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                MessageBox.Show(this, "That preset no longer exists.", "Presets", MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshPresetCombo(null);
                return;
            }

            ApplyPreset(presets[index]);
        }

        /// <summary>
        /// Copies the preset into the System and RAG sections and applies it. sysprompt,
        /// tools, appearance and the RAG index are left exactly as they are: they are
        /// the user's, not the model's.
        /// </summary>
        private void ApplyPreset(LlmPreset preset)
        {
            ServerURL = preset.ServerUrl;
            ChatPath = preset.ChatPath;
            Model = preset.Model;
            ContextWindowSize = preset.ContextWindowSize;
            EmbeddingsEndpoint = preset.EmbeddingsEndpoint;
            EmbeddingsModel = preset.EmbeddingsModel;

            // The password boxes are not bound and SaveCurrentSettings reads them,
            // so they have to be filled before saving.
            ApiKeyPasswordBox.Password = preset.ApiKey;
            EmbeddingsApiKeyPasswordBox.Password = preset.EmbeddingsApiKey;

            if (!SaveCurrentSettings())
                return;
            App.LoadSettings();

            if (_processHandler != null && _processHandler.IsProcessRunning)
                _processHandler.SendReload();
        }

        private void PresetSaveButton_Click(object sender, RoutedEventArgs e)
        {
            string name = (PresetNameTextBox.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                MessageBox.Show(this, "Type a name for the preset in the \"Save current settings as\" box first.", "Presets", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            List<LlmPreset> presets = PresetStore.Load(PresetStore.DefaultPath);
            int existingIndex = presets.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                MessageBoxResult confirm = MessageBox.Show(
                    this, "Overwrite the preset '" + name + "'?", "Presets", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != MessageBoxResult.Yes)
                    return;
            }

            // Snapshot what is on screen, not what was last saved.
            ApiKey = ApiKeyPasswordBox.Password;
            EmbeddingsApiKey = EmbeddingsApiKeyPasswordBox.Password;

            var preset = new LlmPreset
            {
                Name = name,
                ServerUrl = ServerURL ?? string.Empty,
                ApiKey = ApiKey,
                ChatPath = ChatPath ?? string.Empty,
                Model = Model ?? string.Empty,
                ContextWindowSize = ContextWindowSize,
                EmbeddingsEndpoint = EmbeddingsEndpoint ?? string.Empty,
                EmbeddingsApiKey = EmbeddingsApiKey,
                EmbeddingsModel = EmbeddingsModel ?? string.Empty,
            };

            if (existingIndex >= 0)
                presets[existingIndex] = preset;
            else
                presets.Add(preset);

            PresetStore.Save(PresetStore.DefaultPath, presets);
            PresetNameTextBox.Text = string.Empty;
            RefreshPresetCombo(name);
        }

        private void PresetDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            string selected = PresetComboBox.SelectedItem as string;
            if (string.IsNullOrEmpty(selected))
            {
                MessageBox.Show(this, "Select a preset to delete.", "Presets", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            MessageBoxResult confirm = MessageBox.Show(
                this, "Delete the preset '" + selected + "'?", "Presets", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
                return;

            PresetStore.Delete(PresetStore.DefaultPath, selected);
            RefreshPresetCombo(null);
        }


        private void LoadSettings(ConfigHandler config)
        {
            ServerURL = config.GetConfigValue("llmserver");
            ChatPath = config.GetConfigValue(EndpointUrl.ChatPathKey);
            ApiKey = config.GetConfigValue("apikey");
            Model = config.GetConfigValue("model");
            SysPrompt = ConfigHandler.DecodeStoredPrompt(config.GetConfigValue("sysprompt"));
            ContextWindowSize = config.GetConfigInt("contextWindowSize", 0);
            // Same keys and same defaults as the CLI reads in Shared/Workspace.cs,
            // so the page cannot show one state while the CLI runs with another.
            WorkspaceEnabled = config.GetConfigInt(Workspace.EnabledKey, 1) != 0;
            WorkspacePath = config.GetConfigValue(Workspace.PathKey);
            WorkspaceMaxKb = config.GetConfigInt(Workspace.MaxKbKey, Workspace.DefaultMaxKb);
            if (WorkspaceMaxKb < 1)
                WorkspaceMaxKb = Workspace.DefaultMaxKb;
            // Overrides keep their old INI keys so existing configs still work; the
            // fields just moved from the per-tool pages to Workspace.
            MemoriesDirectoryOverride = NormalizeOptionalPath(config.GetConfigValue("memoriesdirectory"));
            SkillsDirectoryOverride = NormalizeOptionalPath(config.GetConfigValue("skillsdirectory"));
            // Same key and same default as the CLI reads in LLMClient, so the box
            // cannot show one state while the tool runs with another.
            RepetitionGuardEnabled = config.GetConfigInt("repetitionguard", 0) != 0;
            // Same keys and same defaults as the CLI reads in LLMClient, so the boxes
            // cannot show one value while the tool runs with another.
            StreamStallTimeout = config.GetConfigInt("streamstalltimeout", 120);
            ResponseTimeout = config.GetConfigInt("requesttimeout", 300);
            MaxConsecutiveFailedToolCalls = config.GetConfigInt("maxconsecutivefailedtoolcalls", 10);
            AssistantName = config.GetConfigValue("assistantname");
            if (string.IsNullOrWhiteSpace(AssistantName))
                AssistantName = AppConstants.DefaultAssistantName;
            ThinkingDisplayModeText = config.GetChatBlockDisplayMode("thinkingdisplay", ChatBlockDisplayMode.Collapsed).ToString();
            ToolCallDisplayModeText = config.GetChatBlockDisplayMode("toolcalldisplay", ChatBlockDisplayMode.Collapsed).ToString();
            ToolOutputDisplayModeText = config.GetChatBlockDisplayMode("tooloutputdisplay", ChatBlockDisplayMode.Shown).ToString();
            MarkdownParsing = config.GetConfigBool("markdownparsing", true);
            ThemeComboBox.SelectedIndex = Math.Max(0, Array.IndexOf(ColorHelper.ThemeOrder, ColorHelper.GetTheme(App.ColorsFileName)));
            CodeFontFamily = config.GetConfigValue("codeblockfontfamily");
            CustomFontFamily = config.GetConfigValue("customfontfamily");
            ChatFontSize = config.GetConfigInt("fontsize", AppConstants.DefaultChatFontSize);

            RagEnabled = config.GetConfigBool("ragEnabled", false);
            RagKnowledgePath = config.GetConfigValue("ragKnowledgePath");
            RagMaxResults = config.GetConfigInt("ragMaxResults", 5);
            IndexChunkLines = config.GetConfigInt("indexChunkLines", 60);
            IndexChunkOverlap = config.GetConfigInt("indexChunkOverlap", 10);
            RagMaxSnippetLength = config.GetConfigInt("ragMaxSnippetLength", 2000);
            RagRetrieveMode = config.GetConfigValue("ragRetrieveMode", "newchat");
            string allowedExt = config.GetConfigValue("ragAllowedExtensions");
            RagAllowedExtensions = string.IsNullOrEmpty(allowedExt)
                ? AppConstants.DefaultRagAllowedExtensions
                : allowedExt;
            EmbeddingsEndpoint = config.GetConfigValue("embeddingsEndpoint");
            EmbeddingsModel = config.GetConfigValue("embeddingsModel");
            EmbeddingsApiKey = config.GetConfigValue("embeddingsApiKey");
            JevBaseURL = config.GetConfigValue("jevbaseurl");
            JevModel = config.GetConfigValue("jevmodel");
            JevConfidenceVisible = config.GetConfigInt("showjevconfidence", 1) == 1;
            JevApiKey = config.GetConfigValue("jevapikey");
            JevScreenAsk = config.GetConfigBool("jevscreenask", true);
            JevScreenConfig = config.GetConfigBool("jevscreenconfig", true);
            JevScreenAuto = config.GetConfigBool("jevscreenauto", true);
            JevRetryLimit = config.GetConfigInt("jevretrylimit", 3);
            AutoReviewEnabled = config.GetConfigBool("autoreviewenabled", false);

            ApiKeyPasswordBox.Password = ApiKey;
            EmbeddingsApiKeyPasswordBox.Password = EmbeddingsApiKey;
            JevApiKeyPasswordBox.Password = JevApiKey;
            RagRetrieveModeComboBox.SelectedIndex =
                string.Equals(RagRetrieveMode, "everyturn", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        }

        private void LoadToolSelections(ConfigHandler config)
        {
            ApplyToolSelectionToListBox(ToolsListBox, config.GetConfigList("tools"));
            ApplyToolSelectionToListBox(
                ToolsRequiringApprovalListBox,
                config.GetConfigList("toolsrequiringapproval", AppConstants.DefaultToolsRequiringApproval));
        }

        private void Options_Closed(object sender, EventArgs e)
        {
            // Stop an in-flight OAuth sign-in: its listener and token save
            // must not outlive the dialog.
            if (signIn != null) signIn.Cancel();
            IndexingStatusHub.Updated -= RefreshIndexingStatusUi;

            // A theme previewed here was never persisted unless the dialog was
            // saved, so put the saved theme back on cancel / window close.
            if (DialogResult != true)
                ColorHelper.ApplyTheme(_savedTheme, IniFileHandler.LoadIni(App.ColorsFileName));
        }

        /// <summary>
        /// Repaints with the selected theme immediately, so the choice can be
        /// judged before saving.
        /// </summary>
        private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ColorHelper.ApplyTheme(SelectedTheme(), IniFileHandler.LoadIni(App.ColorsFileName));
        }

        private string SelectedTheme()
        {
            int idx = ThemeComboBox.SelectedIndex;
            return (idx >= 0 && idx < ColorHelper.ThemeOrder.Length)
                ? ColorHelper.ThemeOrder[idx]
                : ColorHelper.ThemeSystem;
        }

        private void RefreshIndexingStatusUi()
        {
            IndexingStatusSnapshot status = IndexingStatusHub.GetSnapshot();
            IndexingStatusBrief.Text = status.BriefText ?? "Index: (unknown)";
            IndexingStatusDetail.Text = status.DetailText ?? string.Empty;
            bool enabled = !status.IsBusy;
            BuildIndexButton.IsEnabled = enabled;
            ClearIndexButton.IsEnabled = enabled;
        }

        private void BuildIndexButton_Click(object sender, RoutedEventArgs e)
        {
            // Persist current Options so the CLI picks them up on /reload,
            // which also runs the RAG index check.
            if (!SaveCurrentSettings())
                return;
            App.LoadSettings();

            if (_processHandler != null && _processHandler.IsProcessRunning)
                _processHandler.SendReload();
            else
                MessageBox.Show(this, "Start a chat session first so the CLI can build the index.", "RAG", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private bool SaveCurrentSettings()
        {
            if (busy)
            {
                MessageBox.Show(this, "Wait for the MCP operation to finish before saving.", "MCP",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            ApiKey = ApiKeyPasswordBox.Password;
            EmbeddingsApiKey = EmbeddingsApiKeyPasswordBox.Password;
            JevApiKey = JevApiKeyPasswordBox.Password;
            RagRetrieveMode = RagRetrieveModeComboBox.SelectedIndex == 1 ? "everyturn" : "newchat";
            // Bound fields may still hold a trailing quote or spaces typed by hand.
            MemoriesDirectoryOverride = NormalizeOptionalPath(MemoriesDirectoryOverride);
            SkillsDirectoryOverride = NormalizeOptionalPath(SkillsDirectoryOverride);
            SaveThemeSelection();
            try
            {
                SaveMcp();
            }
            catch (Exception ex)
            {
                // An invalid server (duplicate name, bad URL, ...) must not
                // crash the dialog or lose the rest of the settings.
                MessageBox.Show(this, "MCP settings were not saved: " + ex.Message, "MCP",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            SaveIni(App.ConfigFilePath);
            // Refresh only after both saves: StoreServer changed the server's
            // Identity, so refreshing earlier would drop the MCP tools from
            // _availableTools before GetToolSettings reads the selections.
            try { RefreshMcpRows(); } catch { }
            return true;
        }

        private void SaveThemeSelection()
        {
            string theme = SelectedTheme();
            ColorHelper.SaveTheme(theme, App.ColorsFileName);
            _savedTheme = theme;
        }

        private void ClearIndexButton_Click(object sender, RoutedEventArgs e)
        {
            if (_processHandler != null && _processHandler.IsProcessRunning)
                _processHandler.SendInput("/clearindex");
            else
                MessageBox.Show(this, "Start a chat session first so the CLI can clear the index.", "RAG", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private List<string> GetSelectedToolsFromListBox(System.Windows.Controls.ListBox listBox)
        {
            return listBox.SelectedItems
                .OfType<string>()
                .Select(ResolveToolId)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
        }

        /// <summary>
        /// Maps a display name to the id the CLI saves and times out on: MCP
        /// tools keep their "Server__tool" id via McpIds, everything else
        /// reduces to the bare tool name after the last '/'.
        /// </summary>
        private string ResolveToolId(string displayOrName)
        {
            string id;
            if (McpIds != null && McpIds.TryGetValue(displayOrName, out id))
                return id;
            return GetBareToolName(displayOrName);
        }

        /// <summary>
        /// List items are shown as "Package Name/tool_name"; config/CLI use bare tool names.
        /// </summary>
        private static string GetBareToolName(string displayOrName)
        {
            if (string.IsNullOrEmpty(displayOrName))
                return displayOrName;
            int slash = displayOrName.LastIndexOf('/');
            return slash >= 0 ? displayOrName.Substring(slash + 1) : displayOrName;
        }

        private void SaveIni(string path)
        {
            var sections = new List<KeyValuePair<string, List<string>>>
            {
                new KeyValuePair<string, List<string>>("Appearance", new List<string>
                {
                    "assistantname=" + AssistantName,
                    "codeblockfontfamily=" + CodeFontFamily,
                    "customfontfamily=" + CustomFontFamily,
                    "fontsize=" + ChatFontSize,
                    "markdownparsing=" + (MarkdownParsing ? "1" : "0"),
                    // historysidebar has no UI control yet; carry the current INI
                    // value through so saving Options does not silently reset it.
                    "historysidebar=" + App.Config.GetConfigInt("historysidebar", 1),
                    "thinkingdisplay=" + (ThinkingDisplayModeText ?? "Collapsed").ToLowerInvariant(),
                    "toolcalldisplay=" + (ToolCallDisplayModeText ?? "Collapsed").ToLowerInvariant(),
                    "tooloutputdisplay=" + (ToolOutputDisplayModeText ?? "Shown").ToLowerInvariant(),
                }),
                new KeyValuePair<string, List<string>>("RAG", new List<string>
                {
                    "ragenabled=" + (RagEnabled ? "1" : "0"),
                    // The past-chat RAG keys have no UI control yet; carry them
                    // through so saving Options does not silently disable it.
                    "historyragenabled=" + App.Config.GetConfigInt("historyragenabled", 0),
                    "historyragcount=" + App.Config.GetConfigInt("historyragcount", 3),
                    "historyragminscore=" + App.Config.GetConfigValue("historyragminscore", "0.35"),
                    "ragallowedextensions=" + RagExtensionList.FormatForStorage(RagAllowedExtensions),
                    "indexchunkoverlap=" + IndexChunkOverlap,
                    "indexchunklines=" + IndexChunkLines,
                    "embeddingsapikey=" + SecretProtector.Protect(EmbeddingsApiKey),
                    "embeddingsendpoint=" + (EmbeddingsEndpoint ?? string.Empty),
                    "embeddingsmodel=" + (EmbeddingsModel ?? string.Empty),
                    "ragknowledgepath=" + (RagKnowledgePath ?? string.Empty),
                    "ragmaxsnippetlength=" + RagMaxSnippetLength,
                    "ragmaxresults=" + RagMaxResults,
                    "ragretrievemode=" + (RagRetrieveMode ?? "newchat"),
                }),
                new KeyValuePair<string, List<string>>("System", SettingsIniWriter.GetSystemSettings(ApiKey, ServerURL, ChatPath, Model, SysPrompt, ContextWindowSize, RepetitionGuardEnabled, ResponseTimeout, StreamStallTimeout, CurrentApprovalMode())),
                new KeyValuePair<string, List<string>>("Workspace", SettingsIniWriter.GetWorkspaceSettings(WorkspaceEnabled, WorkspacePath, WorkspaceMaxKb)),
                new KeyValuePair<string, List<string>>("Tools", GetToolSettings()),
            };
            AddDynamicToolSettings(sections);
            SettingsIniWriter.WriteSections(path, sections);
        }

        /// <summary>
        /// The tool approval mode currently in force. The mode lives in the INI
        /// (the GUI button writes it there, the CLI reads it back on /reload),
        /// so saving Options must carry it over instead of dropping it.
        /// </summary>
        private string CurrentApprovalMode()
        {
            string mode = App.Config == null
                ? null
                : ToolApproval.NormalizeMode(App.Config.GetConfigValue("approvalmode"));
            return mode ?? AppConstants.DefaultApprovalMode;
        }

        private List<string> GetToolSettings()
        {
            // autoguardenabled has no UI control yet; carry the current INI
            // value through so saving Options does not silently reset it.
            var toolLines = new List<string>
            {
                "tools=" + string.Join(",", GetSelectedToolsFromListBox(ToolsListBox)),
                "toolsrequiringapproval=" + string.Join(",", GetSelectedToolsFromListBox(ToolsRequiringApprovalListBox)),
                // Workspace directory overrides are written here as well: the tools
                // manifests no longer render them, and IniFileHandler ignores sections,
                // so a tool's own option writer does not need to carry them.
                "memoriesdirectory=" + (MemoriesDirectoryOverride ?? string.Empty),
                "skillsdirectory=" + (SkillsDirectoryOverride ?? string.Empty),
                "maxconsecutivefailedtoolcalls=" + MaxConsecutiveFailedToolCalls,
                "autoguardenabled=" + App.Config.GetConfigInt("autoguardenabled", 1),
                // redactsecrets has no UI control yet; carry the current INI
                // value through so saving Options does not silently reset it.
                "redactsecrets=" + App.Config.GetConfigInt("redactsecrets", 1),
                // mcpmaxoutputlength has no UI control yet; carry the current
                // INI value through so saving Options does not silently reset it.
                "mcpmaxoutputlength=" + App.Config.GetConfigInt("mcpmaxoutputlength", 20000),
                // The Jev gate is edited on the System page, but its keys are
                // read by the CLI from the [Tools] section.
                "jevbaseurl=" + (JevBaseURL ?? string.Empty),
                "jevmodel=" + (JevModel ?? string.Empty),
                "jevapikey=" + SecretProtector.Protect(JevApiKey),
                "showjevconfidence=" + (JevConfidenceVisible ? "1" : "0"),
                "jevscreenask=" + (JevScreenAsk ? "1" : "0"),
                "jevscreenconfig=" + (JevScreenConfig ? "1" : "0"),
                "jevscreenauto=" + (JevScreenAuto ? "1" : "0"),
                "jevretrylimit=" + JevRetryLimit,
                // The exec auto-reviewer is edited on the System page, but
                // its keys are read by the CLI from the [Tools] section.
                // The remaining autoreview* keys have no UI control yet;
                // carry the current INI values through so saving Options
                // does not silently reset them.
                "autoreviewenabled=" + (AutoReviewEnabled ? "1" : "0"),
                "autoreviewtools=" + App.Config.GetConfigValue("autoreviewtools", "run_shell_command"),
                "autoreviewtimeoutms=" + App.Config.GetConfigInt("autoreviewtimeoutms", 30000),
                "autoreviewmaxdenials=" + App.Config.GetConfigInt("autoreviewmaxdenials", 3),
                "autoreviewmodel=" + App.Config.GetConfigValue("autoreviewmodel"),
            };

            foreach (var kvp in _toolTimeoutControls)
            {
                string val = kvp.Value.Text.Trim();
                int parsed;
                if (!string.IsNullOrEmpty(val) && int.TryParse(val, out parsed) && parsed > 0)
                    toolLines.Add("tooltimeout." + kvp.Key.ToLowerInvariant() + "=" + parsed);
            }
            return toolLines;
        }

        private void AddDynamicToolSettings(List<KeyValuePair<string, List<string>>> sections)
        {
            foreach (var group in GetToolOptionGroups())
            {
                var groupLines = new List<string>();
                foreach (var opt in group)
                {
                    // These moved to Options -> Workspace and are written directly in
                    // SaveIni; emitting them again here would duplicate the key.
                    if (IsWorkspaceOverrideOption(opt.Name))
                        continue;

                    string value = opt.Default;
                    if (opt.Hidden)
                    {
                        // A hidden option has no control; carry the stored value so
                        // saving cannot silently reset it.
                        string current = App.Config.GetConfigValue(opt.Name);
                        if (!string.IsNullOrEmpty(current))
                            value = current;
                    }
                    FrameworkElement control;
                    if (_toolOptionControls.TryGetValue(opt.Name, out control))
                    {
                        if (opt.Type == "bool" && control is CheckBox cb)
                            value = cb.IsChecked == true ? "1" : "0";
                        else if (control is TextBox tb)
                            value = tb.Text;
                    }
                    // Secret options (API keys) are DPAPI-protected on disk, like
                    // the System/RAG keys; the plaintext shown in the control is
                    // re-protected here. Protect is idempotent for already
                    // protected values.
                    if (SecretProtector.IsSecretKey(opt.Name))
                        value = SecretProtector.Protect(value);
                    groupLines.Add(opt.Name.ToLowerInvariant() + "=" + value);
                }
                sections.Add(new KeyValuePair<string, List<string>>(group.Key, groupLines));
            }
        }

        /// <summary>
        /// Builds per-tool-group pages: one ListBoxItem and one ScrollViewer page per group,
        /// added dynamically after the static Appearance/System/Tools entries.
        /// </summary>
        private void BuildToolOptionsUI(ConfigHandler config)
        {
            _toolOptionControls.Clear();
            _toolGroupPages.Clear();

            if (_toolOptions.Count == 0)
                return;

            foreach (var group in GetToolOptionGroups())
            {
                var visible = group.Where(o => !o.Hidden).ToList();
                if (visible.Count == 0)
                    continue;

                // Add category item to ListBox
                var listBoxItem = new ListBoxItem
                {
                    Content = group.Key
                };
                CategoryListBox.Items.Add(listBoxItem);

                // Build page
                var stackPanel = new StackPanel { Margin = new Thickness(8, 0, 8, 0) };

                var heading = new Label
                {
                    Content = group.Key,
                    FontWeight = FontWeights.Bold,
                    FontSize = 14
                };
                stackPanel.Children.Add(heading);

                var textOpts = visible.Where(o => o.Type != "bool").OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase).ToList();
                var boolOpts = visible.Where(o => o.Type == "bool").OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase).ToList();

                foreach (var opt in textOpts)
                {
                    string configValue = config.GetConfigValue(opt.Name);
                    string currentValue = string.IsNullOrEmpty(configValue) ? opt.Default : configValue;
                    var label = new Label { Content = opt.Label + ":" };
                    var textBox = new TextBox { Text = currentValue, Height = 23 };
                    stackPanel.Children.Add(label);
                    stackPanel.Children.Add(textBox);
                    _toolOptionControls[opt.Name] = textBox;
                }

                if (boolOpts.Count > 0)
                {
                    if (textOpts.Count > 0)
                        stackPanel.Children.Add(new Border { Height = 8 });

                    foreach (var opt in boolOpts)
                    {
                        string configValue = config.GetConfigValue(opt.Name);
                        string currentValue = string.IsNullOrEmpty(configValue) ? opt.Default : configValue;
                        var checkBox = new CheckBox
                        {
                            Content = opt.Label,
                            Margin = new Thickness(0, 4, 0, 0)
                        };
                        checkBox.IsChecked = currentValue == "1" || string.Equals(currentValue, "true", StringComparison.OrdinalIgnoreCase);
                        stackPanel.Children.Add(checkBox);
                        _toolOptionControls[opt.Name] = checkBox;
                    }
                }

                var scrollViewer = new ScrollViewer
                {
                    Margin = new Thickness(0, 0, 0, 10),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Visibility = Visibility.Collapsed,
                    Content = stackPanel
                };

                ContentGrid.Children.Add(scrollViewer);
                _toolGroupPages.Add(scrollViewer);
            }
        }

        /// <summary>
        /// Rebuilds the timeout section from the config, keeping values the
        /// user typed but has not saved yet. Called again whenever MCP
        /// discovery adds or removes tools.
        /// </summary>
        private void RebuildToolTimeouts()
        {
            if (_timeoutConfig != null) BuildToolTimeoutsUI(_timeoutConfig);
        }

        /// <summary>
        /// Adds a per-tool timeout section to the Tools page.
        /// Each known tool gets a label and a small TextBox for its timeout in seconds.
        /// Values are stored in config as tooltimeout.&lt;toolname&gt;.
        /// </summary>
        private void BuildToolTimeoutsUI(ConfigHandler config)
        {
            _timeoutConfig = config;

            // Preserve unsaved edits across the rebuild: a Test/Refresh on the
            // MCP page must not silently drop typed timeout values.
            var edits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _toolTimeoutControls)
                edits[pair.Key] = pair.Value.Text;
            _toolTimeoutControls.Clear();

            var stack = ToolsPage.Content as StackPanel;
            if (stack == null)
                return;
            if (_timeoutLabel != null) stack.Children.Remove(_timeoutLabel);
            if (_timeoutGrid != null) stack.Children.Remove(_timeoutGrid);

            if (_availableTools.Count == 0)
                return;

            var label = new Label
            {
                Content = "Tool Timeouts (seconds, 0 or blank = no timeout):",
                Margin = new Thickness(0, 8, 0, 0)
            };
            _timeoutLabel = label;
            stack.Children.Add(label);

            var grid = new Grid();
            _timeoutGrid = grid;
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

            foreach (string displayName in _availableTools)
            {
                string toolName = ResolveToolId(displayName);
                int rowIdx = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var rowLabel = new TextBlock
                {
                    Text = displayName,
                    Padding = new Thickness(0, 2, 4, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };
                rowLabel.SetResourceReference(TextBlock.ForegroundProperty, "LabelTextColorBrush");
                Grid.SetRow(rowLabel, rowIdx);
                Grid.SetColumn(rowLabel, 0);

                string configVal;
                if (!edits.TryGetValue(toolName, out configVal))
                {
                    configVal = config.GetConfigValue("tooltimeout." + toolName.ToLowerInvariant());
                    if (string.IsNullOrEmpty(configVal))
                        configVal = "0";
                }
                var textBox = new TextBox
                {
                    Text = configVal,
                    Height = 23,
                    Margin = new Thickness(0, 2, 0, 2),
                    VerticalAlignment = VerticalAlignment.Center
                };
                MakeDigitsOnly(textBox);
                Grid.SetRow(textBox, rowIdx);
                Grid.SetColumn(textBox, 1);

                grid.Children.Add(rowLabel);
                grid.Children.Add(textBox);
                _toolTimeoutControls[toolName] = textBox;
            }

            stack.Children.Add(grid);
        }

        /// <summary>
        /// Groups tool option definitions by source package for the Options UI.
        /// </summary>
        private IOrderedEnumerable<IGrouping<string, ToolOptionDefinition>> GetToolOptionGroups()
        {
            return _toolOptions
                .GroupBy(opt => string.IsNullOrWhiteSpace(opt.Source) ? "Tools" : opt.Source, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        }

        private List<string> LoadAvailableToolsFromManifests()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var toolNames = new List<string>();

            foreach (string jsonFile in ManifestScanner.GetManifestFiles(_toolsDir))
            {
                try
                {
                    string json = File.ReadAllText(jsonFile, System.Text.Encoding.UTF8);
                    JObject manifest = JObject.Parse(json);
                    JArray tools = manifest["tools"] as JArray;
                    if (tools == null) continue;

                    string packageName = (string)manifest["name"];
                    if (string.IsNullOrWhiteSpace(packageName))
                        packageName = Path.GetFileNameWithoutExtension(jsonFile) ?? "Tools";

                    foreach (JObject tool in tools)
                    {
                        string name = (string)tool["name"];
                        if (string.IsNullOrEmpty(name) || !seen.Add(name))
                            continue;
                        toolNames.Add(packageName + "/" + name);
                    }
                }
                catch
                {
                    // Skip malformed manifests
                }
            }

            toolNames.Sort(StringComparer.OrdinalIgnoreCase);
            return toolNames;
        }

        private void ApplyToolSelectionToListBox(System.Windows.Controls.ListBox listBox, List<string> tools)
        {
            if (listBox == null || tools == null)
                return;

            var selectedTools = new HashSet<string>(tools, StringComparer.OrdinalIgnoreCase);
            foreach (var item in listBox.Items)
            {
                var displayName = item as string;
                if (displayName == null)
                    continue;
                if (selectedTools.Contains(displayName) || selectedTools.Contains(ResolveToolId(displayName)))
                    listBox.SelectedItems.Add(item);
            }
        }
    }
}
