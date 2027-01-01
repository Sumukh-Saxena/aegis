using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>
    /// All Aegis settings in one dialog. Edits happen on copies and are committed atomically on OK while
    /// holding the caller's state lock, so cancelling never leaves half-applied changes.
    /// </summary>
    public sealed class SettingsForm : Form
    {
        private readonly LocalStore _store;
        private readonly object _stateGate;
        private readonly SharedSettings _settings;
        private readonly DeviceSettings _device;
        private readonly LocalSecrets _secrets;
        private readonly SpeechService _testSpeech = new SpeechService();
        private readonly TabControl _tabs;

        // General
        private readonly TextBox _userName = new TextBox();
        private readonly NumericUpDown _dailyCapacity = new NumericUpDown();
        private readonly NumericUpDown _weekendCapacity = new NumericUpDown();
        private readonly NumericUpDown _defaultTaskMinutes = new NumericUpDown();
        private readonly NumericUpDown _bufferMinutes = new NumericUpDown();
        private readonly NumericUpDown _reminderLead = new NumericUpDown();
        private readonly NumericUpDown _overcommit = new NumericUpDown();
        private readonly NumericUpDown _neglectDays = new NumericUpDown();
        private readonly NumericUpDown _rescheduleAlerts = new NumericUpDown();
        private readonly DateTimePicker _workdayStart = TimePicker(8 * 60);
        private readonly DateTimePicker _workdayEnd = TimePicker(22 * 60);
        private readonly CheckBox[] _workingDays = new CheckBox[7];
        private readonly CheckBox _proactive = new CheckBox();

        // Focus & distraction coaching
        private readonly NumericUpDown _weeklyFocusGoal = new NumericUpDown();
        private readonly CheckBox _interventionsEnabled = new CheckBox();
        private readonly NumericUpDown _stage1 = new NumericUpDown();
        private readonly NumericUpDown _stage2 = new NumericUpDown();
        private readonly NumericUpDown _stage3 = new NumericUpDown();
        private readonly NumericUpDown _stage4 = new NumericUpDown();
        private readonly CheckBox _restrictionEnabled = new CheckBox();
        private readonly CheckBox _allowEducational = new CheckBox();
        private readonly CheckBox _allowCommunication = new CheckBox();

        // Briefings
        private readonly CheckBox _morningEnabled = new CheckBox();
        private readonly DateTimePicker _morningTime = TimePicker(8 * 60);
        private readonly CheckBox _eveningEnabled = new CheckBox();
        private readonly DateTimePicker _eveningTime = TimePicker(21 * 60);
        private readonly CheckBox _weeklyEnabled = new CheckBox();
        private readonly DateTimePicker _weeklyTime = TimePicker(17 * 60);
        private readonly ComboBox _weeklyDay = new ComboBox();

        // Voice
        private readonly ComboBox _voice = new ComboBox();
        private readonly NumericUpDown _rate = new NumericUpDown();
        private readonly NumericUpDown _volume = new NumericUpDown();
        private readonly ComboBox _style = new ComboBox();
        private readonly DateTimePicker _quietStart = TimePicker(22 * 60);
        private readonly DateTimePicker _quietEnd = TimePicker(7 * 60);
        private readonly CheckBox _speakReminders = new CheckBox();
        private readonly ComboBox _speechEngine = new ComboBox();
        private readonly ComboBox _speechCulture = new ComboBox();
        private readonly ComboBox _speechMic = new ComboBox();
        private readonly NumericUpDown _autoExecConfidence = new NumericUpDown();
        private readonly TextBox _whisperExe = new TextBox();
        private readonly TextBox _whisperModel = new TextBox();
        private readonly TextBox _whisperLang = new TextBox();
        private readonly ProgressBar _micLevelBar = new ProgressBar();
        private readonly Label _micTestLabel = new Label();

        // AI & Google
        private readonly CheckBox _llmEnabled = new CheckBox();
        private readonly TextBox _llmBaseUrl = new TextBox();
        private readonly ComboBox _llmModel = new ComboBox();
        private readonly ComboBox _llmProvider = new ComboBox();
        private readonly NumericUpDown _llmBudget = new NumericUpDown();
        private readonly CheckBox _llmMinimal = new CheckBox { Text = "Minimal context", AutoSize = true };
        private readonly CheckBox _llmTasks = new CheckBox { Text = "Share task details", AutoSize = true };
        private readonly CheckBox _llmCalendar = new CheckBox { Text = "Share calendar events", AutoSize = true };
        private readonly CheckBox _llmMemories = new CheckBox { Text = "Share saved memories", AutoSize = true };
        private readonly CheckBox _llmBehavior = new CheckBox { Text = "Share recent work and activity totals", AutoSize = true };
        private bool _loadingAi;
        private readonly CheckBox _remoteSpeech = new CheckBox { Text = "Send push-to-talk audio to the selected transcription endpoint", AutoSize = true };
        private readonly CheckBox _reuseGroq = new CheckBox { Text = "Reuse the Groq conversation key for Groq transcription", AutoSize = true };
        private readonly CheckBox _shareTranscript = new CheckBox { Text = "Allow the reasoning provider to receive voice transcripts", AutoSize = true };
        private readonly CheckBox _shareHistory = new CheckBox { Text = "Include recent conversation turns", AutoSize = true };
        private readonly CheckBox _shareProjects = new CheckBox { Text = "Share project information with AI tools", AutoSize = true };
        private readonly CheckBox _nativeTools = new CheckBox { Text = "Use native function calling (compatible models)", AutoSize = true };
        private readonly CheckBox _streamAi = new CheckBox { Text = "Stream replies in structured JSON mode", AutoSize = true };
        private readonly TextBox _transcriptionUrl = new TextBox { Width = 430 };
        private readonly TextBox _transcriptionModel = new TextBox { Width = 340 };
        private readonly TextBox _transcriptionLanguage = new TextBox { Width = 140 };
        private readonly TextBox _transcriptionVocabulary = new TextBox { Width = 430, MaxLength = 600 };
        private readonly TextBox _transcriptionKey = new TextBox { Width = 340, UseSystemPasswordChar = true };
        private readonly NumericUpDown _recordingSeconds = new NumericUpDown { Minimum = 4, Maximum = 45 };
        private readonly NumericUpDown _followUpSeconds = new NumericUpDown { Minimum = 0, Maximum = 15 };
        private readonly NumericUpDown _transcriptionBudget = new NumericUpDown { Maximum = 10000 };
        private string _loadedTranscriptionUrl;
        private RemoteSpeechRecognition _transcriptionTest;
        private readonly TextBox _llmApiKey = new TextBox();
        private readonly CheckBox _useCloudTts = new CheckBox { Text = "Use Groq cloud text-to-speech when available (falls back to Windows voice)", AutoSize = true };
        private readonly TextBox _ttsBaseUrl = new TextBox { Width = 430 };
        private readonly TextBox _ttsModel = new TextBox { Width = 340 };
        private readonly TextBox _ttsVoice = new TextBox { Width = 160 };
        private readonly CheckBox _fallbackEnabled = new CheckBox { Text = "Fall back to local Ollama when the primary provider is unavailable or over quota", AutoSize = true };
        private readonly TextBox _fallbackBaseUrl = new TextBox { Width = 430 };
        private readonly TextBox _fallbackModel = new TextBox { Width = 340 };
        private readonly CheckBox _councilUseLlm = new CheckBox();
        private readonly TextBox _googleClientId = new TextBox();
        private readonly TextBox _googleClientSecret = new TextBox();
        private readonly TextBox _googleCalendarId = new TextBox();

        // Sync
        private readonly CheckBox _syncServerEnabled = new CheckBox();
        private readonly CheckBox _autoSyncEnabled = new CheckBox();
        private readonly NumericUpDown _syncIntervalMinutes = new NumericUpDown();
        private readonly CheckBox _autoGoogleSyncEnabled = new CheckBox();
        private readonly NumericUpDown _syncPort = new NumericUpDown();
        private readonly TextBox _syncPassphrase = new TextBox();
        private readonly TextBox _syncPeerUrl = new TextBox();

        public SettingsForm(LocalStore store, object stateGate, string section = null)
        {
            _store = store;
            _stateGate = stateGate;
            _settings = LocalStore.Deserialize<SharedSettings>(LocalStore.Serialize(store.State.Settings));
            _device = LocalStore.Deserialize<DeviceSettings>(LocalStore.Serialize(store.Device));
            _secrets = LocalStore.Deserialize<LocalSecrets>(LocalStore.Serialize(store.Secrets));
            _settings.Normalize();
            _device.Normalize();
            _secrets.Normalize();

            Text = "Aegis settings";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(760, 640);
            MinimumSize = new Size(540, 420);
            Padding = new Padding(10);

            _tabs = new TabControl();
            _tabs.Dock = DockStyle.Fill;
            _tabs.TabPages.Add(BuildGeneralTab());
            _tabs.TabPages.Add(BuildFocusTab());
            _tabs.TabPages.Add(BuildBriefingsTab());
            _tabs.TabPages.Add(BuildVoiceTab());
            _tabs.TabPages.Add(BuildAiTab());
            _tabs.TabPages.Add(BuildTranscriptionTab());
            _tabs.TabPages.Add(BuildCalendarSettingsTab());
            _tabs.TabPages.Add(BuildSyncTab());
            foreach (TabPage page in _tabs.TabPages)
                if (page.Text == section) _tabs.SelectedTab = page;

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 46;
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            cancel.MinimumSize = new Size(90, 30);
            Button ok = new Button();
            ok.Text = "Save settings";
            ok.AutoSize = true;
            ok.MinimumSize = new Size(110, 30);
            ok.Click += delegate { TrySave(); };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(_tabs);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;

            UiTheme.Apply(this);
            LoadValues();
            FormClosed += delegate { _testSpeech.Dispose(); };
        }

        private static DateTimePicker TimePicker(int minute)
        {
            DateTimePicker picker = new DateTimePicker();
            picker.Format = DateTimePickerFormat.Time;
            picker.ShowUpDown = true;
            picker.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, minute)));
            return picker;
        }

        private static int MinuteOf(DateTimePicker picker)
        {
            return picker.Value.Hour * 60 + picker.Value.Minute;
        }

        private static TabPage NewTab(string title)
        {
            TabPage page = new TabPage(title);
            page.Padding = new Padding(4);
            page.UseVisualStyleBackColor = true;
            return page;
        }

        private static TableLayoutPanel NewTable()
        {
            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Fill;
            table.AutoScroll = true;
            table.ColumnCount = 2;
            table.Padding = new Padding(14, 12, 14, 12);
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
            return table;
        }

        private static void AddRow(TableLayoutPanel table, string label, Control control)
        {
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Label caption = new Label();
            caption.Text = label;
            caption.AutoSize = true;
            caption.Anchor = AnchorStyles.Left;
            caption.Margin = new Padding(0, 7, 8, 4);
            table.Controls.Add(caption, 0, row);
            table.SizeChanged += delegate { caption.MaximumSize = new Size(Math.Max(55, (int)((table.ClientSize.Width - 55) * .39)), 0); };
            control.Anchor = control is TextBox || control is ComboBox ? AnchorStyles.Left | AnchorStyles.Right : AnchorStyles.Left;
            control.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(control, 1, row);
        }

        private static void AddControl(TableLayoutPanel table, Control control)
        {
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(control, 0, row);
            table.SetColumnSpan(control, 2);
        }

        private static void AddHint(TableLayoutPanel table, string text)
        {
            Label hint = new Label();
            hint.Text = text;
            hint.AutoSize = true;
            hint.MaximumSize = new Size(470, 0);
            table.SizeChanged += delegate { hint.MaximumSize = new Size(Math.Max(80, table.ClientSize.Width - 58), 0); };
            hint.ForeColor = Color.DimGray;
            hint.Margin = new Padding(0, 10, 0, 4);
            AddControl(table, hint);
        }

        private static NumericUpDown Number(int min, int max, int decimalPlaces, decimal increment)
        {
            NumericUpDown number = new NumericUpDown();
            number.Minimum = min;
            number.Maximum = max;
            number.DecimalPlaces = decimalPlaces;
            number.Increment = increment;
            number.Width = 120;
            return number;
        }

        private static void PrepareCombo(ComboBox combo, bool editable)
        {
            combo.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            combo.Width = 260;
        }

        private TabPage BuildGeneralTab()
        {
            TabPage page = NewTab("General");
            TableLayoutPanel table = NewTable();
            _userName.Width = 280;
            AddRow(table, "Your name (used in briefings)", _userName);
            PrepareNumber(_dailyCapacity, 0, 1440, 15);
            AddRow(table, "Working-day capacity (minutes)", _dailyCapacity);
            PrepareNumber(_weekendCapacity, 0, 1440, 15);
            AddRow(table, "Non-working-day capacity (minutes)", _weekendCapacity);
            PrepareNumber(_defaultTaskMinutes, 5, 600, 5);
            AddRow(table, "Default task length (minutes)", _defaultTaskMinutes);
            PrepareNumber(_bufferMinutes, 0, 120, 5);
            AddRow(table, "Buffer between planned blocks (minutes)", _bufferMinutes);
            PrepareNumber(_reminderLead, 0, 240, 5);
            AddRow(table, "Remind me before a deadline (minutes)", _reminderLead);
            AddRow(table, "Working-day start", _workdayStart);
            AddRow(table, "Working-day end", _workdayEnd);
            FlowLayoutPanel days = new FlowLayoutPanel();
            days.AutoSize = true;
            days.WrapContents = true;
            string[] names = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
            for (int i = 0; i < 7; i++)
            {
                _workingDays[i] = new CheckBox();
                _workingDays[i].Text = names[i];
                _workingDays[i].AutoSize = true;
                days.Controls.Add(_workingDays[i]);
            }
            AddRow(table, "Working days", days);
            PrepareNumber(_overcommit, 0.5m, 3.0m, 1, 0.1m);
            AddRow(table, "Overcommit alert threshold (load ratio)", _overcommit);
            PrepareNumber(_neglectDays, 1, 90, 0, 1);
            AddRow(table, "Neglect alert after (days without progress)", _neglectDays);
            PrepareNumber(_rescheduleAlerts, 1, 50, 0, 1);
            AddRow(table, "Insight after a task is rescheduled this many times", _rescheduleAlerts);
            _proactive.Text = "Show proactive risk alerts while Aegis is running";
            _proactive.AutoSize = true;
            AddControl(table, _proactive);
            AddHint(table, "Capacity and working hours are used by the planner to find realistic free blocks between your calendar events. All values are generic and come only from your own settings and data.");
            Button openFolder = new Button();
            openFolder.Text = "Open data folder";
            openFolder.AutoSize = true;
            openFolder.Click += delegate
            {
                try { Process.Start("explorer.exe", _store.DirectoryPath); }
                catch (Exception exception) { Ui.Info(this, "Could not open the data folder: " + exception.Message); }
            };
            AddControl(table, openFolder);
            Label folder = new Label();
            folder.Text = "Data folder: " + _store.DirectoryPath;
            folder.AutoSize = true;
            folder.ForeColor = Color.DimGray;
            AddControl(table, folder);
            page.Controls.Add(table);
            return page;
        }

        private static void PrepareNumber(NumericUpDown number, int min, int max, int increment)
        {
            number.Minimum = min;
            number.Maximum = max;
            number.Increment = increment;
            number.Width = 120;
        }

        private static void PrepareNumber(NumericUpDown number, decimal min, decimal max, int decimalPlaces, decimal increment)
        {
            number.Minimum = min;
            number.Maximum = max;
            number.DecimalPlaces = decimalPlaces;
            number.Increment = increment;
            number.Width = 120;
        }

        private TabPage BuildFocusTab()
        {
            TabPage page = NewTab("Focus & Distraction");
            TableLayoutPanel table = NewTable();
            PrepareNumber(_weeklyFocusGoal, 30, 10080, 30);
            AddRow(table, "Weekly focus goal (minutes)", _weeklyFocusGoal);
            _interventionsEnabled.Text = "Enable progressive anti-doomscrolling interventions";
            _interventionsEnabled.AutoSize = true;
            AddControl(table, _interventionsEnabled);
            PrepareNumber(_stage1, 1, 240, 1);
            PrepareNumber(_stage2, 2, 300, 1);
            PrepareNumber(_stage3, 3, 360, 1);
            PrepareNumber(_stage4, 4, 480, 1);
            AddRow(table, "Stage 1 — immediate reminder after (minutes)", _stage1);
            AddRow(table, "Stage 2 — direct warning after (minutes)", _stage2);
            AddRow(table, "Stage 3 — spoken intervention after (minutes)", _stage3);
            AddRow(table, "Stage 4 — final intervention after (minutes)", _stage4);
            _restrictionEnabled.Text = "Optional focus restriction at stage 4 (gently minimizes the distracting window)";
            _restrictionEnabled.AutoSize = true;
            AddControl(table, _restrictionEnabled);
            _allowEducational.Text = "Do not flag educational or reference use";
            _allowEducational.AutoSize = true;
            AddControl(table, _allowEducational);
            _allowCommunication.Text = "Do not flag essential communication";
            _allowCommunication.AutoSize = true;
            AddControl(table, _allowCommunication);
            AddHint(table, "Interventions apply only to apps classified as distraction and run only while activity tracking is enabled on the Activity tab. Intentional breaks, planned recreation (ask Aegis to take a break), educational use and essential communication are respected. Focus-overrun alerts tell you what later commitment is being displaced and a recommended stop time. No OS security or monitoring bypass is used.");
            return page;
        }

        private TabPage BuildBriefingsTab()
        {
            TabPage page = NewTab("Briefings");
            TableLayoutPanel table = NewTable();
            _morningEnabled.Text = "Morning briefing enabled";
            _morningEnabled.AutoSize = true;
            AddControl(table, _morningEnabled);
            AddRow(table, "Morning briefing time", _morningTime);
            _eveningEnabled.Text = "Evening briefing enabled";
            _eveningEnabled.AutoSize = true;
            AddControl(table, _eveningEnabled);
            AddRow(table, "Evening briefing time", _eveningTime);
            _weeklyEnabled.Text = "Weekly review enabled";
            _weeklyEnabled.AutoSize = true;
            AddControl(table, _weeklyEnabled);
            _weeklyDay.Items.AddRange(new object[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" });
            _weeklyDay.DropDownStyle = ComboBoxStyle.DropDownList;
            _weeklyDay.Width = 160;
            AddRow(table, "Weekly review day", _weeklyDay);
            AddRow(table, "Weekly review time", _weeklyTime);
            AddHint(table, "Scheduled briefings are off by default and run only while Aegis is running on this PC. They are skipped during quiet hours (see the Voice tab) and delivered once per scheduled day. You can always ask for a morning, evening or weekly briefing manually from the Now tab, by typing 'briefing' / 'weekly briefing', or by voice.");
            return page;
        }

        private TabPage BuildVoiceTab()
        {
            TabPage page = NewTab("Voice");
            TableLayoutPanel table = NewTable();
            PrepareCombo(_voice, false);
            _voice.Width = 300;
            _voice.Items.Add("(system default voice)");
            foreach (string name in SpeechService.InstalledVoices()) _voice.Items.Add(name);
            AddRow(table, "Windows voice", _voice);
            Button test = new Button();
            test.Text = "Test voice";
            test.AutoSize = true;
            test.Click += delegate { TestVoice(); };
            AddRow(table, "", test);
            PrepareNumber(_rate, -10, 10, 1);
            AddRow(table, "Speaking rate (-10 slow .. 10 fast)", _rate);
            PrepareNumber(_volume, 0, 100, 5);
            AddRow(table, "Volume (0-100, 0 disables speech)", _volume);
            PrepareCombo(_style, false);
            _style.Items.AddRange(new object[] { "Direct", "Calm", "Strict", "Professional", "Minimal" });
            _style.Width = 200;
            AddRow(table, "Communication style", _style);
            AddRow(table, "Quiet hours start", _quietStart);
            AddRow(table, "Quiet hours end (may be after midnight)", _quietEnd);
            _speakReminders.Text = "Speak due reminders aloud (when not in quiet hours)";
            _speakReminders.AutoSize = true;
            AddControl(table, _speakReminders);

            PrepareCombo(_speechEngine, false);
            _speechEngine.Width = 300;
            _speechEngine.Items.AddRange(new object[] { "sapi — Windows native recognizer", "whisper — Local Whisper CLI (optional)" });
            AddRow(table, "Recognition engine", _speechEngine);

            PrepareCombo(_speechCulture, false);
            _speechCulture.Width = 300;
            _speechCulture.Items.Add("(auto — prefer en-IN, then en-GB/en-US)");
            var installedRecs = SapiRecognitionProvider.InstalledRecognizers();
            foreach (var rec in installedRecs)
                _speechCulture.Items.Add(rec.Culture.Name + " — " + rec.Culture.DisplayName);
            AddRow(table, "Speech language", _speechCulture);

            PrepareCombo(_speechMic, false);
            _speechMic.Width = 300;
            _speechMic.Items.Add("(system default microphone)");
            foreach (var mic in SpeechHardware.ListMicrophones())
                _speechMic.Items.Add(mic.Name);
            AddRow(table, "Microphone", _speechMic);

            _micLevelBar.Minimum = 0;
            _micLevelBar.Maximum = 100;
            _micLevelBar.Width = 220;
            _micLevelBar.Height = 18;
            Button testMic = new Button();
            testMic.Text = "Test mic (1.5s)";
            testMic.AutoSize = true;
            testMic.Click += delegate { TestMicrophone(); };
            FlowLayoutPanel micPanel = new FlowLayoutPanel();
            micPanel.AutoSize = true;
            micPanel.Controls.Add(testMic);
            micPanel.Controls.Add(_micLevelBar);
            AddRow(table, "Mic level test", micPanel);
            _micTestLabel.AutoSize = true;
            _micTestLabel.ForeColor = Color.DimGray;
            AddControl(table, _micTestLabel);

            PrepareNumber(_autoExecConfidence, 0, 100, 5);
            AddRow(table, "Auto-execute confidence (%)", _autoExecConfidence);

            _whisperExe.Width = 300;
            AddRow(table, "Whisper CLI exe (optional)", _whisperExe);
            _whisperModel.Width = 300;
            AddRow(table, "Whisper model .bin (optional)", _whisperModel);
            _whisperLang.Width = 100;
            AddRow(table, "Whisper language (e.g. en)", _whisperLang);

            string recList = installedRecs.Count == 0
                ? "(none installed)"
                : String.Join(", ", installedRecs.Select(r => r.Culture.Name).ToArray());
            string lastRec = String.IsNullOrEmpty(_device.LastRecognitionSummary) ? "(none yet)" : _device.LastRecognitionSummary;
            AddHint(table, "Diagnostics — Installed SAPI languages: " + recList
                + Environment.NewLine + "Last recognition: " + lastRec
                + Environment.NewLine + "Tip: Low-confidence or Whisper transcripts always ask for confirmation before running state-changing commands.");
            AddHint(table, "Aegis speaks only when you press Push to talk / Test voice, or when an enabled reminder or briefing is delivered. It never listens in the background.");
            return page;
        }

        private TabPage BuildAiTab()
        {
            TabPage page = NewTab("AI & Voice");
            TableLayoutPanel table = NewTable();
            _llmEnabled.Text = "Enable optional AI assistance (OpenAI-compatible endpoint)";
            _llmEnabled.AutoSize = true;
            AddControl(table, _llmEnabled);
            _llmProvider.DropDownStyle = ComboBoxStyle.DropDownList;
            _llmProvider.Items.AddRange(AiAssistance.Presets.Select(preset => (object)preset.Key).ToArray());
            _llmProvider.SelectionChangeCommitted += delegate
            {
                string url = AiAssistance.Presets[_llmProvider.SelectedIndex].Value;
                if (url.Length > 0) _llmBaseUrl.Text = url;
                else { _llmBaseUrl.Clear(); _llmBaseUrl.Focus(); }
            };
            _llmBaseUrl.TextChanged += delegate
            {
                if (_loadingAi) return;
                _llmProvider.SelectedIndex = AiPresetIndex(_llmBaseUrl.Text);
                _llmModel.Items.Clear();
                _llmModel.Text = "";
                _llmApiKey.Clear();
                _llmMinimal.Checked = true;
                foreach (CheckBox option in new[] { _llmTasks, _llmCalendar, _llmMemories, _llmBehavior }) option.Checked = false;
            };
            AddRow(table, "Provider preset", _llmProvider);
            _llmBaseUrl.Width = 340;
            AddRow(table, "Base URL", _llmBaseUrl);
            _llmModel.Width = 340;
            AddRow(table, "Model", _llmModel);
            _llmApiKey.Width = 340;
            _llmApiKey.UseSystemPasswordChar = true;
            AddRow(table, "API key (leave empty for local servers)", _llmApiKey);
            var test = new Button { Text = "Test connection", AutoSize = true };
            var discover = new Button { Text = "Discover models", AutoSize = true };
            var controls = new FlowLayoutPanel { AutoSize = true };
            controls.Controls.AddRange(new Control[] { test, discover });
            AddControl(table, controls);
            test.Click += delegate { CheckAiEndpoint(false, test, discover); };
            discover.Click += delegate { CheckAiEndpoint(true, test, discover); };
            _llmBudget.Maximum = 10000;
            AddRow(table, "Daily AI request limit (0 pauses chat)", _llmBudget);
            AddControl(table, _llmMinimal);
            _llmMinimal.CheckedChanged += delegate { UpdateAiPrivacy(); };
            foreach (CheckBox option in new[] { _llmTasks, _llmCalendar, _llmMemories, _llmBehavior }) AddControl(table, option);
            AddControl(table, _shareTranscript);
            AddControl(table, _shareHistory);
            AddControl(table, _shareProjects);
            AddControl(table, _nativeTools);
            AddControl(table, _streamAi);
            AddHint(table, "AI receives the current message and local date. Turn off Minimal context to share selected app data. Connection tests send a fixed message using the selected model. Use HTTPS for hosted endpoints.");
            AddControl(table, _useCloudTts);
            AddRow(table, "Cloud voice endpoint", _ttsBaseUrl);
            AddRow(table, "Cloud voice model", _ttsModel);
            AddRow(table, "Cloud voice name (for example troy)", _ttsVoice);
            AddControl(table, _fallbackEnabled);
            AddRow(table, "Local Ollama fallback URL (localhost only)", _fallbackBaseUrl);
            AddRow(table, "Installed local fallback model (recommended qwen3:4b)", _fallbackModel);
            FlowLayoutPanel providerButtons = new FlowLayoutPanel { AutoSize = true };
            Button groqDefaults = new Button { Text = "Apply Groq defaults", AutoSize = true };
            groqDefaults.Click += delegate
            {
                DeviceSettings preview = new DeviceSettings();
                Onboarding.ApplyGroqDefaults(preview, true);
                _llmEnabled.Checked = true;
                _llmBaseUrl.Text = preview.LlmBaseUrl;
                _llmModel.Text = preview.LlmModel;
                _useCloudTts.Checked = preview.UseCloudTts;
                _ttsBaseUrl.Text = preview.TtsBaseUrl;
                _ttsModel.Text = preview.TtsModel;
                _ttsVoice.Text = preview.TtsVoice;
                _fallbackEnabled.Checked = preview.LlmFallbackEnabled;
                _fallbackBaseUrl.Text = preview.LlmFallbackBaseUrl;
                _fallbackModel.Text = preview.LlmFallbackModel;
                _remoteSpeech.Checked = true;
                _transcriptionUrl.Text = preview.TranscriptionUrl;
                _transcriptionModel.Text = preview.TranscriptionModel;
                _reuseGroq.Checked = true;
            };
            Button testCloudVoice = new Button { Text = "Test cloud voice", AutoSize = true };
            testCloudVoice.Click += delegate
            {
                DeviceSettings preview = new DeviceSettings();
                preview.LlmBaseUrl = _llmBaseUrl.Text.Trim();
                preview.UseCloudTts = _useCloudTts.Checked;
                preview.TtsBaseUrl = _ttsBaseUrl.Text.Trim();
                preview.TtsModel = _ttsModel.Text.Trim();
                preview.TtsVoice = String.IsNullOrWhiteSpace(_ttsVoice.Text) ? "troy" : _ttsVoice.Text.Trim();
                LocalSecrets testSecrets = new LocalSecrets { LlmApiKey = _llmApiKey.Text.Trim() };
                testCloudVoice.Enabled = false;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string result;
                    try { result = "Cloud voice synthesized " + GroqSpeech.Synthesize(preview, testSecrets, "Hello, this is Aegis.").Length + " bytes of WAV audio."; }
                    catch (Exception exception) { result = exception.Message; }
                    try { BeginInvoke(new Action(delegate { testCloudVoice.Enabled = true; Ui.Info(this, result); })); }
                    catch (InvalidOperationException) { }
                });
            };
            Button discoverOllama = new Button { Text = "Check installed Ollama models", AutoSize = true };
            discoverOllama.Click += delegate
            {
                string url = _fallbackBaseUrl.Text.Trim();
                discoverOllama.Enabled = false;
                System.Threading.ThreadPool.QueueUserWorkItem(delegate
                {
                    string message;
                    string[] models = null;
                    try
                    {
                        models = OllamaDiscovery.DiscoverModels(url);
                        message = models.Length == 0
                            ? "Ollama is running but no models are installed. Aegis never downloads models."
                            : "Installed models: " + String.Join(", ", models);
                    }
                    catch (Exception exception) { message = exception.Message; }
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            discoverOllama.Enabled = true;
                            if (models == null || models.Length == 0) _fallbackEnabled.Checked = false;
                            Ui.Info(this, message);
                            if (models != null && models.Length > 0 && Array.IndexOf(models, _fallbackModel.Text.Trim()) < 0)
                                _fallbackModel.Text = models[0];
                        }));
                    }
                    catch (InvalidOperationException) { }
                });
            };
            providerButtons.Controls.AddRange(new Control[] { groqDefaults, testCloudVoice, discoverOllama });
            AddControl(table, providerButtons);
            AddHint(table, "Groq defaults: reasoning openai/gpt-oss-120b, lightweight openai/gpt-oss-20b, speech whisper-large-v3-turbo, cloud voice canopylabs/orpheus-v1-english. The local Ollama fallback is only allowed on localhost/127.0.0.1, never receives the cloud API key, and never downloads models. On an i5 / 16 GB / RTX 3050 6 GB laptop, qwen3:4b is the recommended local model — run 'ollama pull qwen3:4b' yourself if you want it.");
            _councilUseLlm.Text = "Include the AI as one extra advisor in Council decisions";
            _councilUseLlm.AutoSize = true;
            AddControl(table, _councilUseLlm);
            AddHint(table, "The API key is encrypted on this device. The daily limit covers chat and the Council advisor.");
            return page;
        }

        private TabPage BuildCalendarSettingsTab()
        {
            TabPage page = NewTab("Calendar");
            TableLayoutPanel table = NewTable();
            AddHint(table, "Google Calendar uses read-only access. Create a Desktop app OAuth client in Google Cloud Console after enabling Calendar API and adding your Google account as a test user.");
            var cloud = new LinkLabel { Text = "Open Google Cloud Console", AutoSize = true };
            cloud.LinkClicked += delegate
            {
                try { System.Diagnostics.Process.Start("https://console.cloud.google.com/apis/credentials"); }
                catch (System.ComponentModel.Win32Exception) { Ui.Info(this, "Open console.cloud.google.com/apis/credentials in your browser."); }
            };
            AddControl(table, cloud);
            _googleClientId.Width = 340;
            AddRow(table, "Google OAuth client ID", _googleClientId);
            _googleClientSecret.Width = 340;
            _googleClientSecret.UseSystemPasswordChar = true;
            AddRow(table, "Google OAuth client secret", _googleClientSecret);
            _googleCalendarId.Width = 340;
            AddRow(table, "Google calendar ID", _googleCalendarId);
            AddHint(table, "Leave the calendar ID as primary for your main calendar. Save these fields and choose Connect Google in Workspace > Calendar to authorize in your browser.");
            return page;
        }

        private TabPage BuildTranscriptionTab()
        {
            TabPage page = NewTab("Transcription");
            TableLayoutPanel table = NewTable();
            AddControl(table, _remoteSpeech);
            var groq = new Button { Text = "Groq Whisper Large V3 Turbo", AutoSize = true };
            groq.Click += delegate
            {
                _transcriptionUrl.Text = Transcription.GroqUrl;
                _transcriptionModel.Text = Transcription.GroqModel;
                _transcriptionLanguage.Clear();
            };
            AddControl(table, groq);
            _transcriptionUrl.TextChanged += delegate
            {
                if (_loadedTranscriptionUrl == null || _transcriptionUrl.Text.Trim() == _loadedTranscriptionUrl) return;
                _transcriptionKey.Clear();
                _reuseGroq.Checked = false;
                _loadedTranscriptionUrl = _transcriptionUrl.Text.Trim();
            };
            AddRow(table, "Transcription HTTPS URL", _transcriptionUrl);
            AddRow(table, "Transcription model", _transcriptionModel);
            AddRow(table, "Language code (blank for auto)", _transcriptionLanguage);
            AddRow(table, "Vocabulary hints sent with the recording", _transcriptionVocabulary);
            AddRow(table, "Transcription key", _transcriptionKey);
            AddControl(table, _reuseGroq);
            AddRow(table, "Daily transcription request limit", _transcriptionBudget);
            AddRow(table, "Recording limit in seconds", _recordingSeconds);
            AddRow(table, "One follow-up capture in seconds (0 off)", _followUpSeconds);
            var test = new Button { Text = "Record and transcribe a test phrase", AutoSize = true };
            AddControl(table, test);
            test.Click += delegate { TestTranscription(test); };
            AddHint(table, "Remote transcription sends the active microphone recording and vocabulary hints to the selected endpoint. Aegis keeps this audio in memory. Android and Windows can connect directly. The Voice tab controls local recognition and synthesis.");
            FormClosed += delegate { if (_transcriptionTest != null) _transcriptionTest.Dispose(); };
            return page;
        }

        private void ReadTranscriptionControls(DeviceSettings settings)
        {
            settings.TranscriptionEnabled = _remoteSpeech.Checked;
            settings.TranscriptionUrl = _transcriptionUrl.Text.Trim();
            settings.TranscriptionModel = _transcriptionModel.Text.Trim();
            settings.TranscriptionLanguage = _transcriptionLanguage.Text.Trim();
            settings.TranscriptionVocabulary = _transcriptionVocabulary.Text.Trim();
            settings.TranscriptionReuseGroqKey = _reuseGroq.Checked;
            settings.RecordingSeconds = (int)_recordingSeconds.Value;
            settings.FollowUpSeconds = (int)_followUpSeconds.Value;
            settings.TranscriptionDailyBudget = (int)_transcriptionBudget.Value;
            settings.LlmBaseUrl = _llmBaseUrl.Text.Trim();
        }

        private void TestTranscription(Button button)
        {
            if (_transcriptionTest != null)
            {
                _transcriptionTest.Dispose();
                _transcriptionTest = null;
                button.Text = "Record and transcribe a test phrase";
                return;
            }
            var settings = new DeviceSettings();
            ReadTranscriptionControls(settings);
            if (!settings.TranscriptionEnabled || !Transcription.IsEndpoint(settings.TranscriptionUrl) || settings.TranscriptionModel.Length == 0)
            {
                Ui.Info(this, "Enable remote transcription and enter its HTTPS URL and model before testing.");
                return;
            }
            string key;
            try
            {
                key = Transcription.ResolveKey(settings, new LocalSecrets { LlmApiKey = _llmApiKey.Text.Trim(),
                    TranscriptionApiKey = _transcriptionKey.Text.Trim() });
            }
            catch (InvalidOperationException error) { Ui.Info(this, error.Message); return; }
            settings.SpeechMicrophoneName = _speechMic.SelectedIndex > 0 ? Convert.ToString(_speechMic.SelectedItem) : "";
            var test = new RemoteSpeechRecognition(key);
            _transcriptionTest = test;
            button.Text = "Cancel microphone test";
            System.Media.SystemSounds.Asterisk.Play();
            test.StartSingleShot(settings, null, null, result =>
            {
                try { BeginInvoke(new Action(delegate
                {
                    if (_transcriptionTest != test) return;
                    _transcriptionTest = null;
                    test.Dispose();
                    button.Text = "Record and transcribe a test phrase";
                    Ui.Info(this, result.HasError ? result.ErrorMessage : "Test transcript: " + result.Transcript);
                })); } catch (InvalidOperationException) { }
            });
        }

        private static int AiPresetIndex(string url)
        {
            return Math.Max(0, Array.FindIndex(AiAssistance.Presets, preset =>
                String.Equals(preset.Value, url.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase)));
        }

        private void UpdateAiPrivacy()
        {
            foreach (CheckBox option in new[] { _llmTasks, _llmCalendar, _llmMemories, _llmBehavior })
                option.Enabled = !_llmMinimal.Checked;
        }

        private void CheckAiEndpoint(bool discover, Button testButton, Button discoverButton)
        {
            string url = _llmBaseUrl.Text.Trim();
            string model = _llmModel.Text.Trim();
            string key = _llmApiKey.Text.Trim();
            var client = new LlmClient(url, model, key);
            testButton.Enabled = discoverButton.Enabled = false;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                string[] found = null;
                string error = null;
                try
                {
                    if (discover) found = client.DiscoverModels();
                    else client.TestConnection();
                }
                catch (Exception exception) { error = exception.Message; }
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        testButton.Enabled = discoverButton.Enabled = true;
                        if (url != _llmBaseUrl.Text.Trim() || key != _llmApiKey.Text.Trim()
                            || (!discover && model != _llmModel.Text.Trim())) return;
                        if (error != null) Ui.Info(this, error);
                        else if (!discover) Ui.Info(this, "The selected model replied successfully.");
                        else if (found.Length == 0) Ui.Info(this, "The endpoint returned no available models. You can enter a model ID manually.");
                        else
                        {
                            string current = _llmModel.Text;
                            _llmModel.Items.Clear();
                            _llmModel.Items.AddRange(found);
                            _llmModel.Text = current;
                            _llmModel.Focus();
                            _llmModel.DroppedDown = true;
                        }
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        private TabPage BuildSyncTab()
        {
            TabPage page = NewTab("Sync & Backup");
            TableLayoutPanel table = NewTable();
            _syncServerEnabled.Text = "Run the sync server on this PC while Aegis is running";
            _syncServerEnabled.AutoSize = true;
            AddControl(table, _syncServerEnabled);
            PrepareNumber(_syncPort, 1024, 65535, 1);
            AddRow(table, "Sync server port (TCP)", _syncPort);
            _syncPassphrase.Width = 340;
            _syncPassphrase.UseSystemPasswordChar = true;
            AddRow(table, "Sync passphrase", _syncPassphrase);
            _syncPeerUrl.Width = 340;
            AddRow(table, "Peer sync URL (for Sync now)", _syncPeerUrl);
            _autoSyncEnabled.Text = "Automatically sync with peer in the background";
            _autoSyncEnabled.AutoSize = true;
            AddControl(table, _autoSyncEnabled);
            PrepareNumber(_syncIntervalMinutes, 1, 1440, 1);
            AddRow(table, "Auto-sync interval (minutes)", _syncIntervalMinutes);
            _autoGoogleSyncEnabled.Text = "Automatically sync Google Calendar periodically";
            _autoGoogleSyncEnabled.AutoSize = true;
            AddControl(table, _autoGoogleSyncEnabled);
            AddHint(table, "Sync is device-to-device over your local network and optional; no cloud account is involved. The same passphrase must be set on both devices. State is encrypted on the device (PBKDF2-HMAC-SHA1, 120000 iterations, AES-256-CBC + HMAC-SHA256) before it is sent; the server only merges the newest changes and returns encrypted merged state. Open TCP port on this PC if Windows Firewall asks. The passphrase is stored encrypted with Windows DPAPI and is never synced or exported.");
            AddHint(table, "To sync PC -> Android: set this PC's peer URL on Android to http://<this-PC-IP>:<port> and run sync there. To sync Android -> PC: enter http://<android-ip>:<port> above and press Sync now. Peer URL format: http://192.168.1.10:8765");
            AddHint(table, "Backup and recovery: use 'Backup / restore' on the Now tab to export or import a passphrase-encrypted backup file. Local state is also protected against corruption: state.json.bak is kept and unreadable files are quarantined automatically.");
            return page;
        }

        private void LoadValues()
        {
            _userName.Text = _settings.UserName ?? "";
            _dailyCapacity.Value = Math.Max(0, Math.Min(1440, _settings.DailyCapacityMinutes));
            _weekendCapacity.Value = Math.Max(0, Math.Min(1440, _settings.WeekendCapacityMinutes));
            _defaultTaskMinutes.Value = Math.Max(5, Math.Min(600, _settings.DefaultTaskMinutes));
            _bufferMinutes.Value = Math.Max(0, Math.Min(120, _settings.BufferMinutes));
            _reminderLead.Value = Math.Max(0, Math.Min(240, _settings.ReminderLeadMinutes));
            _workdayStart.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _settings.WorkdayStartMinute)));
            _workdayEnd.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _settings.WorkdayEndMinute == 1440 ? 1439 : _settings.WorkdayEndMinute)));
            for (int i = 0; i < 7; i++) _workingDays[i].Checked = _settings.WorkingDays.Contains(i + 1);
            _overcommit.Value = Math.Max(0.5m, Math.Min(3.0m, (decimal)_settings.OvercommitThreshold));
            _neglectDays.Value = Math.Max(1, Math.Min(90, _settings.NeglectDays));
            _rescheduleAlerts.Value = Math.Max(1, Math.Min(50, _settings.RescheduleAlertCount));
            _proactive.Checked = _settings.ProactiveReminders;

            _weeklyFocusGoal.Value = Math.Max(30, Math.Min(10080, _device.WeeklyFocusGoalMinutes));
            _interventionsEnabled.Checked = _device.DistractionInterventionsEnabled;
            _stage1.Value = Math.Max(1, Math.Min(240, _device.DistractionStage1Minutes));
            _stage2.Value = Math.Max(2, Math.Min(300, _device.DistractionStage2Minutes));
            _stage3.Value = Math.Max(3, Math.Min(360, _device.DistractionStage3Minutes));
            _stage4.Value = Math.Max(4, Math.Min(480, _device.DistractionStage4Minutes));
            _restrictionEnabled.Checked = _device.DistractionRestrictionEnabled;
            _allowEducational.Checked = _device.AllowEducationalContent;
            _allowCommunication.Checked = _device.AllowEssentialCommunication;

            _morningEnabled.Checked = _settings.MorningBriefingEnabled;
            _morningTime.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _settings.MorningBriefingMinute)));
            _eveningEnabled.Checked = _settings.EveningBriefingEnabled;
            _eveningTime.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _settings.EveningBriefingMinute)));
            _weeklyEnabled.Checked = _settings.WeeklyBriefingEnabled;
            _weeklyTime.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _settings.WeeklyBriefingMinute)));
            _weeklyDay.SelectedIndex = Math.Max(0, Math.Min(6, _settings.WeeklyBriefingDay - 1));

            _voice.SelectedIndex = 0;
            if (!String.IsNullOrWhiteSpace(_device.VoiceName))
            {
                for (int i = 1; i < _voice.Items.Count; i++)
                {
                    if (String.Equals(Convert.ToString(_voice.Items[i]), _device.VoiceName, StringComparison.OrdinalIgnoreCase))
                    {
                        _voice.SelectedIndex = i;
                        break;
                    }
                }
            }
            _rate.Value = Math.Max(-10, Math.Min(10, _device.SpeakingRate));
            _volume.Value = Math.Max(0, Math.Min(100, _device.Volume));
            _style.SelectedIndex = 0;
            for (int i = 0; i < _style.Items.Count; i++)
                if (String.Equals(Convert.ToString(_style.Items[i]), _device.CommunicationStyle, StringComparison.OrdinalIgnoreCase)) _style.SelectedIndex = i;
            _quietStart.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _device.QuietStartMinute)));
            _quietEnd.Value = DateTime.Today.AddMinutes(Math.Max(0, Math.Min(1439, _device.QuietEndMinute)));
            _speakReminders.Checked = _device.SpeakReminders;

            _speechEngine.SelectedIndex = String.Equals(_device.SpeechEngine, "whisper", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            _speechCulture.SelectedIndex = 0;
            if (!String.IsNullOrWhiteSpace(_device.SpeechCulture))
            {
                for (int i = 1; i < _speechCulture.Items.Count; i++)
                {
                    string item = Convert.ToString(_speechCulture.Items[i]);
                    if (item.StartsWith(_device.SpeechCulture + " ", StringComparison.OrdinalIgnoreCase) || String.Equals(item, _device.SpeechCulture, StringComparison.OrdinalIgnoreCase))
                    { _speechCulture.SelectedIndex = i; break; }
                }
            }
            _speechMic.SelectedIndex = 0;
            if (!String.IsNullOrWhiteSpace(_device.SpeechMicrophoneName))
            {
                for (int i = 1; i < _speechMic.Items.Count; i++)
                {
                    if (String.Equals(Convert.ToString(_speechMic.Items[i]), _device.SpeechMicrophoneName, StringComparison.OrdinalIgnoreCase))
                    { _speechMic.SelectedIndex = i; break; }
                }
            }
            _autoExecConfidence.Value = Math.Max(0, Math.Min(100, (int)Math.Round(_device.SpeechAutoExecuteConfidence * 100)));
            _whisperExe.Text = _device.WhisperExecutablePath ?? "";
            _whisperModel.Text = _device.WhisperModelPath ?? "";
            _whisperLang.Text = String.IsNullOrEmpty(_device.WhisperLanguage) ? "en" : _device.WhisperLanguage;

            _loadingAi = true;
            _llmEnabled.Checked = _device.LlmEnabled;
            _llmBaseUrl.Text = _device.LlmBaseUrl ?? "";
            _llmModel.Text = _device.LlmModel ?? "";
            _llmApiKey.Text = _secrets.LlmApiKey ?? "";
            _useCloudTts.Checked = _device.UseCloudTts;
            _ttsBaseUrl.Text = _device.TtsBaseUrl ?? "";
            _ttsModel.Text = _device.TtsModel ?? "";
            _ttsVoice.Text = _device.TtsVoice ?? "";
            _fallbackEnabled.Checked = _device.LlmFallbackEnabled;
            _fallbackBaseUrl.Text = _device.LlmFallbackBaseUrl ?? "";
            _fallbackModel.Text = _device.LlmFallbackModel ?? "";
            _llmProvider.SelectedIndex = AiPresetIndex(_llmBaseUrl.Text);
            _llmBudget.Value = Math.Max(0, Math.Min(10000, _device.LlmDailyBudget));
            _llmMinimal.Checked = _device.LlmMinimalContext;
            _llmTasks.Checked = _device.LlmShareTasks;
            _llmCalendar.Checked = _device.LlmShareCalendar;
            _llmMemories.Checked = _device.LlmShareMemories;
            _llmBehavior.Checked = _device.LlmShareBehavior;
            UpdateAiPrivacy();
            _loadingAi = false;
            _shareTranscript.Checked = _device.LlmShareVoiceTranscript;
            _shareHistory.Checked = _device.LlmShareHistory;
            _shareProjects.Checked = _device.LlmShareProjects;
            _nativeTools.Checked = _device.LlmNativeTools;
            _streamAi.Checked = _device.LlmStreaming;
            _remoteSpeech.Checked = _device.TranscriptionEnabled;
            _transcriptionUrl.Text = _device.TranscriptionUrl ?? "";
            _loadedTranscriptionUrl = _transcriptionUrl.Text.Trim();
            _transcriptionModel.Text = _device.TranscriptionModel ?? "";
            _transcriptionLanguage.Text = _device.TranscriptionLanguage ?? "";
            _transcriptionVocabulary.Text = _device.TranscriptionVocabulary ?? "";
            _transcriptionKey.Text = _secrets.TranscriptionApiKey ?? "";
            _reuseGroq.Checked = _device.TranscriptionReuseGroqKey;
            _recordingSeconds.Value = Math.Max(4, Math.Min(45, _device.RecordingSeconds));
            _followUpSeconds.Value = Math.Max(0, Math.Min(15, _device.FollowUpSeconds));
            _transcriptionBudget.Value = Math.Max(0, Math.Min(10000, _device.TranscriptionDailyBudget));
            _councilUseLlm.Checked = _device.CouncilUseLlm;
            _googleClientId.Text = _device.GoogleClientId ?? "";
            _googleClientSecret.Text = _secrets.GoogleClientSecret ?? "";
            _googleCalendarId.Text = _device.GoogleCalendarId ?? "";

            _syncServerEnabled.Checked = _device.SyncServerEnabled;
            _autoSyncEnabled.Checked = _device.AutoSyncEnabled;
            _syncIntervalMinutes.Value = Math.Max(1, Math.Min(1440, _device.SyncIntervalMinutes));
            _autoGoogleSyncEnabled.Checked = _device.AutoGoogleSyncEnabled;
            _syncPort.Value = Math.Max(1024, Math.Min(65535, _device.SyncPort));
            _syncPassphrase.Text = _secrets.SyncPassphrase ?? "";
            _syncPeerUrl.Text = _device.SyncPeerUrl ?? "";
        }

        private void TestMicrophone()
        {
            string micName = _speechMic.SelectedIndex > 0 ? Convert.ToString(_speechMic.SelectedItem) : "";
            int deviceIdx = SpeechHardware.ResolveDeviceIndex(micName);
            _micTestLabel.Text = "Listening for 1.5 seconds — speak normally...";
            _micLevelBar.Value = 0;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                int peak, rms;
                string err;
                bool ok = SpeechHardware.MeasureLevel(deviceIdx, 1500, out peak, out rms, out err);
                try
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (!ok)
                            {
                                _micTestLabel.Text = "Mic error: " + err;
                                _micLevelBar.Value = 0;
                            }
                            else
                            {
                                _micLevelBar.Value = Math.Max(0, Math.Min(100, peak));
                                string verdict = peak < 5 ? "Very quiet / check mic mute or gain" : (peak < 20 ? "Low input — speak closer or boost gain" : "Good input level");
                                _micTestLabel.Text = "Peak: " + peak + "% | RMS: " + rms + "% — " + verdict;
                            }
                        }));
                    }
                }
                catch { }
            });
        }

        private void TestVoice()
        {
            DeviceSettings temp = new DeviceSettings();
            temp.VoiceName = _voice.SelectedIndex > 0 ? Convert.ToString(_voice.SelectedItem) : "";
            temp.SpeakingRate = (int)_rate.Value;
            temp.Volume = (int)_volume.Value;
            temp.CommunicationStyle = Convert.ToString(_style.SelectedItem ?? "Direct");
            temp.UseCloudTts = _useCloudTts.Checked;
            temp.TtsBaseUrl = _ttsBaseUrl.Text.Trim();
            temp.TtsModel = _ttsModel.Text.Trim();
            temp.TtsVoice = String.IsNullOrWhiteSpace(_ttsVoice.Text) ? "troy" : _ttsVoice.Text.Trim();
            LocalSecrets testSecrets = new LocalSecrets { LlmApiKey = _llmApiKey.Text.Trim() };
            try
            {
                _testSpeech.Speak("This is how Aegis will sound.", temp, testSecrets);
            }
            catch (Exception exception)
            {
                Ui.Info(this, "Speech could not be produced. Check Windows audio and installed voices." + Environment.NewLine + exception.Message);
            }
        }

        private bool ApplyControls()
        {
            if (_syncServerEnabled.Checked && String.IsNullOrWhiteSpace(_syncPassphrase.Text))
            {
                _tabs.SelectedIndex = 6;
                Ui.Info(this, "Set a sync passphrase before enabling the sync server. Use the same passphrase on both devices.");
                _syncPassphrase.Focus();
                return false;
            }
            if (_llmEnabled.Checked)
            {
                string baseUrl = _llmBaseUrl.Text.Trim();
                if (!LlmClient.IsValidEndpoint(baseUrl))
                {
                    _tabs.SelectedIndex = 4;
                    Ui.Info(this, "The AI base URL must start with http:// or https:// (for example http://localhost:11434/v1).");
                    _llmBaseUrl.Focus();
                    return false;
                }
                if (_llmModel.Text.Trim().Length == 0)
                {
                    _tabs.SelectedIndex = 4;
                    Ui.Info(this, "Enter the model name for the optional AI endpoint.");
                    _llmModel.Focus();
                    return false;
                }
            }

            ReadTranscriptionControls(_device);
            if (_device.TranscriptionEnabled)
            {
                if (!Transcription.IsEndpoint(_device.TranscriptionUrl) || _device.TranscriptionModel.Length == 0)
                {
                    Ui.Info(this, "Enter a valid HTTPS transcription URL and model.");
                    return false;
                }
                try { Transcription.ResolveKey(_device, new LocalSecrets { LlmApiKey = _llmApiKey.Text, TranscriptionApiKey = _transcriptionKey.Text }); }
                catch (InvalidOperationException error) { Ui.Info(this, error.Message); return false; }
            }
            _device.LlmShareVoiceTranscript = _shareTranscript.Checked;
            _device.LlmShareHistory = _shareHistory.Checked;
            _device.LlmShareProjects = _shareProjects.Checked;
            _device.LlmNativeTools = _nativeTools.Checked;
            _device.LlmStreaming = _streamAi.Checked;
            _secrets.TranscriptionApiKey = _transcriptionKey.Text.Trim();

            _settings.UserName = _userName.Text.Trim();
            _settings.DailyCapacityMinutes = (int)_dailyCapacity.Value;
            _settings.WeekendCapacityMinutes = (int)_weekendCapacity.Value;
            _settings.DefaultTaskMinutes = (int)_defaultTaskMinutes.Value;
            _settings.BufferMinutes = (int)_bufferMinutes.Value;
            _settings.ReminderLeadMinutes = (int)_reminderLead.Value;
            _settings.WorkdayStartMinute = MinuteOf(_workdayStart);
            _settings.WorkdayEndMinute = MinuteOf(_workdayEnd);
            if (_settings.WorkdayEndMinute <= _settings.WorkdayStartMinute)
            {
                _tabs.SelectedIndex = 0;
                Ui.Info(this, "The working-day end time must be after the start time.");
                return false;
            }
            List<int> workingDays = new List<int>();
            for (int i = 0; i < 7; i++) if (_workingDays[i].Checked) workingDays.Add(i + 1);
            if (workingDays.Count == 0)
            {
                _tabs.SelectedIndex = 0;
                Ui.Info(this, "Select at least one working day (or set both capacities to zero if you do not want a plan).");
                return false;
            }
            _settings.WorkingDays = workingDays;
            _settings.OvercommitThreshold = (double)_overcommit.Value;
            _settings.NeglectDays = (int)_neglectDays.Value;
            _settings.RescheduleAlertCount = (int)_rescheduleAlerts.Value;
            _settings.ProactiveReminders = _proactive.Checked;
            _settings.MorningBriefingEnabled = _morningEnabled.Checked;
            _settings.MorningBriefingMinute = MinuteOf(_morningTime);
            _settings.EveningBriefingEnabled = _eveningEnabled.Checked;
            _settings.EveningBriefingMinute = MinuteOf(_eveningTime);
            _settings.WeeklyBriefingEnabled = _weeklyEnabled.Checked;
            _settings.WeeklyBriefingDay = _weeklyDay.SelectedIndex + 1;
            _settings.WeeklyBriefingMinute = MinuteOf(_weeklyTime);
            _settings.UpdatedAt = TimeUtil.Now();

            _device.VoiceName = _voice.SelectedIndex > 0 ? Convert.ToString(_voice.SelectedItem) : "";
            _device.SpeakingRate = (int)_rate.Value;
            _device.Volume = (int)_volume.Value;
            _device.CommunicationStyle = Convert.ToString(_style.SelectedItem ?? "Direct");
            _device.QuietStartMinute = MinuteOf(_quietStart);
            _device.QuietEndMinute = MinuteOf(_quietEnd);
            _device.SpeakReminders = _speakReminders.Checked;
            _device.SpeechEngine = _speechEngine.SelectedIndex == 1 ? "whisper" : "sapi";
            if (_speechCulture.SelectedIndex <= 0)
            {
                _device.SpeechCulture = "";
            }
            else
            {
                string rawLang = Convert.ToString(_speechCulture.SelectedItem);
                int dash = rawLang.IndexOf(" — ");
                _device.SpeechCulture = dash > 0 ? rawLang.Substring(0, dash).Trim() : rawLang.Trim();
            }
            _device.SpeechMicrophoneName = _speechMic.SelectedIndex > 0 ? Convert.ToString(_speechMic.SelectedItem) : "";
            _device.SpeechAutoExecuteConfidence = ((double)_autoExecConfidence.Value) / 100.0;
            _device.WhisperExecutablePath = _whisperExe.Text.Trim();
            _device.WhisperModelPath = _whisperModel.Text.Trim();
            _device.WhisperLanguage = String.IsNullOrWhiteSpace(_whisperLang.Text) ? "auto" : _whisperLang.Text.Trim();
            _device.LlmEnabled = _llmEnabled.Checked;
            _device.LlmBaseUrl = _llmBaseUrl.Text.Trim();
            _device.LlmModel = _llmModel.Text.Trim();
            _device.UseCloudTts = _useCloudTts.Checked;
            _device.TtsBaseUrl = _ttsBaseUrl.Text.Trim();
            _device.TtsModel = _ttsModel.Text.Trim();
            _device.TtsVoice = String.IsNullOrWhiteSpace(_ttsVoice.Text) ? "troy" : _ttsVoice.Text.Trim();
            _device.LlmFallbackEnabled = _fallbackEnabled.Checked;
            _device.LlmFallbackBaseUrl = _fallbackBaseUrl.Text.Trim();
            _device.LlmFallbackModel = _fallbackModel.Text.Trim();
            _device.WeeklyFocusGoalMinutes = (int)_weeklyFocusGoal.Value;
            _device.DistractionInterventionsEnabled = _interventionsEnabled.Checked;
            _device.DistractionStage1Minutes = (int)_stage1.Value;
            _device.DistractionStage2Minutes = (int)_stage2.Value;
            _device.DistractionStage3Minutes = (int)_stage3.Value;
            _device.DistractionStage4Minutes = (int)_stage4.Value;
            _device.DistractionRestrictionEnabled = _restrictionEnabled.Checked;
            _device.AllowEducationalContent = _allowEducational.Checked;
            _device.AllowEssentialCommunication = _allowCommunication.Checked;
            if (_device.LlmFallbackEnabled && !AiProviders.IsLoopbackUrl(_device.LlmFallbackBaseUrl))
            {
                _tabs.SelectedIndex = 4;
                Ui.Info(this, "The local Ollama fallback URL must use localhost, 127.0.0.1 or ::1.");
                return false;
            }
            if (_device.UseCloudTts && (!GroqSpeech.IsEndpoint(_device.TtsBaseUrl) || _device.TtsModel.Length == 0))
            {
                _tabs.SelectedIndex = 4;
                Ui.Info(this, "Enter a valid cloud voice endpoint and model, or turn off cloud voice.");
                return false;
            }
            _device.LlmDailyBudget = (int)_llmBudget.Value;
            _device.LlmMinimalContext = _llmMinimal.Checked;
            _device.LlmShareTasks = _llmTasks.Checked;
            _device.LlmShareCalendar = _llmCalendar.Checked;
            _device.LlmShareMemories = _llmMemories.Checked;
            _device.LlmShareBehavior = _llmBehavior.Checked;
            _device.CouncilUseLlm = _councilUseLlm.Checked;
            _device.GoogleClientId = _googleClientId.Text.Trim();
            _device.GoogleCalendarId = String.IsNullOrWhiteSpace(_googleCalendarId.Text) ? "primary" : _googleCalendarId.Text.Trim();
            _device.SyncServerEnabled = _syncServerEnabled.Checked;
            _device.AutoSyncEnabled = _autoSyncEnabled.Checked;
            _device.SyncIntervalMinutes = (int)_syncIntervalMinutes.Value;
            _device.AutoGoogleSyncEnabled = _autoGoogleSyncEnabled.Checked;
            _device.SyncPort = (int)_syncPort.Value;
            _device.SyncPeerUrl = _syncPeerUrl.Text.Trim();
            _device.Normalize();

            _secrets.LlmApiKey = _llmApiKey.Text.Trim();
            _secrets.GoogleClientSecret = _googleClientSecret.Text.Trim();
            _secrets.SyncPassphrase = _syncPassphrase.Text;
            _secrets.Normalize();
            return true;
        }

        private void TrySave()
        {
            if (!ApplyControls()) return;
            lock (_stateGate)
            {
                _store.State.Settings = _settings;
                _device.TranscriptionBudgetDate = _store.Device.TranscriptionBudgetDate;
                _device.TranscriptionRequestsToday = _store.Device.TranscriptionRequestsToday;
                _device.LlmBudgetDate = _store.Device.LlmBudgetDate;
                _device.LlmRequestsToday = _store.Device.LlmRequestsToday;
                _store.Device = _device;
                _store.Secrets = _secrets;
                _store.SaveAll();
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
