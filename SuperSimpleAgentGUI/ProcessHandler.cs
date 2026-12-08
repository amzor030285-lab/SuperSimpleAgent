using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SuperSimpleAgentGUI
{
    public enum SessionNoticeKind
    {
        Saved,
        Loaded,
        Renamed,
        Deleted,
        Failed
    }

    public class ProcessHandler : IDisposable
    {
        private Process llmProcess;
        private bool disposed;
        private StringBuilder textBuffer = new StringBuilder(); // Buffer for incomplete text
        private readonly StringBuilder sessionLineBuffer = new StringBuilder(); // CLI acknowledgement lines
        private int _expectedSessionNotices; // >0 only after the GUI sent a session command
        private DateTime _sessionNoticeDeadline; // a command answers within seconds; bound the window
        private readonly Queue<string> _sessionCommandQueue = new Queue<string>(); // one command per pending answer
        private Timer _sessionNoticeTimer; // watchdog when the CLI produces no further output
        private bool _streamAtStart = true; // Nothing of the stream has been consumed yet.
        private Regex _promptLinePattern = BuildPromptLinePattern(AppConstants.DefaultAssistantName);

        public event Action<string> OutputReceived;
        public event Action<string> ErrorOccurred;
        public event Action<string> CliErrorReceived;
        public event Action GenerationComplete;
        public event Func<string, string, string, bool> ApprovalRequested;
        public event Action<int> StatusReceived;
        public event Action<string> RunningToolReceived;
        public event Action ReadyReceived;

        /// <summary>Raised for the CLI's "Session saved/loaded: &lt;name&gt;" lines.</summary>
        public event Action<SessionNoticeKind, string> SessionNoticeReceived;

        /// <summary>Raised when the CLI reports the tool approval mode it runs in.</summary>
        public event Action<string> ApprovalModeReceived;

        private readonly StringBuilder streamBuffer = new StringBuilder();
        private readonly char[] charBuffer = new char[256];
        private StatusPipeClient statusPipeClient;
        private StreamWriter inputWriter;

        public bool IsProcessRunning
        {
            get { return llmProcess != null && !llmProcess.HasExited; }
        }

        /// <summary>
        /// Sets the assistant name whose "<name>:" output line is filtered from
        /// the streamed text (the GUI shows a role header instead).
        /// </summary>
        public void SetAssistantName(string name)
        {
            _promptLinePattern = BuildPromptLinePattern(
                string.IsNullOrWhiteSpace(name) ? AppConstants.DefaultAssistantName : name);
        }

        private static Regex BuildPromptLinePattern(string assistantName)
        {
            // Whole lines (or line starts) that are the CLI's own prompts:
            // "You: " before reading input and "<assistant>:" at the response start.
            return new Regex(
                @"(^|\r?\n)[ \t]*(?:You|" + Regex.Escape(assistantName) + @"):[ \t]*",
                RegexOptions.Multiline);
        }

        public bool StartProcess(string executablePath)
        {
            try
            {
                DisposeStatusPipeClient();

                if (inputWriter != null)
                {
                    inputWriter.Dispose();
                    inputWriter = null;
                }

                llmProcess = new Process();
                llmProcess.StartInfo.FileName = executablePath;
                string workingDirectory = Path.GetDirectoryName(executablePath);
                if (!string.IsNullOrEmpty(workingDirectory))
                    llmProcess.StartInfo.WorkingDirectory = workingDirectory;
                llmProcess.StartInfo.UseShellExecute = false;
                llmProcess.StartInfo.RedirectStandardOutput = true;
                llmProcess.StartInfo.RedirectStandardError = true;
                llmProcess.StartInfo.RedirectStandardInput = true;
                llmProcess.StartInfo.CreateNoWindow = true;
                llmProcess.StartInfo.StandardOutputEncoding = Encoding.UTF8;
                llmProcess.StartInfo.StandardErrorEncoding = Encoding.UTF8;
                llmProcess.StartInfo.Arguments = "--no-banners";
                textBuffer.Clear();
                streamBuffer.Clear();
                lock (sessionLineBuffer)
                {
                    sessionLineBuffer.Clear();
                    _expectedSessionNotices = 0;
                    _sessionCommandQueue.Clear();
                }
                if (_sessionNoticeTimer != null)
                {
                    _sessionNoticeTimer.Dispose();
                    _sessionNoticeTimer = null;
                }
                _streamAtStart = true;
                llmProcess.ErrorDataReceived += OnErrorDataReceived;
                llmProcess.Start();
                llmProcess.BeginErrorReadLine();
                inputWriter = new StreamWriter(llmProcess.StandardInput.BaseStream, new UTF8Encoding(false));
                inputWriter.AutoFlush = true;

                statusPipeClient = new StatusPipeClient(llmProcess.Id);
                statusPipeClient.StatusReceived += OnStatusPipeReceived;
                statusPipeClient.IndexingStatusReceived += OnIndexingStatusPipeReceived;
                statusPipeClient.RunningToolReceived += OnRunningToolPipeReceived;
                statusPipeClient.ReadyReceived += OnReadyPipeReceived;
                statusPipeClient.ApprovalModeReceived += OnApprovalModePipeReceived;
                statusPipeClient.Start();

                ReadOutputLoop();

                return true;
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke("Failed to start process: " + ex.Message);
                // Start() may have succeeded before a later step threw: release
                // the child, writer and pipe instead of leaving them until the
                // next restart.
                Dispose();
                return false;
            }
        }

        private void OnErrorDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (disposed || string.IsNullOrEmpty(e.Data))
                return;

            Action<string> handler = CliErrorReceived;
            if (handler != null)
                handler(e.Data);
        }

        private void OnStatusPipeReceived(int tokens)
        {
            StatusReceived?.Invoke(tokens);
        }

        private void OnIndexingStatusPipeReceived(IndexingStatusEvent status)
        {
            IndexingStatusHub.Publish(status);
        }

        private void OnRunningToolPipeReceived(string toolName)
        {
            RunningToolReceived?.Invoke(toolName);
        }

        private void OnReadyPipeReceived()
        {
            ReadyReceived?.Invoke();
        }

        private void OnApprovalModePipeReceived(string mode)
        {
            ApprovalModeReceived?.Invoke(mode);
        }

        private void DisposeStatusPipeClient()
        {
            if (statusPipeClient != null)
            {
                statusPipeClient.StatusReceived -= OnStatusPipeReceived;
                statusPipeClient.IndexingStatusReceived -= OnIndexingStatusPipeReceived;
                statusPipeClient.RunningToolReceived -= OnRunningToolPipeReceived;
                statusPipeClient.ReadyReceived -= OnReadyPipeReceived;
                statusPipeClient.ApprovalModeReceived -= OnApprovalModePipeReceived;
                statusPipeClient.Dispose();
                statusPipeClient = null;
            }
        }

        public bool SendInput(string input)
        {
            if (llmProcess != null && !llmProcess.HasExited)
            {
                bool noticeOpened = false;
                try
                {
                    // Encode multi-line text as single line: replace newlines with <<NEWLINE>> marker
                    string encodedInput = input.Replace("\r\n", "<<NEWLINE>>").Replace("\n", "<<NEWLINE>>").Replace("\r", "<<NEWLINE>>");
                    if (IsSessionCommand(input))
                    {
                        ExpectSessionNotice(input);
                        noticeOpened = true;
                    }
                    inputWriter.WriteLine(encodedInput);
                    return true;
                }
                catch (Exception ex)
                {
                    // Only undo the window this call opened; an ordinary chat
                    // prompt must not cancel an earlier /save or /load.
                    if (noticeOpened)
                        CancelSessionNotice();
                    ErrorOccurred?.Invoke("Error sending input: " + ex.Message);
                    return false;
                }
            }
            return false;
        }

        public bool SendReasoningEffort(string effort)
        {
            string command = string.IsNullOrEmpty(effort) ? "/reasoning" : "/reasoning " + effort;
            return SendInput(command);
        }

        /// <summary>Commands whose answer is a "Session ...: name" line.</summary>
        private static bool IsSessionCommand(string input)
        {
            string text = (input ?? string.Empty).Trim();
            string[] commands = { "/save", "/load", "/rename", "/delete" };
            foreach (string command in commands)
            {
                if (text == command
                    || text.StartsWith(command + " ", StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Opens a window in which the next "Session ..." lines are taken as the
        /// CLI's answer. Outside it, model or tool output that merely looks like
        /// such a line must never retarget the current session.
        /// </summary>
        private void ExpectSessionNotice(string command)
        {
            lock (sessionLineBuffer)
            {
                _expectedSessionNotices++;
                _sessionCommandQueue.Enqueue(CommandName(command));
                // Bound the window: a command that never answers must not leave
                // it open forever for later model output to slip into.
                _sessionNoticeDeadline = DateTime.UtcNow.AddSeconds(60);
                sessionLineBuffer.Length = 0;
            }
            if (_sessionNoticeTimer != null)
                _sessionNoticeTimer.Dispose();
            _sessionNoticeTimer = new Timer(OnSessionNoticeTimeout, null, 60000, Timeout.Infinite);
        }

        private void CancelSessionNotice()
        {
            bool empty;
            lock (sessionLineBuffer)
            {
                // Remove the entry this call appended, not the queue's head:
                // the head may belong to an earlier /save still awaiting its
                // acknowledgement.
                if (_sessionCommandQueue.Count > 0)
                {
                    List<string> remaining = new List<string>(_sessionCommandQueue);
                    remaining.RemoveAt(remaining.Count - 1);
                    _sessionCommandQueue.Clear();
                    foreach (string queued in remaining)
                        _sessionCommandQueue.Enqueue(queued);
                    if (_expectedSessionNotices > 0)
                        _expectedSessionNotices--;
                }
                sessionLineBuffer.Length = 0;
                empty = _sessionCommandQueue.Count == 0 || _expectedSessionNotices <= 0;
            }
            if (empty && _sessionNoticeTimer != null)
            {
                _sessionNoticeTimer.Dispose();
                _sessionNoticeTimer = null;
            }
        }

        private static string CommandName(string command)
        {
            string text = (command ?? string.Empty).Trim();
            int space = text.IndexOf(' ');
            return space > 0 ? text.Substring(0, space) : text;
        }

        /// <summary>
        /// The CLI may hang or exit right after a command, so no further stdout
        /// arrives to expire the window. The watchdog closes it anyway.
        /// </summary>
        private void OnSessionNoticeTimeout(object state)
        {
            bool failed = false;
            List<string> commands = new List<string>();
            lock (sessionLineBuffer)
            {
                // A previous timer may fire after a newer command opened a new
                // window: only expire a window whose deadline has really passed.
                if (_expectedSessionNotices > 0 && DateTime.UtcNow >= _sessionNoticeDeadline)
                {
                    _expectedSessionNotices = 0;
                    sessionLineBuffer.Length = 0;
                    commands.AddRange(_sessionCommandQueue);
                    _sessionCommandQueue.Clear();
                    failed = true;
                }
            }
            if (failed)
            {
                // One Failed per pending command; put /load last so its recovery
                // is the one the GUI acts on.
                commands.Sort(CompareLoadLast);
                Action<SessionNoticeKind, string> handler = SessionNoticeReceived;
                if (handler != null)
                {
                    foreach (string queued in commands)
                        handler(SessionNoticeKind.Failed, queued ?? "");
                }
            }
        }

        private static int CompareLoadLast(string a, string b)
        {
            bool aLoad = string.Equals(a, "/load", StringComparison.Ordinal);
            bool bLoad = string.Equals(b, "/load", StringComparison.Ordinal);
            return aLoad == bLoad ? 0 : (aLoad ? 1 : -1);
        }

        public bool SendReload()
        {
            return SendInput("/reload");
        }

        /// <summary>
        /// Asks the CLI to abort the current generation via its control pipe.
        /// Returns false if the process is gone or the request could not be delivered.
        /// </summary>
        public bool RequestStop()
        {
            if (llmProcess == null || llmProcess.HasExited)
                return false;

            try
            {
                return ControlPipeClient.SendStop(llmProcess.Id);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke("Error stopping generation: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Asks the CLI to cancel the currently running tool via its control pipe.
        /// Returns false if the process is gone or the request could not be delivered.
        /// </summary>
        public bool RequestStopTool()
        {
            if (llmProcess == null || llmProcess.HasExited)
                return false;

            try
            {
                return ControlPipeClient.SendStopTool(llmProcess.Id);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke("Error stopping tool: " + ex.Message);
                return false;
            }
        }

        private void ReadOutputLoop()
        {
            try
            {
                Task.Factory.StartNew(() =>
                {
                    while (true)
                    {
                        int chars;
                        try
                        {
                            chars = llmProcess.StandardOutput.Read(charBuffer, 0, charBuffer.Length);
                        }
                        catch
                        {
                            return;
                        }
                        if (chars <= 0)
                            return;
                        ProcessStreamingText(new string(charBuffer, 0, chars));
                    }
                });
            }
            catch
            {
                // ignore errors
            }
        }

        private bool SendApprovalResponse(bool approved)
        {
            if (llmProcess != null && !llmProcess.HasExited && inputWriter != null)
            {
                try
                {
                    inputWriter.WriteLine(approved ? "Y" : "N");
                    return true;
                }
                catch (Exception ex)
                {
                    ErrorOccurred?.Invoke("Error sending approval response: " + ex.Message);
                    return false;
                }
            }

            return false;
        }

        private void ProcessStreamingText(string newText)
        {
            if (string.IsNullOrEmpty(newText))
                return;

            streamBuffer.Append(newText);

            while (true)
            {
                string buffered = streamBuffer.ToString();

                // Detect the tool approval prompt.
                int approvalIndex = buffered.IndexOf(ToolApproval.ApprovalPrompt, StringComparison.Ordinal);

                if (approvalIndex < 0)
                {
                    // Hold back an in-progress tool-call block.
                    int runIndex = buffered.LastIndexOf(ToolApproval.RunToolPrefix, StringComparison.Ordinal);
                    if (runIndex >= 0)
                    {
                        if (runIndex > 0)
                            ProcessTextChunk(buffered.Substring(0, runIndex));

                        streamBuffer.Clear();
                        streamBuffer.Append(buffered.Substring(runIndex));
                        return;
                    }

                    // Hold back any partial suffix of known prompt / block markers so they
                    // are not flushed as chat text by accident.
                    int holdBack = Math.Max(
                        GetPartialSuffixLength(buffered, ToolApproval.ApprovalPrompt),
                        GetPartialSuffixLength(buffered, ToolApproval.RunToolPrefix));

                    if (holdBack > 0)
                    {
                        ProcessTextChunk(buffered.Substring(0, buffered.Length - holdBack));
                        streamBuffer.Clear();
                        streamBuffer.Append(buffered.Substring(buffered.Length - holdBack));
                    }
                    else
                    {
                        ProcessTextChunk(buffered);
                        streamBuffer.Clear();
                    }
                    return;
                }

                string marker = ToolApproval.ApprovalPrompt;
                string blockStartMarker = ToolApproval.RunToolPrefix;

                int blockStart = buffered.LastIndexOf(blockStartMarker, approvalIndex, StringComparison.Ordinal);

                if (blockStart < 0)
                {
                    ProcessTextChunk(buffered.Substring(0, approvalIndex + marker.Length));
                    streamBuffer.Clear();
                    streamBuffer.Append(buffered.Substring(approvalIndex + marker.Length));
                    continue;
                }

                if (blockStart > 0)
                    ProcessTextChunk(buffered.Substring(0, blockStart));

                string block = buffered.Substring(blockStart, approvalIndex + marker.Length - blockStart);
                HandleApprovalBlock(block);

                string remaining = buffered.Substring(approvalIndex + marker.Length);
                streamBuffer.Clear();
                if (string.IsNullOrEmpty(remaining))
                    return;

                streamBuffer.Append(remaining);
            }
        }

        private static int GetPartialSuffixLength(string text, string marker)
        {
            return PartialSuffixLength(text, marker, Math.Min(marker.Length - 1, text.Length));
        }

        private static int PartialSuffixLength(string text, string marker, int maxLength)
        {
            for (int length = maxLength; length > 0; length--)
            {
                if (text.EndsWith(marker.Substring(0, length), StringComparison.Ordinal))
                    return length;
            }

            return 0;
        }

        private void HandleApprovalBlock(string approvalBlock)
        {
            string toolName;
            string arguments;
            string confidence;
            if (!ToolApproval.TryParseApprovalPrompt(
                approvalBlock, out toolName, out arguments, out confidence))
            {
                ErrorOccurred?.Invoke("Failed to parse tool approval prompt.");
                SendApprovalResponse(false);
                return;
            }

            // Cache the delegate: Dispose() may null the event on the UI thread
            // while this reader thread is between the check and the call.
            Func<string, string, string, bool> approvalHandler = ApprovalRequested;
            bool approved = approvalHandler != null
                && approvalHandler(toolName, arguments, confidence);

            SendApprovalResponse(approved);
        }

        private void ProcessTextChunk(string textChunk)
        {
            if (string.IsNullOrEmpty(textChunk))
                return;

            textBuffer.Append(textChunk);
            string text = textBuffer.ToString();
            textBuffer.Clear();

            // The CLI emits its end-of-turn prompt on a line of its own, so it
            // is always preceded by a newline: "\n\nYou: " after a reply,
            // "\nYou: " after a command line (/save, /load, ...), and at the
            // very start of the stream. A "You: " mid-line in the reply (e.g.
            // the model quoting the user) is chat content and must not end the
            // generation; a "You:" without a trailing space is never the
            // prompt. The one exception, a silent command's re-prompt (zero
            // newlines, e.g. /reasoning), arrives only while the GUI is idle
            // and is stripped from display by the prompt-line filter.
            int pos = 0;
            while (pos < text.Length)
            {
                int youIndex = FindYouPrompt(text, pos, _streamAtStart);
                if (youIndex < 0)
                    break;

                // Everything before the prompt is the end of the generation.
                if (youIndex > pos)
                    OutputText(text.Substring(pos, youIndex - pos));

                // Signal that generation is complete
                GenerationComplete?.Invoke();

                // Consume the prompt itself; the stream continues mid-line
                // (the next output is a newline, then the reply label).
                pos = youIndex + YouPromptMarker.Length;
                while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
                    pos++;
                _streamAtStart = false;
            }

            if (pos < text.Length)
            {
                // Hold back a trailing partial prompt (e.g. "\nYou:") so a
                // prompt split across reads is still seen with its anchoring
                // newline. A "You:" not followed by a space can never be the
                // prompt (the CLI always emits "You: "), so it is not held.
                int holdBack = GetPartialYouPromptSuffixLength(text, pos, _streamAtStart);
                int emitEnd = text.Length - holdBack;
                if (emitEnd > pos)
                {
                    OutputText(text.Substring(pos, emitEnd - pos));
                    _streamAtStart = false;
                }
                if (holdBack > 0)
                    textBuffer.Append(text.Substring(emitEnd));
            }
        }

        /// <summary>
        /// The CLI's end-of-turn prompt, exactly as ChatOutput writes it.
        /// </summary>
        private const string YouPromptMarker = "You: ";

        /// <summary>
        /// Finds the CLI's prompt: "You: " sitting at the very start of the
        /// stream, or preceded by a newline (the prompt is always written on a
        /// line of its own). Returns -1 when the remainder holds no such
        /// prompt. streamAtStart is true only while no stream bytes have been
        /// consumed.
        /// </summary>
        private static int FindYouPrompt(string text, int start, bool streamAtStart)
        {
            int from = start;
            while (true)
            {
                int idx = text.IndexOf(YouPromptMarker, from, StringComparison.Ordinal);
                if (idx < 0)
                    return -1;
                if ((idx == 0 && streamAtStart) || (idx > 0 && text[idx - 1] == '\n'))
                    return idx;
                from = idx + 1;
            }
        }

        /// <summary>
        /// Longest suffix of text[pos..length) that could still grow into the
        /// CLI's prompt once more bytes arrive.
        /// </summary>
        private static int GetPartialYouPromptSuffixLength(string text, int pos, bool streamAtStart)
        {
            string marker = (streamAtStart && pos == 0) ? YouPromptMarker : "\n" + YouPromptMarker;
            return PartialSuffixLength(text, marker, Math.Min(marker.Length - 1, text.Length - pos));
        }

        private void OutputText(string text)
        {
            if (!string.IsNullOrEmpty(text))
            {
                // Remove the CLI's own prompt lines ("You:" / "<assistant>:")
                string filteredText = _promptLinePattern.Replace(
                    text,
                    match => match.Groups[1].Value // Keep just the newline part
                );

                // Normalize line endings for Windows display
                filteredText = NormalizeLineEndings(filteredText);

                ParseSessionNotices(filteredText);

                // Raise event immediately for real-time streaming
                if (!string.IsNullOrEmpty(filteredText))
                {
                    OutputReceived?.Invoke(filteredText);
                }
            }
        }

        /// <summary>
        /// The CLI confirms /save, /load, /rename and /delete on stdout with the
        /// final name it chose (including auto-names and collision suffixes). Only
        /// complete lines are acted on, and only while the GUI expects an answer:
        /// a model reply that happens to contain such a line must not retarget the
        /// current session.
        /// </summary>
        private void ParseSessionNotices(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            List<KeyValuePair<SessionNoticeKind, string>> notices = null;
            bool expired = false;
            List<string> expiredCommands = new List<string>();
            lock (sessionLineBuffer)
            {
                if (_expectedSessionNotices > 0 && DateTime.UtcNow > _sessionNoticeDeadline)
                {
                    _expectedSessionNotices = 0;
                    sessionLineBuffer.Length = 0;
                    expiredCommands.AddRange(_sessionCommandQueue);
                    _sessionCommandQueue.Clear();
                    expired = true;
                }
                if (_expectedSessionNotices > 0)
                {
                    sessionLineBuffer.Append(text);
                    string buffered = sessionLineBuffer.ToString();
                    int consumed = 0;
                    while (true)
                    {
                        int newline = buffered.IndexOf('\n', consumed);
                        if (newline < 0)
                            break;

                        string line = buffered.Substring(consumed, newline - consumed).Trim();
                        consumed = newline + 1;

                        SessionNoticeKind kind;
                        string name;
                        string command = _sessionCommandQueue.Count > 0
                            ? _sessionCommandQueue.Peek() : null;
                        bool parsed = TryParseSessionNotice(line, out kind, out name);
                        if (!parsed && command != null && IsSessionCommandError(line, command))
                        {
                            // A failed command answers with its own error or
                            // usage line instead of a "Session ..." line.
                            kind = SessionNoticeKind.Failed;
                            name = command;
                            parsed = true;
                        }
                        if (!parsed)
                            continue;

                        if (_sessionCommandQueue.Count > 0)
                            _sessionCommandQueue.Dequeue();
                        _expectedSessionNotices--;
                        if (notices == null)
                            notices = new List<KeyValuePair<SessionNoticeKind, string>>();
                        notices.Add(new KeyValuePair<SessionNoticeKind, string>(kind, name));
                        if (_expectedSessionNotices <= 0)
                        {
                            consumed = buffered.Length;
                            break;
                        }
                    }

                    if (consumed > 0)
                        sessionLineBuffer.Remove(0, consumed);
                }
                else if (!expired)
                {
                    sessionLineBuffer.Length = 0;
                }
            }

            if (expired)
            {
                // Let the window's owner recover: a silent expiry would leave
                // the pending switch set and swallow the next real notice.
                if (notices == null)
                    notices = new List<KeyValuePair<SessionNoticeKind, string>>();
                expiredCommands.Sort(CompareLoadLast);
                foreach (string queued in expiredCommands)
                    notices.Add(new KeyValuePair<SessionNoticeKind, string>(
                        SessionNoticeKind.Failed, queued ?? ""));
            }

            if (notices != null)
            {
                // The event can be nulled by Dispose on the UI thread while this
                // reader thread is between the check and the call.
                Action<SessionNoticeKind, string> handler = SessionNoticeReceived;
                if (handler != null)
                {
                    foreach (KeyValuePair<SessionNoticeKind, string> notice in notices)
                        handler(notice.Key, notice.Value);
                }
            }
        }

        /// <summary>
        /// The error/usage lines the CLI prints for a failed /save, /load,
        /// /rename or /delete. Deliberately narrow: an unrelated "Error: ..."
        /// from the model must not close the notice window.
        /// </summary>
        private static bool IsSessionCommandError(string line, string command)
        {
            // Only the error of the command this window belongs to may close it:
            // an assistant reply echoing a usage line must not.
            if (command == "/save")
                return line.StartsWith("Error: could not save session", StringComparison.Ordinal);
            if (command == "/load")
                return line.StartsWith("Error: session not found", StringComparison.Ordinal)
                    || line.StartsWith("Error: could not read session", StringComparison.Ordinal);
            if (command == "/delete")
                return line.StartsWith("Error: no session named", StringComparison.Ordinal);
            if (command == "/rename")
                return line.StartsWith("Error: rename failed", StringComparison.Ordinal)
                    || line.StartsWith("Usage: /rename", StringComparison.Ordinal);
            return false;
        }

        private static bool TryParseSessionNotice(string line, out SessionNoticeKind kind, out string name)
        {
            kind = SessionNoticeKind.Saved;
            name = null;
            if (line.StartsWith("Session saved: ", StringComparison.Ordinal))
            {
                kind = SessionNoticeKind.Saved;
                name = line.Substring(15).Trim();
            }
            else if (line.StartsWith("Session loaded: ", StringComparison.Ordinal))
            {
                kind = SessionNoticeKind.Loaded;
                name = line.Substring(16).Trim();
                // "name (N messages)." - cut the counter, but a session name may
                // itself contain " (" , so only the final counter-shaped suffix.
                int suffix = name.LastIndexOf(" (", StringComparison.Ordinal);
                if (suffix > 0 && name.EndsWith(" messages).", StringComparison.Ordinal))
                    name = name.Substring(0, suffix).Trim();
            }
            else if (line.StartsWith("Session renamed: ", StringComparison.Ordinal))
            {
                kind = SessionNoticeKind.Renamed;
                name = line.Substring(17).Trim();
            }
            else if (line.StartsWith("Session deleted: ", StringComparison.Ordinal))
            {
                kind = SessionNoticeKind.Deleted;
                name = line.Substring(17).Trim();
            }
            return !string.IsNullOrEmpty(name);
        }

        private string NormalizeLineEndings(string text)
        {
            // First normalize all line endings to \n
            text = text.Replace("\r\n", "\n").Replace("\r", "\n");
            // Then convert to Windows standard \r\n
            return text.Replace("\n", "\r\n");
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            DisposeStatusPipeClient();
            lock (sessionLineBuffer)
            {
                _sessionCommandQueue.Clear();
                _expectedSessionNotices = 0;
            }
            if (_sessionNoticeTimer != null)
            {
                _sessionNoticeTimer.Dispose();
                _sessionNoticeTimer = null;
            }
            if (inputWriter != null)
            {
                inputWriter.Dispose();
                inputWriter = null;
            }
            OutputReceived = null;
            ErrorOccurred = null;
            CliErrorReceived = null;
            GenerationComplete = null;
            ApprovalRequested = null;
            StatusReceived = null;
            RunningToolReceived = null;
            ReadyReceived = null;
            ApprovalModeReceived = null;
            SessionNoticeReceived = null;
            if (llmProcess != null)
            {
                // HasExited on a Process whose Start() never ran raises instead
                // of returning false, so the whole teardown stays guarded.
                try
                {
                    if (!llmProcess.HasExited)
                        llmProcess.Kill();
                }
                catch { }
                try { llmProcess.Dispose(); } catch { }
                llmProcess = null;
            }
        }
    }
}