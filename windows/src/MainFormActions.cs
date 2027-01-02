using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Speech.Recognition;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>Main window behaviour: commands, voice, briefings, reminders, sync, Google, backup and entity editing.</summary>
    public sealed partial class MainForm
    {
        private const long DayMs = 86400000L;
        private bool _pttActive;
        private int _speechTurn;
        private bool _offlineTurn;
        private System.Windows.Forms.Timer _captureTimer;
        private ISpeechRecognitionProvider _recProvider;
        private SyncServer _syncServer;
        private string _syncPassphrase = "";
        private bool _syncBusy;
        private bool _googleBusy;
        private bool _backupBusy;
        private string _lastProactiveDate = "";
        private string _lastProactiveSignature = "";
        private long _nextAutoSyncAt;
        private int _autoSyncBackoffSeconds = 60;
        private long _nextAutoGoogleSyncAt;
        private long _lastRecurrenceCheckAt;
        private long _lastSecretaryScanAt;
        private List<CalendarEvent> _lastCalendarSnapshot;
        private readonly HashSet<string> _notifiedSecretaryKeys = new HashSet<string>();

        private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
        {
            if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                _nextAutoSyncAt = 0;
                _nextAutoGoogleSyncAt = 0;
                _lastRecurrenceCheckAt = 0;
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(delegate { Timer_Tick(this, EventArgs.Empty); })); }
                catch (Exception) { }
            }
        }

        private void OnSystemTimeChanged(object sender, EventArgs e)
        {
            _lastRecurrenceCheckAt = 0;
            try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(delegate { RefreshAll(); })); }
            catch (Exception) { }
        }

        // ----------------------------------------------------------------------------------------
        // Tray / window plumbing
        // ----------------------------------------------------------------------------------------
        private void BuildTray()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("Open Aegis", null, delegate { ShowWindow(); });
            menu.Items.Add("Push to talk", null, delegate { ShowWindow(); StartPushToTalk(); });
            menu.Items.Add("Morning briefing", null, delegate { ShowBriefing(BriefingKind.Morning); });
            menu.Items.Add("Sync now", null, delegate { SyncNow(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, delegate { _allowClose = true; Close(); });
            _tray = new NotifyIcon();
            _tray.Text = "Aegis — personal secretary";
            _tray.Icon = SystemIcons.Application;
            _tray.ContextMenuStrip = menu;
            _tray.Visible = true;
            _tray.DoubleClick += delegate { ShowWindow(); };
        }

        private void MinimizeToTray()
        {
            if (_pttActive) StopRecognition();
            Hide();
        }

        private void ShowWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                MinimizeToTray();
                try
                {
                    if (_tray != null)
                        _tray.ShowBalloonTip(2500, "Aegis is still running", "Use the tray icon to reopen or exit. Push to talk still works with Ctrl+Shift+V.", ToolTipIcon.Info);
                }
                catch (Exception) { }
                return;
            }
            _followUpArmed = false;
            CancelDialogue();
            try { StopRecognition(); }
            catch (Exception) { }
            try
            {
                Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                Microsoft.Win32.SystemEvents.TimeChanged -= OnSystemTimeChanged;
            }
            catch (Exception) { }
            if (_timer != null) _timer.Stop();
            try { _speech.Stop(); _speech.Dispose(); }
            catch (Exception) { }
            if (_syncServer != null)
            {
                try { _syncServer.Stop(); _syncServer.Dispose(); }
                catch (Exception) { }
                _syncServer = null;
            }
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
            }
        }

        private void AppendTranscript(string speaker, string text, Color color)
        {
            if (IsDisposed || _transcript == null) return;
            if (_transcript.TextLength > 60000) _transcript.Clear();
            _transcript.SelectionStart = _transcript.TextLength;
            _transcript.SelectionLength = 0;
            _transcript.SelectionColor = ReadableTranscriptColor(color);
            _transcript.AppendText(speaker + Environment.NewLine);
            _transcript.SelectionColor = UiTheme.Text;
            _transcript.AppendText((text ?? "") + Environment.NewLine + Environment.NewLine);
            _transcript.SelectionStart = _transcript.TextLength;
            _transcript.ScrollToCaret();
        }

        private static Color ReadableTranscriptColor(Color color)
        {
            if (color.GetBrightness() >= 0.55f) return color;
            if (color.R > color.G && color.R > color.B) return UiTheme.Danger;
            if (color.G > color.R && color.G > color.B) return UiTheme.Success;
            if (color.B > color.R && color.B > color.G) return Color.FromArgb(0x7F, 0xB0, 0xFF);
            if (color.R > 150 && color.G > 80 && color.B < 100) return UiTheme.Warn;
            return UiTheme.Text;
        }

        private void SetStatus(string text)
        {
            if (IsDisposed || _statusLabel == null) return;
            string clean = text ?? "";
            string[] phases = { "Listening", "Thinking", "Speaking", "Offline" };
            string phase = phases.FirstOrDefault(value => clean.StartsWith(value, StringComparison.OrdinalIgnoreCase));
            _phaseLabel.Text = phase ?? (_store.Device.LlmEnabled && !_offlineTurn ? "Ready" : "Offline");
            _phaseLabel.ForeColor = _phaseLabel.Text == "Offline" ? UiTheme.Warn : UiTheme.Primary;
            _statusLabel.Text = phase == clean || clean == "Ready" ? "" : Truncate(clean, 220);
            _statusLabel.ToolTipText = text ?? "";
        }

        private void PostStatus(string text)
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(delegate { SetStatus(text); }));
            }
            catch (Exception) { }
        }

        private static string Truncate(string value, int max)
        {
            string clean = (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return clean.Length <= max ? clean : clean.Substring(0, Math.Max(0, max - 3)) + "...";
        }

        private static AegisState SnapshotStateLocked(AegisState state)
        {
            AegisState copy = LocalStore.Deserialize<AegisState>(LocalStore.Serialize(state));
            copy.Normalize();
            return copy;
        }

        // ----------------------------------------------------------------------------------------
        // Speech output and push-to-talk input
        // ----------------------------------------------------------------------------------------
        private void StopSpeech()
        {
            _followUpArmed = false;
            CancelDialogue();
            StopRecognition();
            _speechTurn++;
            _speech.Stop();
            SetStatus("Speech stopped.");
        }

        private static bool IsQuietHours(long now, DeviceSettings device)
        {
            int minute = TimeUtil.MinuteOfDay(now);
            int start = device.QuietStartMinute;
            int end = device.QuietEndMinute;
            if (start == end) return false;
            if (start < end) return minute >= start && minute < end;
            return minute >= start || minute < end;
        }

        private void Speak(string text, bool userInitiated, Action onDone = null)
        {
            if (String.IsNullOrWhiteSpace(text) || _pttActive) return;
            DeviceSettings device = _store.Device;
            if (device == null) return;
            if (!userInitiated && IsQuietHours(TimeUtil.Now(), device)) return;
            if (device.SpeechMuted || device.Volume <= 0) return;
            int voice = ++_speechTurn;
            SetStatus("Speaking");
            Action finished = delegate
            {
                try { BeginInvoke(new Action(delegate
                {
                    if (voice == _speechTurn && !_pttActive) SetStatus("Ready");
                })); }
                catch (InvalidOperationException) { }
            };
            try { _speech.Speak(text, device, _store.Secrets, delegate
            {
                finished();
                if (onDone != null) onDone();
            }, finished); }
            catch (Exception exception) { SetStatus("Speech output failed: " + exception.Message); }
        }

        public void StartPushToTalk() { StartVoiceCapture(false); }

        private void StartVoiceCapture(bool followUp)
        {
            CancelDialogue();
            if (_pttActive)
            {
                _followUpArmed = false;
                StopRecognition();
                SetStatus("Microphone off. Capture cancelled.");
                return;
            }
            DeviceSettings settings;
            ISpeechRecognitionProvider provider;
            try
            {
                lock (_stateGate)
                {
                    settings = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(_store.Device));
                    settings.Normalize();
                    if (settings.TranscriptionEnabled)
                    {
                        if (!Transcription.IsEndpoint(settings.TranscriptionUrl) || String.IsNullOrWhiteSpace(settings.TranscriptionModel))
                            throw new InvalidOperationException("Configure the remote transcription endpoint or select local recognition.");
                        string key = Transcription.ResolveKey(settings, _store.Secrets);
                        if (!Transcription.Reserve(_store.Device, TimeUtil.Now()))
                            throw new InvalidOperationException("The daily remote transcription limit has been reached. Local recognition is available in Voice settings.");
                        _store.SaveDevice();
                        provider = new RemoteSpeechRecognition(key);
                    }
                    else provider = settings.SpeechEngine == "whisper"
                        ? (ISpeechRecognitionProvider)new WhisperCliRecognitionProvider() : new SapiRecognitionProvider();
                }
            }
            catch (InvalidOperationException error)
            {
                _voiceError = error.Message;
                SetStatus(error.Message);
                return;
            }
            _followUpArmed = !followUp && settings.FollowUpSeconds >= 4;
            if (followUp) settings.RecordingSeconds = Math.Max(4, Math.Min(15, settings.FollowUpSeconds));
            _speechTurn++;
            _speech.Stop();
            _recProvider = provider;
            _pttActive = true;
            _voiceProvider = provider.Name;
            _voiceMicrophone = String.IsNullOrWhiteSpace(settings.SpeechMicrophoneName) ? "System default" : settings.SpeechMicrophoneName;
            _voiceCapture = "Listening · opening microphone";
            _voiceError = "";
            _voiceTranscriptionMs = _voiceLlmMs = 0;
            _voiceTools = "";
            SetStatus(_voiceCapture);
            var delay = new System.Windows.Forms.Timer { Interval = 250 };
            _captureTimer = delay;
            delay.Tick += delegate
            {
                delay.Dispose();
                _captureTimer = null;
                if (_recProvider != provider) return;
                if (provider is SapiRecognitionProvider)
                {
                    var limit = new System.Windows.Forms.Timer { Interval = settings.RecordingSeconds * 1000 };
                    _captureTimer = limit;
                    limit.Tick += delegate
                    {
                        limit.Dispose();
                        _captureTimer = null;
                        ((SapiRecognitionProvider)provider).FinishCapture();
                    };
                    limit.Start();
                }
                var watch = System.Diagnostics.Stopwatch.StartNew();
                provider.StartSingleShot(settings, null,
                    status => BeginVoiceUpdate(provider, delegate { _voiceCapture = status; SetStatus(status); }),
                    result => BeginVoiceUpdate(provider, delegate
                    {
                        if (result.TranscriptionMilliseconds == 0 && provider is SapiRecognitionProvider)
                            result.TranscriptionMilliseconds = watch.ElapsedMilliseconds;
                        OnRecognitionResult(result, settings);
                    }));
            };
            delay.Start();
        }

        private void BeginVoiceUpdate(ISpeechRecognitionProvider provider, Action update)
        {
            try { BeginInvoke(new Action(delegate { if (_recProvider == provider) update(); })); }
            catch (InvalidOperationException) { }
        }

        private void EditVoiceTranscript()
        {
            if (String.IsNullOrWhiteSpace(_voiceTranscript)) return;
            StopRecognition();
            _followUpArmed = false;
            var result = new SpeechRecognitionResult { Transcript = _voiceTranscript, Engine = _voiceProvider, ConfidenceUnknown = true };
            string corrected;
            if (VoiceConfirmDialog.Confirm(this, result, "Correct or continue from the latest transcript.", out corrected))
                RunCommand(corrected, true);
        }

        private void ShowVoiceDiagnostics()
        {
            Ui.Info(this, _voiceCapture + Environment.NewLine + "Microphone: " + _voiceMicrophone
                + Environment.NewLine + "Transcription provider: " + _voiceProvider
                + Environment.NewLine + "Latest transcript: " + _voiceTranscript
                + Environment.NewLine + "Recognition time: " + _voiceTranscriptionMs + " ms"
                + Environment.NewLine + "AI time: " + _voiceLlmMs + " ms"
                + Environment.NewLine + "Intent: " + _voiceIntent
                + Environment.NewLine + "Tools: " + _voiceTools + Environment.NewLine + "Error: " + _voiceError);
        }

        private void OnRecognitionResult(SpeechRecognitionResult result, DeviceSettings settings)
        {
            StopRecognition();
            if (result == null) return;

            _voiceProvider = result.Engine;
            _voiceMicrophone = result.Microphone;
            _voiceTranscript = result.Transcript ?? "";
            _voiceTranscriptionMs = result.TranscriptionMilliseconds;
            _voiceError = result.ErrorMessage ?? "";
            string summary = result.FormatSummary(false);
            lock (_stateGate)
            {
                _store.Device.LastRecognitionSummary = summary;
                _store.SaveDevice();
            }

            if (result.HasError)
            {
                if (String.Equals(result.ErrorKind, "cancelled", StringComparison.OrdinalIgnoreCase))
                {
                    SetStatus("Microphone off. Listening cancelled.");
                    return;
                }
                string prefix = "Voice error (" + result.ErrorKind + "): ";
                SetStatus(prefix + result.ErrorMessage);
                AppendTranscript("Aegis — voice", prefix + result.ErrorMessage + Environment.NewLine
                    + "Diagnostics: engine=" + result.Engine + ", language=" + result.Language + ", mic=" + result.Microphone, Color.Firebrick);
                return;
            }

            ParsedCommand parsed = _conversation.Parse(result.Transcript, TimeUtil.Now());
            bool readOnly = parsed.Intent == CommandIntent.Conversation || parsed.Intent == CommandIntent.Briefing
                || parsed.Intent == CommandIntent.ListTasks || parsed.Intent == CommandIntent.Agenda
                || parsed.Intent == CommandIntent.Focus || parsed.Intent == CommandIntent.Recall
                || parsed.Intent == CommandIntent.Help || parsed.Intent == CommandIntent.Pause
                || parsed.Intent == CommandIntent.Council;
            bool useAi = settings.LlmEnabled && settings.LlmShareVoiceTranscript && !LocalFastPath(parsed, result.Transcript.ToLowerInvariant());
            string finalCommand = result.Transcript;
            if (!readOnly && !useAi && parsed.Intent != CommandIntent.Unknown
                && !VoiceConfirmDialog.Confirm(this, result, "Review this change before applying it.", out finalCommand))
            {
                _followUpArmed = false;
                SetStatus("Voice change cancelled.");
                return;
            }

            RunCommand(finalCommand, true);
        }

        private void StopRecognition()
        {
            if (_captureTimer != null)
            {
                _captureTimer.Dispose();
                _captureTimer = null;
            }
            ISpeechRecognitionProvider provider = _recProvider;
            _recProvider = null;
            _pttActive = false;
            _voiceCapture = "Microphone off.";
            if (provider != null)
            {
                try { provider.Stop(); } catch (Exception) { }
                try { provider.Dispose(); } catch (Exception) { }
            }
            if (!IsDisposed) SetStatus("Microphone off.");
        }

        // ----------------------------------------------------------------------------------------
        // Command execution and AI / Council
        // ----------------------------------------------------------------------------------------
        private void RunCommand(string raw, bool fromVoice)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return;
            _input.Clear();
            AppendTranscript(fromVoice ? "You (voice)" : "You", text, Color.DarkSlateGray);
            CancelDialogue();
            if (!fromVoice) { _followUpArmed = false; StopRecognition(); _speechTurn++; _speech.Stop(); }
            string spokenKey = text.TrimEnd('.', '?', '!').ToLowerInvariant();
            if (spokenKey == "repeat that" || spokenKey == "say that again")
            {
                if (!String.IsNullOrWhiteSpace(_lastSpokenReply)) SpeakReply(_lastSpokenReply, fromVoice);
                return;
            }
            string source = fromVoice ? "voice" : "typed";
            CommandOutcome outcome = null;
            bool startAi = false;
            bool startCouncil = false;
            string question = null;
            AegisState councilSnapshot = null;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                ParsedCommand parsed = _conversation.Parse(text, now);
                if (spokenKey == "explain why" && (_voiceIntent == CommandIntent.Focus.ToString()
                    || !_store.Device.LlmEnabled || (fromVoice && !_store.Device.LlmShareVoiceTranscript)))
                    parsed = new ParsedCommand { Intent = CommandIntent.Focus };
                _voiceIntent = parsed.Intent.ToString();
                if (parsed.Intent == CommandIntent.Council && (!fromVoice || _store.Device.LlmShareVoiceTranscript) && _store.Device.LlmEnabled && _store.Device.CouncilUseLlm && !String.IsNullOrWhiteSpace(parsed.Query))
                {
                    startCouncil = true;
                    question = parsed.Query;
                    councilSnapshot = SnapshotStateLocked(_store.State);
                }
                else if (_store.Device.LlmEnabled && (!fromVoice || _store.Device.LlmShareVoiceTranscript)
                    && !LocalFastPath(parsed, spokenKey) && !PrivateLocalRead(parsed, _store.Device))
                {
                    startAi = true;
                    question = AiAssistance.Question(text);
                    _voiceIntent = "Conversational AI";
                }
                else
                {
                    CommandOutcome baseOutcome = parsed.Intent == CommandIntent.StartFocus || parsed.Intent == CommandIntent.TakeBreak
                        ? ExecuteFocusIntentLocked(parsed, now)
                        : _conversation.Execute(_store.State, parsed, now, source, _store.Device);
                    outcome = FinishOutcomeLocked(baseOutcome, now, source, fromVoice);
                    _store.SaveState();
                }
            }
            if (startCouncil) { StartCouncilWithLlm(question, councilSnapshot, fromVoice); return; }
            if (startAi) { StartAiQuestion(question, fromVoice, text); return; }
            if (outcome != null) PresentOutcome(outcome, fromVoice);
            RefreshAll();
        }

        private CommandOutcome FinishOutcomeLocked(CommandOutcome outcome, long now, string source, bool fromVoice = false)
        {
            int guard = 0;
            int turn = _conversationTurn;
            while (outcome.NeedsChoice && guard++ < 10)
            {
                if (fromVoice) Speak(outcome.Message, true);
                CandidateRef selected = ChoiceDialog.Pick(this, "Choose a match", outcome.Message, outcome.Candidates);
                if (selected == null || turn != _conversationTurn)
                {
                    outcome = CommandProcessor.Confirm(_store.State, outcome.Pending, false, now, source);
                    break;
                }
                outcome = CommandProcessor.Choose(_store.State, outcome.Pending, selected.EntityType, selected.Id, now, source);
            }
            if (outcome.NeedsConfirmation && outcome.Pending != null)
            {
                if (fromVoice) Speak(outcome.Message, true);
                DialogResult answer = MessageBox.Show(this, outcome.Message, "Confirm with Aegis", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                bool confirmed = answer == DialogResult.Yes && turn == _conversationTurn;
                if (outcome.Pending.Intent == CommandIntent.StartFocus || outcome.Pending.Intent == CommandIntent.TakeBreak)
                {
                    if (confirmed) outcome = ExecuteFocusIntentLocked(outcome.Pending, TimeUtil.Now());
                    else outcome = CommandProcessor.Confirm(_store.State, outcome.Pending, false, TimeUtil.Now(), source);
                }
                else outcome = CommandProcessor.Confirm(_store.State, outcome.Pending, confirmed, TimeUtil.Now(), source);
            }
            return outcome;
        }

        private CommandOutcome ExecuteFocusIntentLocked(ParsedCommand cmd, long now)
        {
            if (cmd == null) return CommandProcessor.Failure("I didn't understand that.");
            if (cmd.ReviewProposal)
            {
                if (cmd.Intent == CommandIntent.StartFocus)
                {
                    int planned = FocusCoach.ClampFocusMinutes(cmd.Minutes);
                    string label = String.IsNullOrWhiteSpace(cmd.Title) ? "" : " on '" + cmd.Title.Trim() + "'";
                    return new CommandOutcome { NeedsConfirmation = true, Pending = cmd, Message = "Start a " + planned + "-minute focus session" + label + "?" };
                }
                return new CommandOutcome { NeedsConfirmation = true, Pending = cmd, Message = "Take a " + FocusCoach.ClampBreakMinutes(cmd.Minutes) + "-minute break?" };
            }
            if (cmd.Intent == CommandIntent.StartFocus)
            {
                string title = (cmd.Title ?? "").Trim();
                string taskId = "";
                if (title.Length > 0)
                {
                    List<TaskItem> matches = CommandProcessor.FindOpenTaskMatches(_store.State, title);
                    string normalized = CommandProcessor.NormalizeQuery(title);
                    TaskItem exact = matches.FirstOrDefault(t => CommandProcessor.NormalizeQuery(t.Title) == normalized);
                    if (exact != null) { taskId = exact.Id; title = exact.Title; }
                    else if (matches.Count == 1) { taskId = matches[0].Id; title = matches[0].Title; }
                }
                string message = FocusCoach.Start(_store.Device, title, taskId, cmd.Minutes, now);
                _store.SaveDevice();
                return CommandProcessor.Success(message);
            }
            if (cmd.Intent == CommandIntent.TakeBreak)
            {
                string message = FocusCoach.TakeBreak(_store.Device, cmd.Minutes, now);
                _store.SaveDevice();
                return CommandProcessor.Success(message);
            }
            return CommandProcessor.Failure("I didn't understand that.");
        }

        private void FocusButtonAction(string action, int minutes)
        {
            string message = "";
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (action == "start")
                {
                    if (_store.Device.FocusState == "active" || _store.Device.FocusState == "paused" || _store.Device.FocusState == "break")
                    {
                        message = "A focus session is already in progress.";
                    }
                    else
                    {
                        string title = "";
                        string taskId = "";
                        FocusSuggestion suggestion = FocusEngine.Suggest(_store.State, now);
                        if (suggestion.HasSuggestion && suggestion.Task != null)
                        {
                            title = suggestion.Task.Title;
                            taskId = suggestion.Task.Id;
                        }
                        message = FocusCoach.Start(_store.Device, title, taskId, minutes, now);
                        }
                }
                else if (action == "pause") message = FocusCoach.Pause(_store.Device, now);
                else if (action == "resume") message = FocusCoach.Resume(_store.Device, now);
                else if (action == "break") message = FocusCoach.TakeBreak(_store.Device, minutes <= 0 ? 5 : minutes, now);
                else if (action == "complete")
                {
                    message = FocusCoach.Complete(_store.State, _store.Device, now);
                    _store.SaveState();
                }
                else if (action == "cancel") message = FocusCoach.Cancel(_store.Device);
                _store.SaveDevice();
            }
            AppendTranscript("Aegis", message, Color.Black);
            SetStatus(message);
            if (_lastSpokenReply != null) _lastSpokenReply = ConversationSpeech(message);
            RefreshAll();
        }

        private void PresentOutcome(CommandOutcome outcome, bool userInitiatedVoice)
        {
            if (outcome == null) return;
            if (outcome.StopSpeech) { _followUpArmed = false; _speech.Stop(); }
            string message = outcome.Message ?? "";
            AppendTranscript("Aegis", message, outcome.Success ? Color.Black : Color.Firebrick);
            SetStatus(message);
            if (!outcome.StopSpeech)
            {
                _lastSpokenReply = outcome.Briefing != null ? outcome.Briefing.Spoken : ConversationSpeech(message);
                if (outcome.Success || userInitiatedVoice) SpeakReply(_lastSpokenReply, userInitiatedVoice);
            }
        }

        private static string ConversationSpeech(string message)
        {
            return (message ?? "").Replace("• ", "").Replace(" — ", ", ").Replace("–", " to ").Replace("**", "");
        }

        private void ShowOutcomeNoVoice(CommandOutcome outcome)
        {
            if (outcome == null) return;
            AppendTranscript("Aegis", outcome.Message ?? "", outcome.Success ? Color.Black : Color.Firebrick);
            SetStatus(outcome.Message);
        }

        private LlmClient BuildLlmClientLocked()
        {
            return new LlmClient(_store.Device.LlmBaseUrl, _store.Device.LlmModel, _store.Secrets.LlmApiKey ?? "");
        }

        private void AskAiButton()
        {
            string text = (_input.Text ?? "").Trim();
            if (text.Length == 0)
            {
                Ui.Info(this, "Type a question in the command box first, then press Ask AI.");
                _input.Focus();
                return;
            }
            bool enabled;
            lock (_stateGate) { enabled = _store.Device.LlmEnabled; }
            if (!enabled)
            {
                Ui.Info(this, "Optional AI assistance is off. Enable it in Settings > AI & Voice. All local features work without it.");
                return;
            }
            _input.Clear();
            AppendTranscript("You", text, Color.DarkSlateGray);
            StartAiQuestion(text, false);
        }

        private static bool PrivateLocalRead(ParsedCommand parsed, DeviceSettings device)
        {
            if (parsed.Intent != CommandIntent.Conversation) return false;
            switch (parsed.Range)
            {
                case "schedule-range": case "agenda": case "free": return device.LlmMinimalContext || !device.LlmShareCalendar;
                case "workload": return device.LlmMinimalContext || !device.LlmShareTasks;
                case "neglect": case "productivity": return device.LlmMinimalContext || !device.LlmShareBehavior;
                default: return false;
            }
        }

        private static bool LocalFastPath(ParsedCommand parsed, string text)
        {
            return parsed.Intent == CommandIntent.Help || parsed.Intent == CommandIntent.Pause || parsed.Intent == CommandIntent.Council
                || parsed.Intent == CommandIntent.Recall || parsed.Intent == CommandIntent.ListTasks
                || parsed.Intent == CommandIntent.Agenda || parsed.Intent == CommandIntent.Focus
                || parsed.Intent == CommandIntent.StartFocus || parsed.Intent == CommandIntent.TakeBreak
                || parsed.Intent == CommandIntent.Conversation && (parsed.Range == "greeting" || parsed.Range == "clarify" || parsed.Range == "move")
                || text.StartsWith("add task ", StringComparison.Ordinal);
        }

        private void CancelDialogue()
        {
            _conversationTurn++;
            if (_dialogueCancellation != null) _dialogueCancellation.Cancel();
            _dialogueCancellation = null;
        }

        private void SpeakReply(string text, bool fromVoice)
        {
            int turn = _conversationTurn;
            bool followUp = fromVoice && _followUpArmed;
            if (followUp) _followUpArmed = false;
            Speak(text, true, !followUp ? (Action)null : delegate
            {
                try { BeginInvoke(new Action(delegate
                {
                    if (turn == _conversationTurn && ContainsFocus && _store.Device.FollowUpSeconds >= 4) StartVoiceCapture(true);
                })); } catch (InvalidOperationException) { }
            });
        }

        private void StartAiQuestion(string question, bool speakReply, string offlineText = null)
        {
            CancelDialogue();
            int turn = _conversationTurn;
            var cancellation = new CancellationTokenSource();
            _dialogueCancellation = cancellation;
            AegisState snapshot;
            DeviceSettings settings;
            LocalSecrets secrets;
            DialogueMessage[] history = _dialogueHistory.Skip(Math.Max(0, _dialogueHistory.Count - 8)).ToArray();
            lock (_stateGate)
            {
                settings = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(_store.Device));
                secrets = new LocalSecrets
                {
                    LlmApiKey = _store.Secrets.LlmApiKey ?? "",
                    TranscriptionApiKey = _store.Secrets.TranscriptionApiKey ?? ""
                };
                snapshot = SnapshotStateLocked(_store.State);
            }
            LlmClient primary = AiRouter.PrimaryClient(settings, secrets);
            bool fallbackReady = AiRouter.HasFallback(settings) && AiProviders.IsLoopbackUrl(settings.LlmFallbackBaseUrl);
            if (!settings.LlmEnabled || (!primary.IsConfigured && !fallbackReady))
            {
                ShowAiUnavailable("Set an AI endpoint and model in Settings.", speakReply, offlineText);
                return;
            }
            _offlineTurn = false;
            SetStatus("Thinking · " + (primary.IsConfigured ? primary.ModelName : settings.LlmFallbackModel) + "...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                DialogueReply reply = null;
                string error = null;
                try
                {
                    reply = AiRouter.Converse(snapshot, settings, secrets, question, history, delegate
                    {
                        lock (_stateGate)
                        {
                            if (cancellation.IsCancellationRequested || !_store.Device.LlmEnabled ||
                                !AiAssistance.ReserveRequest(_store.Device, TimeUtil.Now())) return false;
                            _store.SaveDevice();
                            return true;
                        }
                    }, cancellation.Token, delegate
                    {
                        try { BeginInvoke(new Action(delegate { if (turn == _conversationTurn) SetStatus("Thinking · receiving reply"); })); }
                        catch (InvalidOperationException) { }
                    });
                }
                catch (Exception exception) { error = exception is InvalidOperationException ? exception.Message : "The AI endpoint returned an unexpected response."; }
                try { BeginInvoke(new Action(delegate
                {
                    if (turn != _conversationTurn || IsDisposed) return;
                    _voiceLlmMs = watch.ElapsedMilliseconds;
                    _voiceError = error ?? "";
                    if (reply == null) { ShowAiUnavailable(error, speakReply, offlineText); return; }
                    _voiceTools = reply.Tools;
                    if (reply.UsedFallback && !String.IsNullOrWhiteSpace(reply.FallbackNotice))
                        AppendTranscript("Aegis", reply.FallbackNotice, Color.DarkOrange);
                    if (reply.Proposal != null)
                    {
                        CommandOutcome outcome;
                        long now = TimeUtil.Now();
                        _voiceIntent = reply.Proposal.Intent.ToString();
                        lock (_stateGate)
                        {
                            CommandOutcome baseOutcome = reply.Proposal.Intent == CommandIntent.StartFocus || reply.Proposal.Intent == CommandIntent.TakeBreak
                                ? ExecuteFocusIntentLocked(reply.Proposal, now)
                                : _conversation.Execute(_store.State, reply.Proposal, now, "ai");
                            outcome = FinishOutcomeLocked(baseOutcome, now, "ai", speakReply);
                            if (outcome.Success) _store.SaveState();
                        }
                        RememberDialogue(settings, question, outcome.Success ? "The user confirmed the proposed action." : "The proposed action was not applied.");
                        PresentOutcome(outcome, speakReply);
                        RefreshAll();
                        return;
                    }
                    RememberDialogue(settings, question, reply.Text);
                    AppendTranscript("Aegis (AI)", reply.Text, Color.DarkGreen);
                    SetStatus(reply.UsedFallback && !String.IsNullOrWhiteSpace(reply.FallbackNotice) ? reply.FallbackNotice : "AI reply received.");
                    _lastSpokenReply = ConversationSpeech(reply.Text);
                    SpeakReply(_lastSpokenReply, speakReply);
                })); }
                catch (InvalidOperationException) { }
            });
        }

        private void RememberDialogue(DeviceSettings settings, string question, string answer)
        {
            if (settings.LlmMinimalContext || !settings.LlmShareHistory) return;
            _dialogueHistory.Add(new DialogueMessage("user", question));
            _dialogueHistory.Add(new DialogueMessage("assistant", answer));
            if (_dialogueHistory.Count > 8) _dialogueHistory.RemoveRange(0, _dialogueHistory.Count - 8);
        }

        private void ShowAiUnavailable(string error, bool fromVoice, string offlineText)
        {
            _offlineTurn = true;
            if (offlineText != null)
            {
                long now = TimeUtil.Now();
                ParsedCommand fallback = _conversation.Parse(offlineText, now);
                if (fallback.Intent != CommandIntent.Unknown)
                {
                    AppendTranscript("Offline", error, UiTheme.Warn);
                    SetStatus("Offline · using local scheduling");
                    CommandOutcome outcome;
                    lock (_stateGate)
                    {
                        CommandOutcome local = fallback.Intent == CommandIntent.StartFocus || fallback.Intent == CommandIntent.TakeBreak
                            ? ExecuteFocusIntentLocked(fallback, now)
                            : _conversation.Execute(_store.State, fallback, now, "offline", _store.Device);
                        outcome = FinishOutcomeLocked(local, now, "offline", fromVoice);
                        if (outcome.Success) _store.SaveState();
                    }
                    PresentOutcome(outcome, fromVoice);
                    RefreshAll();
                    return;
                }
            }
            PresentOutcome(CommandProcessor.Failure(error + " I can still help with your schedule and tasks offline."), fromVoice);
        }

        private void StartCouncilWithLlm(string question, AegisState snapshot, bool fromVoice)
        {
            LlmClient llm;
            DeviceSettings privacy;
            bool useAi;
            lock (_stateGate)
            {
                llm = BuildLlmClientLocked();
                privacy = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(_store.Device));
                useAi = llm.IsConfigured && AiAssistance.ReserveRequest(_store.Device, TimeUtil.Now());
                if (useAi) _store.SaveDevice();
            }
            if (!useAi)
            {
                OnCouncilFinished(CouncilEngine.Decide(snapshot, question, TimeUtil.Now(), null, false), null, fromVoice);
                return;
            }
            SetStatus("Council is gathering the local voices and the optional AI advisor (" + llm.ModelName + ")...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                DecisionRecord record = null;
                try { record = CouncilEngine.Decide(snapshot, question, TimeUtil.Now(), llm, true, privacy); }
                catch (Exception exception) { error = exception.Message; }
                try { BeginInvoke(new Action(delegate { OnCouncilFinished(record, error, fromVoice); })); }
                catch (InvalidOperationException) { }
            });
        }

        private void OnCouncilFinished(DecisionRecord record, string error, bool fromVoice)
        {
            if (IsDisposed) return;
            if (error != null || record == null)
            {
                string message = "Council failed: " + (error ?? "unknown error") + ".";
                AppendTranscript("Aegis", message, Color.Firebrick);
                SetStatus(message);
                RefreshAll();
                return;
            }
            lock (_stateGate)
            {
                if (!_store.State.Decisions.Any(d => d.Id == record.Id)) _store.State.Decisions.Add(record);
                _store.SaveState();
            }
            string text = CouncilEngine.FormatDecision(record);
            AppendTranscript("Aegis", text, Color.Black);
            SetStatus("Council decision saved. Verdict: " + record.Verdict);
            _lastSpokenReply = "The Council recommends " + record.Verdict + ".";
            SpeakReply(_lastSpokenReply, fromVoice);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Briefings and reminders
        // ----------------------------------------------------------------------------------------
        private void ShowBriefing(BriefingKind kind)
        {
            Briefing briefing;
            lock (_stateGate) { briefing = BriefingEngine.Generate(_store.State, TimeUtil.Now(), kind); }
            AppendTranscript("Aegis — " + briefing.Title, briefing.Text, Color.Black);
            SetStatus(briefing.Title + " ready.");
            Speak(briefing.Spoken, true);
        }

        private void Timer_Tick(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            string trayTitle = null;
            string trayText = null;
            string speakText = null;
            string proactiveText = null;
            Briefing scheduledBriefing = null;
            bool dirtyState = false;
            bool dirtyDevice = false;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (_lastRecurrenceCheckAt == 0 || now - _lastRecurrenceCheckAt >= 1800000L)
                {
                    _lastRecurrenceCheckAt = now;
                    if (RecurrenceEngine.Materialize(_store.State, now, 7) > 0) dirtyState = true;
                    if (StateQuery.PruneOldActivities(_store.State, now) > 0) dirtyState = true;
                }
                if (FocusCoach.AutoResumeIfBreakEnded(_store.Device, now)) dirtyDevice = true;
                if (_store.Device.FocusState == "active")
                {
                    FocusOverrunAlert overrun = FocusCoach.OverrunCheck(_store.State, _store.Device, now);
                    if (overrun != null)
                    {
                        dirtyDevice = true;
                        proactiveText = overrun.Detail;
                        if (trayText == null) { trayTitle = "Aegis focus overrun"; trayText = overrun.Detail; }
                        if (speakText == null && _store.Device.SpeakReminders) speakText = overrun.Detail;
                    }
                }
                if (_store.Device.ActivityEnabled)
                {
                    if (_sampler.Sample(_store.State, _store.Device, now))
                    {
                        dirtyState = true;
                        dirtyDevice = true;
                    }
                    if (_sampler.CurrentApp.Length > 0 && !IsQuietHours(now, _store.Device))
                    {
                        long hourStart = now - (now % 3600000L);
                        int appMinutes = _store.State.Activities
                            .Where(a => !a.Deleted && a.DeviceId == _store.Device.DeviceId && a.StartedAt == hourStart
                                && String.Equals(a.Category, "distraction", StringComparison.OrdinalIgnoreCase)
                                && String.Equals(a.AppName, _sampler.CurrentApp, StringComparison.OrdinalIgnoreCase))
                            .Sum(a => Math.Max(0, a.Minutes));
                        DistractionIntervention intervention = DistractionPolicy.Evaluate(_store.State, _store.Device, now,
                            _sampler.CurrentApp, _sampler.CurrentContext, _sampler.CurrentCategory, appMinutes);
                        if (intervention.ShouldAlert)
                        {
                            dirtyDevice = true;
                            string msg = intervention.Message;
                            if (intervention.SuggestRestriction && !_store.Device.DistractionRestrictionEnabled)
                                msg += " You can enable optional focus restriction in Settings.";
                            proactiveText = msg;
                            if (trayText == null) { trayTitle = "Aegis focus check"; trayText = msg; }
                            if (speakText == null && intervention.Stage >= 3 && _store.Device.SpeakReminders) speakText = msg;
                            if (intervention.ApplyRestriction)
                                _sampler.MinimizeForegroundApp(intervention.AppName);
                        }
                    }
                }

                int lead = Math.Max(0, _store.State.Settings.ReminderLeadMinutes);
                List<TaskItem> dueReminders = _store.State.Tasks
                    .Where(t => t.IsOpen && t.DueAt > 0 && t.ReminderSentAt == 0 && t.DueAt - lead * 60000L <= now)
                    .OrderBy(t => t.DueAt)
                    .ToList();
                foreach (TaskItem task in dueReminders)
                {
                    task.ReminderSentAt = now;
                    task.UpdatedAt = now;
                    dirtyState = true;
                    string msg = "Reminder: '" + task.Title + "' is due " + TimeUtil.FormatDateTime(task.DueAt) + ".";
                    if (trayText == null) { trayTitle = "Aegis reminder"; trayText = msg; }
                    if (speakText == null && _store.Device.SpeakReminders) speakText = msg;
                }

                if (!IsQuietHours(now, _store.Device))
                {
                    BriefingKind? dueKind = BriefingEngine.DueScheduledBriefing(_store.State, _store.Device, now);
                    if (dueKind.HasValue)
                    {
                        scheduledBriefing = BriefingEngine.Generate(_store.State, now, dueKind.Value);
                        BriefingEngine.MarkDelivered(_store.Device, dueKind.Value, now);
                        dirtyDevice = true;
                        if (trayText == null)
                        {
                            trayTitle = "Aegis " + scheduledBriefing.Title;
                            trayText = scheduledBriefing.Title + " is ready. Open Aegis to read it.";
                        }
                        if (speakText == null) speakText = scheduledBriefing.Spoken;
                    }
                }

                if (_store.State.Settings.ProactiveReminders)
                {
                    string today = TimeUtil.DateKey(now);
                    if (_lastProactiveDate != today)
                    {
                        List<RiskWarning> risks = RiskEngine.DetectAll(_store.State, now, 7);
                        if (risks.Count > 0)
                        {
                            RiskWarning top = risks.OrderByDescending(r => r.Severity).First();
                            _lastProactiveDate = today;
                            _lastProactiveSignature = top.Kind + ":" + top.TargetId;
                            string msg = "Heads-up: " + top.Detail;
                            proactiveText = msg;
                            if (trayText == null) { trayTitle = "Aegis heads-up"; trayText = msg; }
                            if (speakText == null) speakText = msg;
                        }
                    }
                }

                // Autonomous secretary scan (calendar conflicts, freed blocks, pre-meeting briefings,
                // newly urgent deadlines, approaching neglect, recovery plans).
                if (_lastSecretaryScanAt == 0 || now - _lastSecretaryScanAt >= 900000L)
                {
                    _lastSecretaryScanAt = now;
                    string todayKey = TimeUtil.DateKey(now);
                    List<SecretarySignal> signals = SecretaryEngine.Scan(_store.State, now, _lastCalendarSnapshot);
                    foreach (SecretarySignal sig in signals.Where(s => s.Severity >= 2).Take(3))
                    {
                        string key = todayKey + "|" + sig.Kind + "|" + (String.IsNullOrEmpty(sig.TargetId) ? sig.Title : sig.TargetId);
                        if (_notifiedSecretaryKeys.Add(key))
                        {
                            string msg = sig.Title + ": " + sig.Detail + " " + sig.SuggestedAction;
                            if (proactiveText == null) proactiveText = msg;
                            if (trayText == null) { trayTitle = "Aegis secretary"; trayText = msg; }
                            if (speakText == null && _store.Device.SpeakReminders) speakText = msg;
                        }
                    }
                    _lastCalendarSnapshot = SnapshotCalendarEventsLocked(_store.State);
                }

                if (dirtyState) _store.SaveState();
                if (dirtyDevice) _store.SaveDevice();
            }

            if (scheduledBriefing != null)
            {
                AppendTranscript("Aegis — " + scheduledBriefing.Title + " (scheduled)", scheduledBriefing.Text, Color.Black);
                SetStatus(scheduledBriefing.Title + " delivered (scheduled).");
            }
            if (proactiveText != null) AppendTranscript("Aegis — heads-up", proactiveText, Color.DarkOrange);
            if (trayText != null && _tray != null)
            {
                try { _tray.ShowBalloonTip(8000, trayTitle, Truncate(trayText, 240), ToolTipIcon.Info); }
                catch (Exception) { }
            }
            if (speakText != null) Speak(speakText, false);
            if (dirtyState || dirtyDevice || scheduledBriefing != null || proactiveText != null) RefreshAll();
            else if (_focusLabel.Visible)
            {
                lock (_stateGate)
                {
                    long now = TimeUtil.Now();
                    RefreshFocusLocked(now);
                    RefreshCommitmentCountdown(now);
                }
            }

            // Automatic periodic LAN sync (when enabled + configured, with exponential backoff).
            long tickNow = TimeUtil.Now();
            bool shouldAutoSync = false;
            bool shouldAutoGoogle = false;
            lock (_stateGate)
            {
                if (_store.Device.AutoSyncEnabled && !_syncBusy
                    && !String.IsNullOrWhiteSpace(_store.Device.SyncPeerUrl)
                    && !String.IsNullOrEmpty(_store.Secrets.SyncPassphrase)
                    && tickNow >= _nextAutoSyncAt)
                {
                    shouldAutoSync = true;
                    _nextAutoSyncAt = tickNow + Math.Max(60, _store.Device.SyncIntervalMinutes * 60) * 1000L;
                }
                if (_store.Device.AutoGoogleSyncEnabled && !_googleBusy
                    && _store.Device.GoogleConnected
                    && tickNow >= _nextAutoGoogleSyncAt)
                {
                    shouldAutoGoogle = true;
                    _nextAutoGoogleSyncAt = tickNow + Math.Max(300, _store.Device.GoogleSyncIntervalMinutes * 60) * 1000L;
                }
            }
            if (shouldAutoSync) SyncNow();
            if (shouldAutoGoogle) SyncGoogle();
        }

        // ----------------------------------------------------------------------------------------
        // Settings, sync server, sync client
        // ----------------------------------------------------------------------------------------
        private void OpenSettings(string section = null)
        {
            CancelDialogue();
            _dialogueHistory.Clear();
            _followUpArmed = false;
            StopRecognition();
            using (SettingsForm form = new SettingsForm(_store, _stateGate, section))
            {
                if (form.ShowDialog(this) != DialogResult.OK) return;
            }
            UpdateSyncServer();
            _sampler.ResetCredit();
            LoadActivityControlsLocked();
            SetStatus("Settings saved.");
            RefreshAll();
        }

        private void UpdateSyncServer()
        {
            string pass;
            bool want;
            int port;
            lock (_stateGate)
            {
                pass = _store.Secrets.SyncPassphrase ?? "";
                want = _store.Device.SyncServerEnabled && pass.Length > 0;
                port = _store.Device.SyncPort;
            }
            bool runningOk = _syncServer != null && _syncServer.Running && _syncServer.Port == port && _syncPassphrase == pass;
            if (want && runningOk) return;
            if (_syncServer != null)
            {
                try { _syncServer.Stop(); _syncServer.Dispose(); }
                catch (Exception) { }
                _syncServer = null;
            }
            _syncPassphrase = pass;
            if (!want)
            {
                bool enabledNoPass = false;
                lock (_stateGate) { enabledNoPass = _store.Device.SyncServerEnabled && pass.Length == 0; }
                if (enabledNoPass) SetStatus("Sync server is enabled but has no passphrase. Set a sync passphrase in Settings > Sync.");
                return;
            }
            SyncServer server = new SyncServer(_store.Device.DeviceName, ProcessSyncEnvelope);
            server.Activity += delegate(string message)
            {
                try { _store.Log(message); }
                catch (Exception) { }
                PostStatus(message);
            };
            if (server.Start(port))
            {
                _syncServer = server;
                SetStatus("Sync server listening on port " + port + " (encrypted with your passphrase).");
            }
            else
            {
                string error = server.LastError;
                try { server.Dispose(); }
                catch (Exception) { }
                SetStatus("Sync server could not start on port " + port + ": " + error);
            }
        }

        /// <summary>Called by the background sync server. Decrypt/encrypt happen outside the state lock; merge/save inside it.</summary>
        private string ProcessSyncEnvelope(string body)
        {
            string pass;
            lock (_stateGate) { pass = _store.Secrets.SyncPassphrase ?? ""; }
            if (pass.Length == 0) throw new SyncAuthException("Sync is not configured on the host.");
            string response = SyncProtocol.ProcessEnvelope(_store, body, pass, _stateGate);
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(delegate { RefreshAll(); }));
            }
            catch (Exception) { }
            return response;
        }

        private void SyncNow()
        {
            if (_syncBusy)
            {
                Ui.Info(this, "A sync is already running. Please wait for it to finish.");
                return;
            }
            string url;
            string pass;
            AegisState snapshot;
            lock (_stateGate)
            {
                url = (_store.Device.SyncPeerUrl ?? "").Trim();
                pass = _store.Secrets.SyncPassphrase ?? "";
                snapshot = null;
            }
            if (url.Length == 0)
            {
                Ui.Info(this, "Enter the peer sync URL in Settings > Sync first, for example http://192.168.1.10:8765 (the Android device or the other PC).");
                return;
            }
            if (pass.Length == 0)
            {
                Ui.Info(this, "Set the sync passphrase in Settings > Sync first. Both devices must use the same passphrase.");
                return;
            }
            lock (_stateGate) { snapshot = SnapshotStateLocked(_store.State); }
            _syncBusy = true;
            SetStatus("Syncing with " + url + " ... encrypting and authenticating (PBKDF2, may take several seconds).");
            ThreadPool.QueueUserWorkItem(delegate
            {
                AegisState merged = null;
                string error = null;
                try { merged = SyncClient.SyncWithPeer(url, snapshot, pass, 120000); }
                catch (Exception exception) { error = exception.Message; }
                try { BeginInvoke(new Action(delegate { OnSyncFinished(url, merged, error); })); }
                catch (Exception) { }
            });
        }

        private void OnSyncFinished(string url, AegisState merged, string error)
        {
            if (IsDisposed) return;
            _syncBusy = false;
            if (error != null || merged == null)
            {
                string failure = "Sync failed: " + (error ?? "unknown error");
                lock (_stateGate)
                {
                    _store.Device.LastSyncError = error ?? "unknown error";
                    _store.SaveDevice();
                }
                _nextAutoSyncAt = TimeUtil.Now() + Math.Min(3600, _autoSyncBackoffSeconds) * 1000L;
                _autoSyncBackoffSeconds = Math.Min(3600, _autoSyncBackoffSeconds * 2);
                SetStatus(failure);
                AppendTranscript("Aegis", failure, Color.Firebrick);
                RefreshAll();
                return;
            }
            _autoSyncBackoffSeconds = 60;
            int changes;
            lock (_stateGate)
            {
                changes = StateMerger.Merge(_store.State, merged);
                _store.Device.LastSyncAt = TimeUtil.Now();
                _store.Device.LastSyncError = "";
                _store.SaveState();
                _store.SaveDevice();
            }
            string message = "Sync with " + url + " finished (" + changes + " change" + (changes == 1 ? "" : "s") + " applied).";
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Google Calendar (read-only OAuth + import)
        // ----------------------------------------------------------------------------------------
        private void ConnectGoogle()
        {
            if (_googleBusy)
            {
                Ui.Info(this, "A Google Calendar operation is already running. Please wait.");
                return;
            }
            string clientId;
            string clientSecret;
            string calendarId;
            lock (_stateGate)
            {
                clientId = (_store.Device.GoogleClientId ?? "").Trim();
                clientSecret = _store.Secrets.GoogleClientSecret ?? "";
                calendarId = String.IsNullOrWhiteSpace(_store.Device.GoogleCalendarId) ? "primary" : _store.Device.GoogleCalendarId.Trim();
            }
            if (clientId.Length == 0 || clientSecret.Length == 0)
            {
                OpenSettings("Calendar");
                lock (_stateGate)
                {
                    clientId = (_store.Device.GoogleClientId ?? "").Trim();
                    clientSecret = _store.Secrets.GoogleClientSecret ?? "";
                    calendarId = _store.Device.GoogleCalendarId;
                }
                if (clientId.Length == 0 || clientSecret.Length == 0) return;
            }
            if (MessageBox.Show(this, "Aegis will open your default browser to ask for read-only access to your Google Calendar. The sign-in redirect is received only on 127.0.0.1 on this PC. Continue?", "Connect Google Calendar", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            int pastDays, futureDays;
            lock (_stateGate)
            {
                pastDays = _store.State.Settings.CalendarPastDays;
                futureDays = _store.State.Settings.CalendarFutureDays;
            }
            _googleBusy = true;
            SetStatus("Waiting for Google sign-in in your browser...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GoogleEvent> fetched = null;
                GoogleTokenResult connectedTokens = null;
                long windowStart = 0;
                long windowEnd = 0;
                string error = null;
                try
                {
                    using (LoopbackOAuthListener listener = new LoopbackOAuthListener())
                    {
                        string expectedState = Guid.NewGuid().ToString("N");
                        string codeVerifier = GoogleCalendarClient.GenerateCodeVerifier();
                        string codeChallenge = GoogleCalendarClient.ComputeCodeChallengeS256(codeVerifier);
                        string authUrl = GoogleCalendarClient.BuildAuthUrl(clientId, listener.RedirectUri, expectedState, codeChallenge);
                        try { Process.Start(authUrl); }
                        catch (Exception exception) { throw new GoogleCalendarException("Could not open the default browser: " + exception.Message); }
                        GoogleOAuthResult oauth = listener.WaitForCode(180000);
                        if (!String.IsNullOrEmpty(oauth.Error)) throw new GoogleCalendarException("Google sign-in was refused (" + oauth.Error + ").");
                        if (oauth.State != expectedState) throw new GoogleCalendarException("The sign-in response did not match this request. Please try again.");
                        long now = TimeUtil.Now();
                        GoogleTokenResult token = GoogleCalendarClient.ExchangeCode(clientId, clientSecret, oauth.Code, listener.RedirectUri, now, codeVerifier);
                        if (String.IsNullOrWhiteSpace(token.RefreshToken))
                            throw new GoogleCalendarException("Google did not grant offline access. Reconnect and approve the Calendar consent request.");
                        windowStart = now - pastDays * DayMs;
                        windowEnd = now + futureDays * DayMs;
                        fetched = GoogleCalendarClient.FetchEvents(token.AccessToken, calendarId, windowStart, windowEnd);
                        connectedTokens = token;
                    }
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                }
                try { BeginInvoke(new Action(delegate { OnGoogleFinished(clientId, calendarId, fetched, windowStart, windowEnd, error, "Connected to Google Calendar.", connectedTokens); })); }
                catch (Exception) { }
            });
        }

        private void SyncGoogle()
        {
            if (_googleBusy)
            {
                Ui.Info(this, "A Google Calendar operation is already running. Please wait.");
                return;
            }
            string clientId;
            string clientSecret;
            string calendarId;
            string accessToken;
            string refreshToken;
            bool needsRefresh;
            lock (_stateGate)
            {
                if (!_store.Device.GoogleConnected)
                {
                    Ui.Info(this, "Google Calendar is not connected. Press Connect Google first after entering your OAuth client ID and secret in Settings > Calendar.");
                    return;
                }
                clientId = (_store.Device.GoogleClientId ?? "").Trim();
                clientSecret = _store.Secrets.GoogleClientSecret ?? "";
                calendarId = String.IsNullOrWhiteSpace(_store.Device.GoogleCalendarId) ? "primary" : _store.Device.GoogleCalendarId.Trim();
                accessToken = _store.Secrets.GoogleAccessToken ?? "";
                refreshToken = _store.Secrets.GoogleRefreshToken ?? "";
                needsRefresh = GoogleCalendarClient.NeedsRefresh(_store.Secrets, TimeUtil.Now());
            }
            if (refreshToken.Length == 0)
            {
                Ui.Info(this, "Google is marked connected but no refresh token is stored. Press Disconnect Google and then Connect Google again.");
                return;
            }
            int pastDays, futureDays;
            lock (_stateGate)
            {
                pastDays = _store.State.Settings.CalendarPastDays;
                futureDays = _store.State.Settings.CalendarFutureDays;
            }
            _googleBusy = true;
            SetStatus("Syncing Google Calendar...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<GoogleEvent> fetched = null;
                long windowStart = 0;
                long windowEnd = 0;
                string error = null;
                try
                {
                    long now = TimeUtil.Now();
                    string token = accessToken;
                    if (needsRefresh || token.Length == 0)
                    {
                        GoogleTokenResult refreshed = GoogleCalendarClient.RefreshAccessToken(clientId, clientSecret, refreshToken, now);
                        token = refreshed.AccessToken;
                        lock (_stateGate)
                        {
                            _store.Secrets.GoogleAccessToken = refreshed.AccessToken;
                            if (!String.IsNullOrEmpty(refreshed.RefreshToken)) _store.Secrets.GoogleRefreshToken = refreshed.RefreshToken;
                            _store.Secrets.GoogleTokenExpiresAt = refreshed.ExpiresAt;
                            _store.SaveSecrets();
                        }
                    }
                    windowStart = now - pastDays * DayMs;
                    windowEnd = now + futureDays * DayMs;
                    fetched = GoogleCalendarClient.FetchEvents(token, calendarId, windowStart, windowEnd);
                }
                catch (Exception exception)
                {
                    error = exception.Message;
                }
                try { BeginInvoke(new Action(delegate { OnGoogleFinished(clientId, calendarId, fetched, windowStart, windowEnd, error, "Google Calendar synced."); })); }
                catch (Exception) { }
            });
        }

        private void OnGoogleFinished(string clientId, string calendarId, List<GoogleEvent> fetched, long windowStart, long windowEnd,
            string error, string successPrefix, GoogleTokenResult connectedTokens = null)
        {
            if (IsDisposed) return;
            _googleBusy = false;
            if (error != null || fetched == null)
            {
                string failure = "Google Calendar: " + (error ?? "no data returned");
                lock (_stateGate)
                {
                    _store.Device.LastGoogleSyncError = failure;
                    _store.SaveDevice();
                }
                SetStatus(failure);
                AppendTranscript("Aegis", failure, Color.Firebrick);
                RefreshAll();
                return;
            }
            int changed;
            List<SecretarySignal> postSyncSignals = new List<SecretarySignal>();
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                List<CalendarEvent> previousEvents = SnapshotCalendarEventsLocked(_store.State);
                if (!String.Equals(clientId, _store.Device.GoogleClientId, StringComparison.Ordinal)
                    || !String.Equals(calendarId, _store.Device.GoogleCalendarId, StringComparison.Ordinal))
                {
                    SetStatus("Calendar settings changed during synchronization. Sync again.");
                    return;
                }
                if (connectedTokens != null)
                {
                    _store.Secrets.GoogleAccessToken = connectedTokens.AccessToken;
                    _store.Secrets.GoogleRefreshToken = connectedTokens.RefreshToken;
                    _store.Secrets.GoogleTokenExpiresAt = connectedTokens.ExpiresAt;
                    _store.SaveSecrets();
                }
                changed = GoogleCalendarSync.Apply(_store.State, fetched, calendarId, now, windowStart, windowEnd);
                _store.Device.GoogleConnected = true;
                _store.Device.LastGoogleSyncAt = now;
                _store.Device.LastGoogleSyncError = "";
                _store.SaveState();
                _store.SaveDevice();
                postSyncSignals = SecretaryEngine.Scan(_store.State, now, previousEvents);
                _lastCalendarSnapshot = SnapshotCalendarEventsLocked(_store.State);
            }
            string message = successPrefix + " " + fetched.Count + " event(s) in the configured window, " + changed + " change(s) applied."
                + (postSyncSignals.Count > 0 ? " " + postSyncSignals.Count + " secretary signal(s) detected." : "");
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
            foreach (SecretarySignal sig in postSyncSignals.Where(s => s.Severity >= 2).Take(3))
            {
                AppendTranscript("Aegis — secretary", sig.Title + ": " + sig.Detail + " " + sig.SuggestedAction, Color.DarkOrange);
            }
            RefreshAll();
        }

        private static List<CalendarEvent> SnapshotCalendarEventsLocked(AegisState state)
        {
            return state.Events.Select(e => new CalendarEvent
            {
                Id = e.Id,
                Title = e.Title,
                StartAt = e.StartAt,
                EndAt = e.EndAt,
                AllDay = e.AllDay,
                Busy = e.Busy,
                Deleted = e.Deleted
            }).ToList();
        }

        private void ShowSimulationDialog()
        {
            string title;
            if (!TextPromptDialog.Ask(this, "What-if simulation", "Proposed commitment title:", "New project", false, out title)) return;
            string minsRaw;
            if (!TextPromptDialog.Ask(this, "What-if simulation", "Total estimated minutes over the next 7 days:", "180", false, out minsRaw)) return;
            int mins;
            if (!Int32.TryParse(minsRaw.Trim(), out mins) || mins < 15) mins = 120;
            SimulationResult sim;
            lock (_stateGate)
            {
                sim = SimulationEngine.Evaluate(_store.State, new SimulationScenario
                {
                    Kind = "add_project",
                    Title = String.IsNullOrWhiteSpace(title) ? "Proposed commitment" : title.Trim(),
                    AddedMinutes = mins
                }, TimeUtil.Now());
            }
            AppendTranscript("Aegis — simulation", sim.Summary, sim.Feasible ? Color.DarkGreen : Color.DarkOrange);
            Ui.Info(this, sim.Summary);
        }

        private void ShowAdaptiveDialog()
        {
            AdaptiveProfile profile;
            lock (_stateGate) { profile = AdaptiveEngine.Compute(_store.State, TimeUtil.Now()); }
            string msg = "Confidence: " + profile.Confidence + " (n=" + profile.SampleCount + ")" + Environment.NewLine
                + "Estimate multiplier: ×" + profile.EstimateMultiplier + Environment.NewLine
                + "Completion rate: " + ((int)Math.Round(profile.CompletionRate * 100)) + "%" + Environment.NewLine
                + "Suggested daily capacity: " + profile.SuggestedDailyCapacityMinutes + " min" + Environment.NewLine
                + "Suggested buffer: " + profile.SuggestedBufferMinutes + " min" + Environment.NewLine + Environment.NewLine
                + String.Join(Environment.NewLine, profile.Notes.Select(n => "• " + n).ToArray());
            Ui.Info(this, msg);
        }

        private void DisconnectGoogle()
        {
            if (MessageBox.Show(this, "Disconnect Google Calendar? Imported Google events on this PC are kept but will no longer update. You can reconnect later.", "Disconnect Google", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                _store.Device.GoogleConnected = false;
                _store.Secrets.GoogleAccessToken = "";
                _store.Secrets.GoogleRefreshToken = "";
                _store.Secrets.GoogleTokenExpiresAt = 0;
                _store.SaveDevice();
                _store.SaveSecrets();
            }
            SetStatus("Google Calendar disconnected.");
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Backup / restore and roadmap import
        // ----------------------------------------------------------------------------------------
        private void BackupRestore()
        {
            if (_backupBusy)
            {
                Ui.Info(this, "A backup or restore is already in progress.");
                return;
            }
            DialogResult choice = MessageBox.Show(this, "Backup / restore\n\nYes = export an encrypted backup file\nNo = import (restore) a backup file\nCancel = go back", "Backup / restore", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (choice == DialogResult.Cancel) return;
            if (choice == DialogResult.Yes) ExportBackup();
            else ImportBackup();
        }

        private void ExportBackup()
        {
            string pass;
            if (!BackupDialog.Ask(this, true, out pass)) return;
            string path;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "Save encrypted Aegis backup";
                dialog.Filter = "Aegis backup (*.aegisbackup)|*.aegisbackup|All files (*.*)|*.*";
                dialog.FileName = "aegis-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".aegisbackup";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }
            string payloadJson;
            lock (_stateGate)
            {
                BackupPayload payload = new BackupPayload();
                payload.State = _store.State;
                payload.Device = _store.Device;
                payloadJson = LocalStore.Serialize(payload);
            }
            _backupBusy = true;
            SetStatus("Encrypting backup (PBKDF2-HMAC-SHA1, 120000 iterations). This can take several seconds...");
            string capturedPath = path;
            ThreadPool.QueueUserWorkItem(delegate
            {
                string error = null;
                try
                {
                    string envelope = SyncCodec.Encrypt(payloadJson, pass);
                    File.WriteAllText(capturedPath, envelope, new UTF8Encoding(false));
                }
                catch (Exception exception) { error = exception.Message; }
                try { BeginInvoke(new Action(delegate { OnBackupExported(capturedPath, error); })); }
                catch (Exception) { }
            });
        }

        private void OnBackupExported(string path, string error)
        {
            if (IsDisposed) return;
            _backupBusy = false;
            if (error != null)
            {
                string failure = "Backup failed: " + error;
                SetStatus(failure);
                AppendTranscript("Aegis", failure, Color.Firebrick);
                return;
            }
            string message = "Encrypted backup saved to " + path + ". Keep the passphrase safe: it cannot be recovered. API keys and tokens are never exported.";
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
        }

        private void ImportBackup()
        {
            string pass;
            if (!BackupDialog.Ask(this, false, out pass)) return;
            string path;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Open encrypted Aegis backup";
                dialog.Filter = "Aegis backup (*.aegisbackup)|*.aegisbackup|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }
            string envelope;
            try { envelope = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception exception)
            {
                Ui.Info(this, "Could not read the backup file: " + exception.Message);
                return;
            }
            if (MessageBox.Show(this, "Importing replaces the shared data and most settings on this PC with the backup contents. The current files are kept as state.json.bak / local.json.bak. Continue?", "Import backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            _backupBusy = true;
            SetStatus("Decrypting and verifying backup (PBKDF2-HMAC-SHA1, 120000 iterations)...");
            ThreadPool.QueueUserWorkItem(delegate
            {
                BackupPayload payload = null;
                string error = null;
                try
                {
                    string plain = SyncCodec.Decrypt(envelope, pass);
                    payload = LocalStore.Deserialize<BackupPayload>(plain);
                    if (payload == null || payload.State == null) throw new InvalidOperationException("The file did not contain Aegis state.");
                }
                catch (SyncAuthException) { error = "Wrong passphrase, or the backup file was altered or corrupted."; }
                catch (Exception exception) { error = exception.Message; }
                try { BeginInvoke(new Action(delegate { OnBackupImported(payload, error); })); }
                catch (Exception) { }
            });
        }

        private void OnBackupImported(BackupPayload payload, string error)
        {
            if (IsDisposed) return;
            _backupBusy = false;
            if (error != null || payload == null)
            {
                string failure = "Backup import failed: " + (error ?? "no data");
                SetStatus(failure);
                AppendTranscript("Aegis", failure, Color.Firebrick);
                return;
            }
            try
            {
                lock (_stateGate) { _store.ApplyBackupPayload(payload); }
            }
            catch (Exception exception)
            {
                string failure = "Backup import failed: " + exception.Message;
                SetStatus(failure);
                AppendTranscript("Aegis", failure, Color.Firebrick);
                return;
            }
            UpdateSyncServer();
            _sampler.ResetCredit();
            LoadActivityControlsLocked();
            string message = "Backup imported. Data and settings restored; Google is disconnected and must be reconnected from the Calendar tab if needed.";
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
            RefreshAll();
        }

        private void ImportRoadmap()
        {
            string path;
            using (OpenFileDialog dialog = new OpenFileDialog())
            {
                dialog.Title = "Import a roadmap, checklist or notes file";
                dialog.Filter = "Text or Markdown (*.md;*.txt;*.markdown)|*.md;*.txt;*.markdown|All files (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                path = dialog.FileName;
            }
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch (Exception exception)
            {
                Ui.Info(this, "Could not read the file: " + exception.Message);
                return;
            }
            long now = TimeUtil.Now();
            ImportResult parsed = ImportParser.Parse(text, now);
            if (parsed.Tasks.Count == 0)
            {
                Ui.Info(this, "No tasks were found. Use Markdown checklists (- [ ] task), bullet or numbered lists, or roadmap headings (Week 1, Phase 2) with hints such as (45 min), due 2027-01-10, by Friday, (high priority).");
                return;
            }
            StringBuilder preview = new StringBuilder();
            preview.AppendLine("Project: " + parsed.ProjectTitle);
            preview.AppendLine("Tasks found: " + parsed.Tasks.Count + " (" + parsed.Tasks.Count(t => t.Completed) + " already completed)");
            foreach (ImportedTask task in parsed.Tasks.Take(12))
            {
                preview.AppendLine("  - " + task.Title
                    + (task.EstimateMinutes > 0 ? " [" + task.EstimateMinutes + " min]" : "")
                    + (task.DueAt > 0 ? " due " + TimeUtil.FormatDate(task.DueAt) : "")
                    + (task.Importance != 3 ? " importance " + task.Importance : ""));
            }
            if (parsed.Tasks.Count > 12) preview.AppendLine("  ... and " + (parsed.Tasks.Count - 12) + " more");
            if (parsed.Warnings.Count > 0) preview.AppendLine("Warnings: " + parsed.Warnings.Count);
            preview.AppendLine();
            preview.AppendLine("Import these into project '" + parsed.ProjectTitle + "'? Duplicate titles already in that project are skipped.");
            if (MessageBox.Show(this, preview.ToString(), "Import roadmap", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            ImportApplicationResult applied;
            lock (_stateGate)
            {
                applied = ImportParser.Apply(_store.State, parsed, now, "import");
                _store.SaveState();
            }
            string message = "Imported into '" + applied.ProjectTitle + "': " + applied.TasksAdded + " task(s) added, " + applied.SkippedDuplicates + " duplicate(s) skipped" + (applied.CreatedProject ? ", project created" : "") + ".";
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Tasks tab handlers
        // ----------------------------------------------------------------------------------------
        private void AddTask()
        {
            TaskItem task = new TaskItem();
            AegisState snapshot;
            lock (_stateGate) { snapshot = SnapshotStateLocked(_store.State); }
            if (!TaskEditDialog.Edit(this, snapshot, task, true)) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (task.CreatedAt == 0) task.CreatedAt = now;
                task.UpdatedAt = now;
                task.Source = "manual";
                _store.State.Tasks.Add(task);
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Added task '" + task.Title + "'" + (task.DueAt > 0 ? ", due " + TimeUtil.FormatDateTime(task.DueAt) : "") + ".", Color.Black);
            SetStatus("Task added.");
            RefreshAll();
        }

        private void EditTask()
        {
            TaskItem selected = SelectedTag<TaskItem>(_taskList);
            if (selected == null)
            {
                Ui.Info(this, "Select a task first.");
                return;
            }
            AegisState snapshot;
            lock (_stateGate) { snapshot = SnapshotStateLocked(_store.State); }
            if (!TaskEditDialog.Edit(this, snapshot, selected, false)) return;
            lock (_stateGate)
            {
                int index = _store.State.Tasks.FindIndex(t => t.Id == selected.Id);
                if (index >= 0 && !Object.ReferenceEquals(_store.State.Tasks[index], selected))
                    _store.State.Tasks[index] = selected;
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Updated task '" + selected.Title + "'.", Color.Black);
            SetStatus("Task updated.");
            RefreshAll();
        }

        private void ToggleTaskDone()
        {
            TaskItem selected = SelectedTag<TaskItem>(_taskList);
            if (selected == null)
            {
                Ui.Info(this, "Select a task first.");
                return;
            }
            CommandOutcome outcome = null;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                TaskItem task = _store.State.Tasks.FirstOrDefault(t => t.Id == selected.Id);
                if (task != null && task.IsOpen)
                {
                    ParsedCommand pending = new ParsedCommand();
                    pending.Intent = CommandIntent.CompleteTask;
                    pending.TargetId = task.Id;
                    pending.TargetType = "task";
                    pending.TargetTitle = task.Title;
                    outcome = CommandProcessor.Confirm(_store.State, pending, true, now, "ui");
                    _store.SaveState();
                }
                else if (task != null)
                {
                    task.Status = "open";
                    task.CompletedAt = 0;
                    task.ReminderSentAt = 0;
                    task.UpdatedAt = now;
                    _store.SaveState();
                    outcome = CommandProcessor.Success("Reopened '" + task.Title + "'.");
                }
            }
            ShowOutcomeNoVoice(outcome);
            RefreshAll();
        }

        private void DeleteTask()
        {
            TaskItem selected = SelectedTag<TaskItem>(_taskList);
            if (selected == null)
            {
                Ui.Info(this, "Select a task first.");
                return;
            }
            if (MessageBox.Show(this, "Delete task '" + selected.Title + "'? This deletion syncs to your other devices.", "Delete task", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                TaskItem task = _store.State.Tasks.FirstOrDefault(t => t.Id == selected.Id);
                if (task != null)
                {
                    task.Deleted = true;
                    task.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            AppendTranscript("Aegis", "Deleted task '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void LogTaskWork()
        {
            TaskItem selected = SelectedTag<TaskItem>(_taskList);
            if (selected == null)
            {
                Ui.Info(this, "Select a task first, then choose how many minutes to log.");
                return;
            }
            int minutes = (int)_logMinutes.Value;
            CommandOutcome outcome;
            lock (_stateGate)
            {
                outcome = CommandProcessor.LogManualProgress(_store.State, "task", selected.Id, minutes, "", TimeUtil.Now(), "ui");
                _store.SaveState();
            }
            ShowOutcomeNoVoice(outcome);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Projects & Goals handlers
        // ----------------------------------------------------------------------------------------
        private void AddProject()
        {
            ProjectItem project = new ProjectItem();
            AegisState snapshot;
            lock (_stateGate) { snapshot = SnapshotStateLocked(_store.State); }
            if (!ProjectEditDialog.Edit(this, snapshot, project, true)) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (project.CreatedAt == 0) project.CreatedAt = now;
                project.UpdatedAt = now;
                _store.State.Projects.Add(project);
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Added project '" + project.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void EditProject()
        {
            ProjectItem selected = SelectedTag<ProjectItem>(_projectList);
            if (selected == null) { Ui.Info(this, "Select a project first."); return; }
            AegisState snapshot;
            lock (_stateGate) { snapshot = SnapshotStateLocked(_store.State); }
            if (!ProjectEditDialog.Edit(this, snapshot, selected, false)) return;
            lock (_stateGate)
            {
                int index = _store.State.Projects.FindIndex(p => p.Id == selected.Id);
                if (index >= 0 && !Object.ReferenceEquals(_store.State.Projects[index], selected))
                    _store.State.Projects[index] = selected;
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Updated project '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void CompleteProject()
        {
            ProjectItem selected = SelectedTag<ProjectItem>(_projectList);
            if (selected == null) { Ui.Info(this, "Select a project first."); return; }
            if (MessageBox.Show(this, "Mark project '" + selected.Title + "' complete? Open tasks inside it are left unchanged.", "Complete project", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                ProjectItem project = _store.State.Projects.FirstOrDefault(p => p.Id == selected.Id);
                if (project != null)
                {
                    project.Status = "completed";
                    project.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            AppendTranscript("Aegis", "Completed project '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void DeleteProject()
        {
            ProjectItem selected = SelectedTag<ProjectItem>(_projectList);
            if (selected == null) { Ui.Info(this, "Select a project first."); return; }
            if (MessageBox.Show(this, "Delete project '" + selected.Title + "'? Tasks inside it are kept but lose their project link on this device after sync.", "Delete project", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                ProjectItem project = _store.State.Projects.FirstOrDefault(p => p.Id == selected.Id);
                if (project != null) { project.Deleted = true; project.UpdatedAt = now; }
                foreach (TaskItem task in _store.State.Tasks.Where(t => t.ProjectId == selected.Id))
                {
                    task.ProjectId = "";
                    task.UpdatedAt = now;
                }
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Deleted project '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void LogProjectWork()
        {
            ProjectItem selected = SelectedTag<ProjectItem>(_projectList);
            if (selected == null) { Ui.Info(this, "Select a project first."); return; }
            CommandOutcome outcome;
            lock (_stateGate)
            {
                outcome = CommandProcessor.LogManualProgress(_store.State, "project", selected.Id, 30, "", TimeUtil.Now(), "ui");
                _store.SaveState();
            }
            ShowOutcomeNoVoice(outcome);
            RefreshAll();
        }

        private void AddGoal()
        {
            GoalItem goal = new GoalItem();
            if (!GoalEditDialog.Edit(this, goal, true)) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (goal.CreatedAt == 0) goal.CreatedAt = now;
                goal.UpdatedAt = now;
                _store.State.Goals.Add(goal);
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Added goal '" + goal.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void EditGoal()
        {
            GoalItem selected = SelectedTag<GoalItem>(_goalList);
            if (selected == null) { Ui.Info(this, "Select a goal first."); return; }
            if (!GoalEditDialog.Edit(this, selected, false)) return;
            lock (_stateGate)
            {
                int index = _store.State.Goals.FindIndex(g => g.Id == selected.Id);
                if (index >= 0 && !Object.ReferenceEquals(_store.State.Goals[index], selected))
                    _store.State.Goals[index] = selected;
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Updated goal '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void CompleteGoal()
        {
            GoalItem selected = SelectedTag<GoalItem>(_goalList);
            if (selected == null) { Ui.Info(this, "Select a goal first."); return; }
            if (MessageBox.Show(this, "Mark goal '" + selected.Title + "' complete?", "Complete goal", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                GoalItem goal = _store.State.Goals.FirstOrDefault(g => g.Id == selected.Id);
                if (goal != null)
                {
                    goal.Status = "completed";
                    goal.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            AppendTranscript("Aegis", "Completed goal '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void DeleteGoal()
        {
            GoalItem selected = SelectedTag<GoalItem>(_goalList);
            if (selected == null) { Ui.Info(this, "Select a goal first."); return; }
            if (MessageBox.Show(this, "Delete goal '" + selected.Title + "'? Linked projects and tasks are kept.", "Delete goal", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                GoalItem goal = _store.State.Goals.FirstOrDefault(g => g.Id == selected.Id);
                if (goal != null) { goal.Deleted = true; goal.UpdatedAt = now; }
                foreach (ProjectItem project in _store.State.Projects.Where(p => p.GoalId == selected.Id))
                {
                    project.GoalId = "";
                    project.UpdatedAt = now;
                }
                foreach (TaskItem task in _store.State.Tasks.Where(t => t.GoalId == selected.Id))
                {
                    task.GoalId = "";
                    task.UpdatedAt = now;
                }
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Deleted goal '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Calendar handlers
        // ----------------------------------------------------------------------------------------
        private void AddEvent()
        {
            CalendarEvent calendarEvent = new CalendarEvent();
            calendarEvent.Source = "manual";
            if (!EventEditDialog.Edit(this, calendarEvent, true)) return;
            lock (_stateGate)
            {
                _store.State.Events.Add(calendarEvent);
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Added calendar event '" + calendarEvent.Title + "' starting " + TimeUtil.FormatDateTime(calendarEvent.StartAt) + ".", Color.Black);
            RefreshAll();
        }

        private void EditEvent()
        {
            CalendarEvent selected = SelectedTag<CalendarEvent>(_eventList);
            if (selected == null) { Ui.Info(this, "Select an event first."); return; }
            if (String.Equals(selected.Source, GoogleCalendarSync.SourceName, StringComparison.OrdinalIgnoreCase))
            {
                Ui.Info(this, "Google Calendar events are read-only in Aegis (only read-only calendar access is requested). Edit or delete the event in Google Calendar and press Sync Google; removed events are cleared from the plan automatically.");
                return;
            }
            if (!EventEditDialog.Edit(this, selected, false)) return;
            lock (_stateGate)
            {
                int index = _store.State.Events.FindIndex(e => e.Id == selected.Id);
                if (index >= 0 && !Object.ReferenceEquals(_store.State.Events[index], selected))
                    _store.State.Events[index] = selected;
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Updated event '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void DeleteEvent()
        {
            CalendarEvent selected = SelectedTag<CalendarEvent>(_eventList);
            if (selected == null) { Ui.Info(this, "Select an event first."); return; }
            if (String.Equals(selected.Source, GoogleCalendarSync.SourceName, StringComparison.OrdinalIgnoreCase))
            {
                Ui.Info(this, "Google Calendar events are read-only in Aegis. Delete the event in Google Calendar and press Sync Google; Aegis will remove it automatically.");
                return;
            }
            if (MessageBox.Show(this, "Delete event '" + selected.Title + "'?", "Delete event", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                CalendarEvent calendarEvent = _store.State.Events.FirstOrDefault(e => e.Id == selected.Id);
                if (calendarEvent != null)
                {
                    calendarEvent.Deleted = true;
                    calendarEvent.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            AppendTranscript("Aegis", "Deleted event '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Memory handlers
        // ----------------------------------------------------------------------------------------
        private void AddMemory()
        {
            MemoryItem memory = new MemoryItem();
            if (!MemoryEditDialog.Edit(this, memory, true)) return;
            lock (_stateGate)
            {
                _store.State.Memories.Add(memory);
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Remembered: '" + memory.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void EditMemory()
        {
            MemoryItem selected = SelectedTag<MemoryItem>(_memoryList);
            if (selected == null) { Ui.Info(this, "Select a memory first."); return; }
            if (!MemoryEditDialog.Edit(this, selected, false)) return;
            lock (_stateGate)
            {
                int index = _store.State.Memories.FindIndex(m => m.Id == selected.Id);
                if (index >= 0 && !Object.ReferenceEquals(_store.State.Memories[index], selected))
                    _store.State.Memories[index] = selected;
                _store.SaveState();
            }
            AppendTranscript("Aegis", "Updated memory '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        private void TogglePinMemory()
        {
            MemoryItem selected = SelectedTag<MemoryItem>(_memoryList);
            if (selected == null) { Ui.Info(this, "Select a memory first."); return; }
            lock (_stateGate)
            {
                MemoryItem memory = _store.State.Memories.FirstOrDefault(m => m.Id == selected.Id);
                if (memory != null)
                {
                    memory.Pinned = !memory.Pinned;
                    memory.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            RefreshAll();
        }

        private void DeleteMemory()
        {
            MemoryItem selected = SelectedTag<MemoryItem>(_memoryList);
            if (selected == null) { Ui.Info(this, "Select a memory first."); return; }
            if (MessageBox.Show(this, "Forget memory '" + selected.Title + "'? This deletion syncs to your other devices.", "Forget memory", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                MemoryItem memory = _store.State.Memories.FirstOrDefault(m => m.Id == selected.Id);
                if (memory != null)
                {
                    memory.Deleted = true;
                    memory.UpdatedAt = TimeUtil.Now();
                    _store.SaveState();
                }
            }
            AppendTranscript("Aegis", "Forgot memory '" + selected.Title + "'.", Color.Black);
            RefreshAll();
        }

        // ----------------------------------------------------------------------------------------
        // Activity tab handlers
        // ----------------------------------------------------------------------------------------
        private void LoadActivityControlsLocked()
        {
            _activityEnabled.Checked = _store.Device.ActivityEnabled;
            _activitySeconds.Value = Math.Max(15, Math.Min(300, _store.Device.ActivitySampleSeconds));
            _activityRules.Text = ActivityClassifier.FormatRules(_store.State.Settings.ActivityRules);
        }

        private void SaveActivitySettings()
        {
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                List<ActivityRule> rules = ActivityClassifier.ParseRules(_activityRules.Text);
                _store.Device.ActivityEnabled = _activityEnabled.Checked;
                _store.Device.ActivitySampleSeconds = Math.Max(15, Math.Min(300, (int)_activitySeconds.Value));
                _store.Device.LastActivitySampleAt = 0;
                _store.State.Settings.ActivityRules = rules;
                _store.State.Settings.UpdatedAt = now;
                _store.SaveState();
                _store.SaveDevice();
            }
            _sampler.ResetCredit();
            string message = _activityEnabled.Checked
                ? "Activity tracking enabled on this PC. Only app names, categories and whole minutes are stored; the Aegis window and idle time are skipped."
                : "Activity tracking disabled on this PC.";
            SetStatus(message);
            AppendTranscript("Aegis", message, Color.DarkSlateBlue);
            RefreshAll();
        }

        private void ClearActivityHistory()
        {
            if (MessageBox.Show(this, "Delete all stored activity records? Devices you sync with will also receive the deletions on the next sync.", "Clear activity history", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                foreach (ActivityRecord record in _store.State.Activities.Where(a => !a.Deleted))
                {
                    record.Deleted = true;
                    record.UpdatedAt = now;
                }
                _store.SaveState();
            }
            SetStatus("Activity history cleared.");
            RefreshAll();
        }
    }
}
