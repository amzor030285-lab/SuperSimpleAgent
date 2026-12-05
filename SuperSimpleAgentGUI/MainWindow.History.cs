using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SuperSimpleAgentGUI
{
    /// <summary>
    /// Chat history sidebar. The CLI owns the authoritative conversation; this
    /// partial only lists saved sessions and drives it through the same commands
    /// the Load button uses.
    /// </summary>
    public partial class MainWindow
    {
        private sealed class HistoryEntry
        {
            public string Name;
            public string Group;
            public string Display;

            public override string ToString()
            {
                return Display;
            }
        }

        private string _currentSession;
        private string _pendingSwitchTarget;
        private bool _suppressHistorySelection;

        /// <summary>Applies the saved show/hide state and fills the list.</summary>
        private void ApplyHistorySidebar()
        {
            bool visible = App.Config == null || App.Config.GetConfigInt("historysidebar", 1) != 0;
            historySidebar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            RefreshHistoryList();
        }

        /// <summary>
        /// The CLI has just saved, loaded, renamed or deleted a session. It owns
        /// the final name, including auto-names and collision suffixes, so follow
        /// its answer instead of guessing in the GUI.
        /// </summary>
        private void OnSessionNotice(SessionNoticeKind kind, string name)
        {
            OnUiBackground(() =>
            {
                if (kind == SessionNoticeKind.Saved && _pendingSwitchTarget != null)
                {
                    // The save belongs to the chat we are leaving; the load that
                    // follows sets the new name. Adopting the saved name here
                    // would let a second click save the new chat's conversation
                    // into the old file.
                    return;
                }
                if (kind == SessionNoticeKind.Loaded)
                    _pendingSwitchTarget = null;
                if (kind == SessionNoticeKind.Deleted)
                {
                    SetCurrentSession(null);
                    return;
                }
                SetCurrentSession(name);
            });
        }

        /// <summary>Tracks the active session name, its title and the sidebar selection.</summary>
        private void SetCurrentSession(string name)
        {
            _currentSession = name;
            string title = null;
            if (!string.IsNullOrEmpty(name))
            {
                foreach (SessionStore.SessionInfo info in SessionStore.List(
                    Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory)))
                {
                    if (string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        title = info.Title;
                        break;
                    }
                }
            }
            UpdateWindowTitle(title);
            RefreshHistoryList();
        }

        private void historyButton_Click(object sender, RoutedEventArgs e)
        {
            bool show = historySidebar.Visibility != Visibility.Visible;
            historySidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            IniFileHandler.SetValue(App.ConfigFilePath, "historysidebar", show ? "1" : "0");
            if (App.Config != null)
                App.Config.LoadConfig(App.ConfigFilePath);
            if (show)
                RefreshHistoryList();
        }

        /// <summary>Lists sessions newest-first, grouped into Today/Yesterday/Older.</summary>
        private void RefreshHistoryList()
        {
            _suppressHistorySelection = true;
            try
            {
                string dir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
                List<SessionStore.SessionInfo> sessions = SessionStore.List(dir);
                var entries = new List<HistoryEntry>();
                foreach (SessionStore.SessionInfo info in sessions)
                {
                    // lastsession is the auto-mirror of the open chat, not a
                    // saved chat of its own.
                    if (string.Equals(info.Name, "lastsession", StringComparison.OrdinalIgnoreCase))
                        continue;

                    DateTime when = SessionStore.EffectiveSavedAtUtc(info);
                    if (when != DateTime.MinValue)
                        when = when.ToLocalTime();

                    DateTime today = DateTime.Today;
                    string group = when == DateTime.MinValue ? "Older"
                        : when.Date == today ? "Today"
                        : when.Date == today.AddDays(-1) ? "Yesterday"
                        : "Older";
                    string title = string.IsNullOrEmpty(info.Title) ? info.Name : info.Title;
                    string whenText = when == DateTime.MinValue
                        ? "unknown"
                        : when.ToString("yyyy-MM-dd HH:mm");

                    entries.Add(new HistoryEntry
                    {
                        Name = info.Name,
                        Group = group,
                        Display = title + "  —  " + info.MessageCount + " msgs  —  " + whenText
                    });
                }

                historyList.ItemsSource = entries;
                ICollectionView view = CollectionViewSource.GetDefaultView(historyList.ItemsSource);
                view.GroupDescriptions.Clear();
                view.GroupDescriptions.Add(new PropertyGroupDescription("Group"));

                if (!string.IsNullOrEmpty(_currentSession))
                {
                    foreach (HistoryEntry entry in entries)
                    {
                        if (string.Equals(entry.Name, _currentSession, StringComparison.OrdinalIgnoreCase))
                        {
                            historyList.SelectedItem = entry;
                            break;
                        }
                    }
                }
            }
            finally
            {
                _suppressHistorySelection = false;
            }
        }

        private void historyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressHistorySelection)
                return;

            HistoryEntry entry = historyList.SelectedItem as HistoryEntry;
            if (entry == null)
                return;

            if (_isGenerating || _compacting)
            {
                // A modal MessageBox here would block the automation driver (and
                // the user) in the middle of a stream; put the notice in the chat.
                OnUi(() =>
                {
                    ChatTurn notice = AddTurn();
                    notice.AppendText("Stop the current answer before switching chats.");
                    notice.Complete();
                    ScrollChatToEnd();
                });
                _suppressHistorySelection = true;
                historyList.SelectedItem = null;
                _suppressHistorySelection = false;
                return;
            }

            // Persist the chat we are leaving, then load the picked one through
            // the same pipe command the Load button sends.
            if (!string.IsNullOrEmpty(_currentSession))
            {
                _pendingSwitchTarget = entry.Name;
                processHandler.SendInput("/save " + _currentSession);
            }
            else
            {
                _pendingSwitchTarget = null;
            }

            EndStreamingTurn();
            _chatTurns.Clear();
            _streamingTurn = null;
            RenderHistoricTurns(Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory), entry.Name);
            EnterGeneratingMode();
            // The name follows the CLI's "Session loaded:" acknowledgement.
            processHandler.SendInput("/load " + entry.Name);
        }

        private void deleteHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            HistoryEntry entry = historyList.SelectedItem as HistoryEntry;
            if (entry == null)
                return;

            MessageBoxResult answer = MessageBox.Show(
                "Delete session '" + entry.Name + "'?", "Chat History",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
                return;

            if (string.Equals(_currentSession, entry.Name, StringComparison.OrdinalIgnoreCase))
            {
                // Let the CLI delete it too, so its active-session name is cleared
                // and the chat cannot stay excluded from history under a dead name.
                processHandler.SendInput("/delete " + entry.Name);
            }
            else
            {
                SessionStore.Delete(
                    Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory), entry.Name);
                RefreshHistoryList();
            }
        }

        private void renameHistoryButton_Click(object sender, RoutedEventArgs e)
        {
            HistoryEntry entry = historyList.SelectedItem as HistoryEntry;
            if (entry == null)
                return;

            string dir = Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory);
            var dialog = new SessionSaveDialog(SessionStore.List(dir)) { Owner = this };
            if (dialog.ShowDialog() != true || string.IsNullOrEmpty(dialog.SessionName))
                return;

            if (string.Equals(_currentSession, entry.Name, StringComparison.OrdinalIgnoreCase))
            {
                // The CLI must adopt the new name too, or it keeps excluding the
                // old one and the renamed chat can retrieve itself.
                processHandler.SendInput("/rename " + entry.Name + " " + dialog.SessionName);
                return;
            }

            string error = SessionStore.Rename(dir, entry.Name, dialog.SessionName);
            if (error != null)
                MessageBox.Show(error, "Chat History", MessageBoxButton.OK, MessageBoxImage.Error);
            else
                RefreshHistoryList();
        }
    }
}
