using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace SuperSimpleAgentGUI
{
    public partial class Options
    {
        // Display name ("Server/tool") -> tool id ("Server__tool") for MCP tools.
        internal readonly Dictionary<string, string> McpIds =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private List<McpServer> servers;
        private int selectedServer = -1;
        private bool bearerUnreadable;
        private bool selecting, busy;
        private CancellationTokenSource signIn;
        private McpSettings mcpConfig;

        private void LoadMcp()
        {
            McpPage.IsVisibleChanged += (sender, args) => {
                if (McpPage.IsVisible && !busy) UpdateAuthStatus();
            };
            McpAuth.ItemsSource = new[] { "None", "Bearer token", "OAuth" };
            foreach (var box in new[] { McpName, McpUrl, McpHeaders })
                box.TextChanged += (sender, args) => UpdateAuthStatus();
            try
            {
                // mcp.json lives beside the EXE, like LLMSettings.ini.
                mcpConfig = new McpSettings(AppDomain.CurrentDomain.BaseDirectory);
                servers = mcpConfig.Servers;
            }
            catch
            {
                // A broken mcp.json must not leave stale MCP tools in the
                // Tools list that a later save would write back to the INI.
                servers = new List<McpServer>();
                RefreshMcpRows();
                McpStatus.Text = "Check mcp.json and reopen Options.";
                McpForm.IsEnabled = false;
                return;
            }
            ShowServers(servers.Count == 0 ? -1 : 0);
            RefreshMcpRows();
        }

        private void RefreshMcpRows()
        {
            var previous = new Dictionary<string, string>(McpIds, StringComparer.OrdinalIgnoreCase);
            _availableTools.RemoveAll(name => McpIds.ContainsKey(name));
            McpIds.Clear();
            foreach (var server in servers)
            {
                JArray cached;
                try { cached = server.Cached(); }
                catch (Exception) { cached = new JArray(); }
                // An edited server has a new Identity, so its cache misses
                // until Test/Refresh rediscover it. Reuse the newest cache
                // written for this server name under any identity, then fall
                // back to tools already known in this Options session.
                if (cached.Count == 0) cached = MigratedCache(server);
                foreach (JToken token in cached)
                {
                    // Skip a bad entry instead of dropping the rest of the
                    // server's tools.
                    JObject tool = token as JObject;
                    if (tool == null) continue;
                    try
                    {
                        string name = (string)tool["name"];
                        string display = server.Name + "/" + name;
                        if (_availableTools.Contains(display)) continue;
                        McpIds.Add(display, server.ToolId(name));
                        _availableTools.Add(display);
                    }
                    catch (Exception) { continue; }
                }
                if (cached.Count == 0)
                {
                    string prefix = server.Name + "/";
                    foreach (var pair in previous)
                    {
                        if (pair.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            && !McpIds.ContainsKey(pair.Key))
                        {
                            McpIds.Add(pair.Key, pair.Value);
                            _availableTools.Add(pair.Key);
                        }
                    }
                }
            }
            // The Tools page binds _availableTools live; refresh both list boxes
            // and rebuild the timeout section when the set of MCP tools changed.
            if (ToolsListBox != null) ToolsListBox.Items.Refresh();
            if (ToolsRequiringApprovalListBox != null) ToolsRequiringApprovalListBox.Items.Refresh();
            if (!previous.SequenceEqual(McpIds))
                RebuildToolTimeouts();
        }

        private static bool IsIdentityCache(string name, string fileName)
        {
            // <Name>-<24 hex>.json, exactly.
            if (!fileName.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase) ||
                !fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return false;
            string hash = fileName.Substring(name.Length + 1, fileName.Length - name.Length - 1 - 5);
            if (hash.Length != 24) return false;
            foreach (char c in hash)
                if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        // Newest MCP/<Name>-<identity>.json written for this server, or empty.
        private static JArray MigratedCache(McpServer server)
        {
            try
            {
                if (string.IsNullOrEmpty(server.DirectoryPath) || !Directory.Exists(server.DirectoryPath))
                    return new JArray();
                // Only <Name>-<24 hex>.json belongs to this server: a plain
                // Name + "-*.json" glob would also match "Demo-2-<hash>.json"
                // and surface another server's tools under this name.
                var files = Directory.GetFiles(server.DirectoryPath, server.Name + "-*.json")
                    .Where(f => IsIdentityCache(server.Name, Path.GetFileName(f))).ToArray();
                if (files.Length == 0) return new JArray();
                Array.Sort(files, (a, b) => File.GetLastWriteTime(b).CompareTo(File.GetLastWriteTime(a)));
                return JObject.Parse(File.ReadAllText(files[0]))["tools"] as JArray ?? new JArray();
            }
            catch (Exception) { return new JArray(); }
        }

        private void SaveMcp()
        {
            if (mcpConfig == null || busy) return;
            StoreServer();
            // No RefreshMcpRows here: StoreServer changes the server's
            // Identity, so refreshing would drop the MCP tools from
            // _availableTools before SaveIni reads the selections.
            // They are rediscovered on the next Options open.
            mcpConfig.Save();
        }

        // Keep existing JSON values that cannot be represented as one line unless the user edits them.
        private static string[] ReadArguments(TextBox editor, string[] original)
        {
            if (editor.Text == string.Join(Environment.NewLine, original)) return original;
            return editor.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string FormatPairs(Dictionary<string, string> values, char separator)
        {
            string delimiter = separator == ':' ? ": " : "=";
            return string.Join(Environment.NewLine, values.Select(pair => pair.Key + delimiter + pair.Value));
        }

        private static Dictionary<string, string> ReadPairs(TextBox editor, Dictionary<string, string> original, char separator, string label)
        {
            if (editor.Text == FormatPairs(original, separator)) return original;
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int number = 0;
            foreach (string line in editor.Text.Split('\n'))
            {
                number++;
                if (string.IsNullOrWhiteSpace(line)) continue;
                int split = line.IndexOf(separator);
                string key = split < 0 ? "" : line.Substring(0, split).Trim();
                if (key.Length == 0 || values.ContainsKey(key))
                    throw new FormatException(label + " line " + number + " needs a unique name followed by '" + separator + "'.");
                string value = line.Substring(split + 1).TrimEnd('\r');
                values.Add(key, separator == ':' ? value.TrimStart() : value);
            }
            return values;
        }

        private McpServer ReadServer()
        {
            var original = servers[selectedServer];
            var s = new McpServer { Extra = original.Extra, Name = McpName.Text.Trim(), Transport = (string)McpTransport.SelectedValue };
            if (s.Transport == "stdio")
            {
                s.Command = McpCommand.Text.Trim();
                s.Arguments = ReadArguments(McpArgs, original.Arguments);
                s.Environment = ReadPairs(McpEnv, original.Environment, '=', "Environment");
            }
            else
            {
                s.Url = McpUrl.Text.Trim();
                s.Headers = ReadPairs(McpHeaders, original.Headers, ':', "Headers");
                s.OAuth = (string)McpAuth.SelectedItem == "OAuth";
                if ((string)McpAuth.SelectedItem == "Bearer token")
                {
                    // An undecryptable stored token shows as an empty box;
                    // keep the original blob until the user types a new one,
                    // instead of silently destroying it on save.
                    if (bearerUnreadable && string.IsNullOrEmpty(McpBearer.Password))
                    {
                        s.Bearer = original.Bearer;
                        s.BearerUnreadable = true;
                    }
                    else
                    {
                        s.Bearer = McpBearer.Password;
                    }
                }
                // Keep manual settings tied to the provider they were configured for.
                if (s.OAuth && s.Url == original.Url)
                {
                    s.ClientId = original.ClientId;
                    s.ClientSecret = original.ClientSecret;
                    s.Scope = original.Scope;
                    s.CallbackPort = original.CallbackPort;
                }
            }
            s.Validate(AppDomain.CurrentDomain.BaseDirectory);
            if (servers.Where((v, i) => i != selectedServer).Any(v => string.Equals(v.Name, s.Name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("Choose a unique MCP server name.");
            return s;
        }

        private static string ServerLabel(McpServer server) => server.Name + " (" + server.Transport + ")";

        private void StoreServer()
        {
            if (selectedServer < 0) return;
            var s = ReadServer();
            servers[selectedServer] = s;
            int index = McpList.SelectedIndex;
            selecting = true;
            McpList.Items[selectedServer] = ServerLabel(s);
            McpList.SelectedIndex = index;
            selecting = false;
        }

        private void ShowServers(int index)
        {
            selecting = true;
            McpList.Items.Clear();
            foreach (var server in servers) McpList.Items.Add(ServerLabel(server));
            bool empty = servers.Count == 0;
            if (empty) McpList.Items.Add("(none)");
            McpList.SelectedIndex = empty ? 0 : index;
            // Keep the empty placeholder legible with XP's disabled-control colors.
            McpList.IsHitTestVisible = McpList.Focusable = !empty;
            McpRemove.IsEnabled = !empty;
            selecting = false;
            ShowServer(index);
        }

        private void ShowServer(int index)
        {
            selectedServer = index;
            McpStatusRow.Visibility = index < 0 ? Visibility.Collapsed : Visibility.Visible;
            McpForm.Visibility = index < 0 ? Visibility.Collapsed : Visibility.Visible;
            if (index < 0) { UpdateAuthStatus(); return; }
            var s = servers[index];
            McpName.Text = s.Name;
            McpCommand.Text = s.Command;
            McpArgs.Text = string.Join(Environment.NewLine, s.Arguments);
            McpEnv.Text = FormatPairs(s.Environment, '=');
            McpUrl.Text = s.Url;
            McpHeaders.Text = FormatPairs(s.Headers, ':');
            McpAuth.SelectedItem = s.OAuth ? "OAuth" : s.BearerUnreadable || !string.IsNullOrEmpty(s.Bearer) ? "Bearer token" : "None";
            bearerUnreadable = s.BearerUnreadable;
            McpBearer.Password = s.BearerUnreadable ? "" : (s.Bearer ?? "");
            McpTransport.SelectedValue = s.Transport;
            McpVisibility(null, null);
            var unreadable = new List<string>();
            if (s.BearerUnreadable) unreadable.Add("Bearer token");
            if (s.ClientSecretUnreadable) unreadable.Add("client secret");
            if (unreadable.Count > 0)
                McpStatus.Text = string.Join(" and ", unreadable.ToArray()) +
                    " could not be decrypted (different Windows user/machine). Re-enter it; the stored value is kept until you do.";
        }

        private void UpdateAuthStatus()
        {
            bool saved = false;
            if (selectedServer < 0 || McpOAuthPanel.Visibility != Visibility.Visible) return;
            try { saved = new McpOAuth(ReadServer()).HasCredentials(); }
            catch (FormatException) { } // The user may still be entering the URL or headers.
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
            {
                McpSignOut.IsEnabled = false;
                McpAuthStatus.Text = "Cannot read mcp-oauth-tokens.json";
                return;
            }
            McpSignOut.IsEnabled = saved;
            McpAuthStatus.Text = saved ? "Credentials saved" : "Not authenticated";
        }

        private void McpVisibility(object sender, RoutedEventArgs e)
        {
            if (McpLocal == null || McpOAuthPanel == null) return;
            bool local = (string)McpTransport.SelectedValue == "stdio";
            McpLocal.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
            McpRemote.Visibility = local ? Visibility.Collapsed : Visibility.Visible;
            McpOAuthPanel.Visibility = !local && (string)McpAuth.SelectedItem == "OAuth" ? Visibility.Visible : Visibility.Collapsed;
            McpBearerPanel.Visibility = (string)McpAuth.SelectedItem == "Bearer token" ? Visibility.Visible : Visibility.Collapsed;
            McpStatus.Text = "Idle";
            UpdateAuthStatus();
        }

        private void SelectMcp(object sender, SelectionChangedEventArgs e)
        {
            if (selecting) return;
            int index = McpList.SelectedIndex;
            try { StoreServer(); ShowServer(index); }
            catch (Exception ex)
            {
                selecting = true;
                McpList.SelectedIndex = selectedServer;
                selecting = false;
                McpStatus.Text = ex.Message;
            }
        }

        private void BrowseMcpCommand(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Select MCP server executable",
                Filter = "Executables (*.exe)|*.exe|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog(this) == true)
                McpCommand.Text = dialog.FileName;
        }

        private void AddMcp(object sender, RoutedEventArgs e)
        {
            if (servers == null) return;
            try
            {
                StoreServer();
                // Count+1 collides after a removal; take the first free name.
                int n = servers.Count + 1;
                while (servers.Any(v => string.Equals(v.Name, "Server" + n, StringComparison.OrdinalIgnoreCase)))
                    n++;
                servers.Add(new McpServer { Name = "Server" + n, Transport = "http" });
                ShowServers(servers.Count - 1);
            }
            catch (Exception ex) { McpStatus.Text = ex.Message; }
        }

        private void RemoveMcp(object sender, RoutedEventArgs e)
        {
            if (selectedServer < 0) return;
            servers.RemoveAt(selectedServer);
            ShowServers(servers.Count - 1);
            RefreshMcpRows();
        }

        private void AuthenticateMcp(object sender, RoutedEventArgs e)
        {
            if (signIn != null)
            {
                signIn.Cancel();
                return;
            }
            RunMcp(s => {
                new McpOAuth(s, signIn.Token).Authenticate(url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));
                Dispatcher.BeginInvoke(new Action(() => McpStatus.Text = "Authenticated. Discovering tools..."));
                return "Authenticated. " + DiscoverTools(s, signIn.Token);
            }, true);
        }

        private void SignOutMcp(object sender, RoutedEventArgs e)
        {
            RunMcp(s => { new McpOAuth(s).SignOut(); return "Signed out on this computer."; });
        }

        private void TestMcp(object sender, RoutedEventArgs e)
        {
            RunMcp(s => DiscoverTools(s));
        }

        private static string DiscoverTools(McpServer server, CancellationToken cancel = default(CancellationToken))
        {
            using (var client = new McpClient(server))
            using (cancel.Register(client.Dispose))
            {
                int count = client.Run(30, client.Discover).Count;
                return count == 1 ? "1 tool discovered." : count + " tools discovered.";
            }
        }

        private void SetSigningIn(bool active)
        {
            McpAuthenticate.Content = active ? "Cancel" : "Authenticate";
            McpServerRow.IsEnabled = McpName.IsEnabled = McpTransport.IsEnabled = !active;
            McpUrl.IsEnabled = McpHeaders.IsEnabled = McpAuth.IsEnabled = !active;
            if (active)
            {
                McpSignOut.IsEnabled = false;
                McpAuthStatus.Text = "";
            }
        }

        private void RunMcp(Func<McpServer, string> action, bool authenticating = false)
        {
            try { StoreServer(); }
            catch (Exception ex) { McpStatus.Text = ex.Message; return; }
            var server = servers[selectedServer];
            busy = true;
            if (authenticating)
            {
                signIn = new CancellationTokenSource();
                SetSigningIn(true);
                McpStatus.Text = "Signing in...";
            }
            else
            {
                McpPage.IsEnabled = false;
                McpStatus.Text = "Connecting...";
            }
            Task.Factory.StartNew(() => action(server)).ContinueWith(task => {
                busy = false;
                McpPage.IsEnabled = true;
                var error = task.IsFaulted ? task.Exception.GetBaseException() : null;
                bool canceled = task.IsCanceled || error is OperationCanceledException ||
                    (task.IsFaulted && signIn?.IsCancellationRequested == true);
                if (authenticating)
                {
                    signIn.Dispose();
                    signIn = null;
                    SetSigningIn(false);
                }
                McpStatus.Text = canceled ? "Canceled." : error?.Message ?? task.Result;
                UpdateAuthStatus();
                RefreshMcpRows();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }
}
