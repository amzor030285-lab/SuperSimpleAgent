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
            // WPF grouping resolves members through TypeDescriptor, which only
            // sees properties - public fields would silently never group.
            public string Name { get; set; }
            public string Group { get; set; }
            // Line 1 of the row. ToString returns the title so the UIA name
            // of the list item stays the title (tests select rows by it).
            public string Title { get; set; }
            // Line 2: message count and the exact save date+time, never
            // truncated - the concrete timestamp is what the row is read for.
            public string Meta { get; set; }

            public override string ToString()
            {
                return Title;
            }
        }

        private string _currentSession;
        private string _pendingSwitchTarget;
        private bool _switchInFlight;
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
                if (kind == SessionNoticeKind.Failed)
                {
                    // The command was answered with an error. A failed /save
                    // still lets the /load proceed, so only a failed /load
                    // restores the old transcript and releases the input.
                    string command = name;
                    bool wasSwitching = _switchInFlight;
                    _pendingSwitchTarget = null;
                    if (!wasSwitching)
                        return;
                    if (command == "/load")
                    {
                        _switchInFlight = false;
                        RecoverFailedSwitch();
                    }
                    ChatTurn notice = AddTurn();
                    notice.AppendText(command == "/load"
                        ? "Could not switch to that chat."
                        : "Could not save the current chat before switching.");
                    notice.Complete();
                    ScrollChatToEnd();
                    return;
                }
                if (kind == SessionNoticeKind.Saved && _pendingSwitchTarget != null)
                {
                    // The save belongs to the chat we are leaving; the load that
                    // follows sets the new name. Adopting the saved name here
                    // would let a second click save the new chat's conversation
                    // into the old file.
                    return;
                }
                if (kind == SessionNoticeKind.Loaded)
                {
                    _pendingSwitchTarget = null;
                    _switchInFlight = false;
                }
                if (kind == SessionNoticeKind.Deleted)
                {
                    SetCurrentSession(null);
                    return;
                }
                SetCurrentSession(name);
            });
        }

        /// <summary>
        /// Restores the chat that is still authoritative in the CLI after a
        /// switch could not be completed. Must run on the UI thread.
        /// </summary>
        private void RecoverFailedSwitch()
        {
            _pendingSwitchTarget = null;
            _switchInFlight = false;
            // The switch already rendered the target transcript: clear it first,
            // or the old chat is appended below it.
            EndStreamingTurn();
            _chatTurns.Clear();
            _streamingTurn = null;
            if (!string.IsNullOrEmpty(_currentSession))
                RenderHistoricTurns(
                    Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory),
                    _currentSession);
            SetInputControlsEnabled(true);
            RefreshHistoryList();
        }

        /// <summary>Tracks the active session name, its title and the sidebar selection.</summary>
        private void SetCurrentSession(string name)
        {
            _currentSession = name;
            // RefreshHistoryList returns the title of the current session from
            // the listing it already reads, so this is one scan, not two.
            UpdateWindowTitle(RefreshHistoryList());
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

        /// <summary>
        /// Lists sessions newest-first, grouped into Today/Yesterday/Older, and
        /// returns the title of the current session (or null).
        /// </summary>
        private string RefreshHistoryList()
        {
            string currentTitle = null;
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
                    if (string.Equals(info.Name, _currentSession, StringComparison.OrdinalIgnoreCase))
                        currentTitle = info.Title; // raw title; the window has its own fallback
                    string whenText = when == DateTime.MinValue
                        ? "unknown"
                        : when.ToString("yyyy-MM-dd HH:mm");

                    entries.Add(new HistoryEntry
                    {
                        Name = info.Name,
                        Group = group,
                        Title = title,
                        Meta = info.MessageCount + " msgs  ·  " + whenText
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
            return currentTitle;
        }

        private void historyList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressHistorySelection)
                return;

            HistoryEntry entry = historyList.SelectedItem as HistoryEntry;
            if (entry == null)
                return;

            // Clicking the already-open chat must not rewrite its file
            // (a pointless /save would bump its save time) and must not
            // stack switches while one is still in flight.
            if (_switchInFlight)
                return;
            if (!string.IsNullOrEmpty(_currentSession)
                && string.Equals(entry.Name, _currentSession, StringComparison.OrdinalIgnoreCase))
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

            if (processHandler == null || !processHandler.IsProcessRunning)
            {
                // The CLI is restarting. Drop the selection so clicking the same
                // row again still raises SelectionChanged.
                _suppressHistorySelection = true;
                historyList.SelectedItem = null;
                _suppressHistorySelection = false;
                return;
            }

            // Persist the chat we are leaving, then load the picked one through
            // the same pipe command the Load button sends.
            // A switch is in flight even when there is no current chat to save.
            _switchInFlight = true;
            bool saveFailed = false;
            if (!string.IsNullOrEmpty(_currentSession))
            {
                _pendingSwitchTarget = entry.Name;
                saveFailed = !processHandler.SendInput("/save " + _currentSession);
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
            bool loadFailed = !processHandler.SendInput("/load " + entry.Name);
            if (loadFailed)
            {
                // The CLI exited between the liveness check and the write: no
                // acknowledgement will ever arrive, so recover here.
                RecoverFailedSwitch();
            }

            // Report after all clears/renders, or the notices vanish with them.
            if (loadFailed)
            {
                ChatTurn notice = AddTurn();
                notice.AppendText("Could not switch to that chat.");
                notice.Complete();
            }
            if (saveFailed)
            {
                ChatTurn saveNotice = AddTurn();
                saveNotice.AppendText("Could not save the current chat before switching.");
                saveNotice.Complete();
            }
            if (loadFailed || saveFailed)
                ScrollChatToEnd();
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
                if (processHandler == null || !processHandler.IsProcessRunning)
                {
                    // No CLI to keep in sync: honour the confirmed deletion
                    // without a misleading "CLI is not running" popup.
                    SessionStore.Delete(
                        Workspace.SessionDirectory(AppDomain.CurrentDomain.BaseDirectory), entry.Name);
                    SetCurrentSession(null);
                    return;
                }
                // Let the CLI delete it too, so its active-session name is cleared
                // and the chat cannot stay excluded of history under a dead name.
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
                if (processHandler == null || !processHandler.IsProcessRunning)
                {
                    // No CLI to keep in sync: rename on disk and follow it locally.
                    string fallbackError = SessionStore.Rename(dir, entry.Name, dialog.SessionName);
                    if (fallbackError != null)
                        MessageBox.Show(fallbackError, "Chat History", MessageBoxButton.OK, MessageBoxImage.Error);
                    else
                        SetCurrentSession(dialog.SessionName);
                    return;
                }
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
