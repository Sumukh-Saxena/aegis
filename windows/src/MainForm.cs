using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>Main window: UI construction, layout and read-only refresh rendering.</summary>
    public sealed partial class MainForm : Form
    {
        private readonly LocalStore _store = new LocalStore();
        private readonly object _stateGate = new object();
        private readonly SpeechService _speech = new SpeechService();
        private readonly ActivitySampler _sampler = new ActivitySampler();
        private readonly ConversationSession _conversation = new ConversationSession();
        private int _conversationTurn;
        private string _lastSpokenReply = "";
        private readonly List<DialogueMessage> _dialogueHistory = new List<DialogueMessage>();
        private System.Threading.CancellationTokenSource _dialogueCancellation;
        private bool _followUpArmed;
        private string _voiceCapture = "Microphone off.";
        private string _voiceMicrophone = "System default", _voiceProvider = "", _voiceTranscript = "", _voiceIntent = "", _voiceTools = "", _voiceError = "";
        private long _voiceTranscriptionMs, _voiceLlmMs;

        private TabControl _tabs;
        private NotifyIcon _tray;
        private System.Windows.Forms.Timer _timer;
        private bool _allowClose;

        // Now tab
        private Label _focusLabel;
        private Label _focusDetailLabel;
        private Button _focusStartButton, _focusQuick15Button, _focusQuick45Button;
        private Button _focusPauseButton, _focusResumeButton, _focusBreakButton, _focusCompleteButton, _focusCancelButton;
        private Button _todayToggleButton, _weekToggleButton;
        private bool _nowShowToday, _nowShowWeek;
        private TextBox _nowSummary;
        private RichTextBox _transcript;
        private TextBox _input;
        private StatusStrip _statusStrip;
        private ToolStripStatusLabel _statusLabel;

        // Tasks tab
        private ListView _taskList;
        private CheckBox _showCompleted;
        private NumericUpDown _logMinutes;

        // Projects & Goals tab
        private ListView _projectList;
        private ListView _goalList;

        // Calendar tab
        private ListView _eventList;
        private Label _googleStatus;

        // Plan tab
        private TextBox _planText;

        // Memory tab
        private ListView _memoryList;
        private TextBox _memorySearch;

        // Activity tab
        private CheckBox _activityEnabled;
        private NumericUpDown _activitySeconds;
        private TextBox _activityRules;
        private TextBox _activitySummary;
        private Label _activityLastSample;

        // Insights tab
        private ListView _insightList;
        private ListView _decisionList;

        private readonly bool _startInBackground;

        public MainForm() : this(false) { }

        public MainForm(bool startInBackground)
        {
            _startInBackground = startInBackground;
            _store.Load();
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (RecurrenceEngine.Materialize(_store.State, now, 7) > 0) _store.SaveState();
                if (StateQuery.PruneOldActivities(_store.State, now) > 0) _store.SaveState();
            }
            Text = "Aegis — personal secretary (offline-first)";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(900, 620);
            Size = new Size(1140, 780);
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Font;
            KeyPreview = false;

            BuildUi();
            UiTheme.Apply(this);
            BuildTray();
            lock (_stateGate) { LoadActivityControlsLocked(); }

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 10000;
            _timer.Tick += Timer_Tick;
            _timer.Start();

            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
            Microsoft.Win32.SystemEvents.TimeChanged += OnSystemTimeChanged;
            FormClosing += MainForm_FormClosing;
            UpdateSyncServer();
            RefreshAll();
            AppendTranscript("Aegis", "Ready. Your data stays on this PC unless you choose to sync. The microphone is off; Push to talk opens it for one phrase only.\n\nTry: 'add task revise notes tomorrow 5pm for 30 minutes in project Thesis', 'what should I focus on', 'morning briefing', 'council: should I take on another project this month?', 'remember that I prefer deep work in the morning'.\n\nType 'help' for all commands.", Color.DarkSlateBlue);
            if (_startInBackground)
            {
                Shown += delegate { Hide(); };
            }
            else
            {
                Shown += delegate
                {
                    bool needsSetup;
                    lock (_stateGate) { needsSetup = !_store.Device.OnboardingCompleted; }
                    if (!needsSetup) return;
                    using (OnboardingForm setup = new OnboardingForm(_store, _stateGate))
                    {
                        setup.ShowDialog(this);
                    }
                    RefreshAll();
                    UpdateSyncServer();
                };
            }
        }

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));

            ToolStrip toolbar = new ToolStrip();
            toolbar.Dock = DockStyle.Fill;
            toolbar.GripStyle = ToolStripGripStyle.Hidden;
            toolbar.Font = Font;
            AddToolButton(toolbar, "Push to talk (Ctrl+Shift+V)", delegate { StartPushToTalk(); });
            AddToolButton(toolbar, "Morning briefing", delegate { ShowBriefing(BriefingKind.Morning); });
            AddToolButton(toolbar, "Evening briefing", delegate { ShowBriefing(BriefingKind.Evening); });
            AddToolButton(toolbar, "Weekly review", delegate { ShowBriefing(BriefingKind.Weekly); });
            AddToolButton(toolbar, "Sync now", delegate { SyncNow(); });
            AddToolButton(toolbar, "Stop speech", delegate { StopSpeech(); });
            AddToolButton(toolbar, "Settings", delegate { OpenSettings(); });

            _tabs = new TabControl();
            _tabs.Dock = DockStyle.Fill;
            _tabs.TabPages.Add(BuildNowTab());
            _tabs.TabPages.Add(BuildTasksTab());
            _tabs.TabPages.Add(BuildProjectsGoalsTab());
            _tabs.TabPages.Add(BuildCalendarTab());
            _tabs.TabPages.Add(BuildPlanTab());
            _tabs.TabPages.Add(BuildMemoryTab());
            _tabs.TabPages.Add(BuildActivityTab());
            _tabs.TabPages.Add(BuildInsightsTab());

            _statusStrip = new StatusStrip();
            _statusStrip.Dock = DockStyle.Fill;
            _statusStrip.SizingGrip = false;
            _statusLabel = new ToolStripStatusLabel();
            _statusLabel.Spring = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.Text = "Ready. Microphone is off.";
            _statusStrip.Items.Add(_statusLabel);

            root.Controls.Add(toolbar, 0, 0);
            root.Controls.Add(_tabs, 0, 1);
            root.Controls.Add(_statusStrip, 0, 2);
            Controls.Add(root);
        }

        private static void AddToolButton(ToolStrip toolbar, string text, EventHandler handler)
        {
            ToolStripButton button = new ToolStripButton();
            button.Text = text;
            button.DisplayStyle = ToolStripItemDisplayStyle.Text;
            button.AutoSize = true;
            button.Click += handler;
            toolbar.Items.Add(button);
            toolbar.Items.Add(new ToolStripSeparator());
        }

        private static Button MakeButton(string text, EventHandler handler)
        {
            Button button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(84, 28);
            button.Margin = new Padding(3, 3, 6, 3);
            button.Click += handler;
            return button;
        }

        private static ListView MakeList(params string[] columns)
        {
            ListView list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.MultiSelect = false;
            list.GridLines = true;
            foreach (string column in columns)
            {
                ColumnHeader header = new ColumnHeader();
                header.Text = column;
                header.Width = 120;
                list.Columns.Add(header);
            }
            return list;
        }

        private static void SetWidths(ListView list, params int[] widths)
        {
            for (int i = 0; i < widths.Length && i < list.Columns.Count; i++)
                list.Columns[i].Width = widths[i];
        }

        private static ListViewItem AddRow(ListView list, string[] values, object tag, bool selected)
        {
            ListViewItem item = new ListViewItem(values);
            item.Tag = tag;
            list.Items.Add(item);
            if (selected) item.Selected = true;
            return item;
        }

        private static string SelectedId(ListView list)
        {
            if (list.SelectedItems.Count == 0) return "";
            EntityBase entity = list.SelectedItems[0].Tag as EntityBase;
            return entity == null ? "" : entity.Id;
        }

        private static T SelectedTag<T>(ListView list) where T : class
        {
            if (list.SelectedItems.Count == 0) return null;
            return list.SelectedItems[0].Tag as T;
        }

        private static FlowLayoutPanel ButtonBar(params Control[] controls)
        {
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = true;
            bar.AutoScroll = false;
            bar.Padding = new Padding(4, 4, 4, 2);
            foreach (Control control in controls) bar.Controls.Add(control);
            return bar;
        }

        private static Label HintLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.ForeColor = Color.DimGray;
            label.Margin = new Padding(8, 8, 8, 0);
            return label;
        }

        // ----------------------------------------------------------------------------------------
        // Now tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildNowTab()
        {
            TabPage page = new TabPage("Now");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 158));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 190));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));

            Panel focusPanel = new Panel();
            focusPanel.Dock = DockStyle.Fill;
            focusPanel.Padding = new Padding(12, 8, 12, 6);
            focusPanel.BackColor = UiTheme.Surface;
            TableLayoutPanel focusLayout = new TableLayoutPanel();
            focusLayout.Dock = DockStyle.Fill;
            focusLayout.ColumnCount = 1;
            focusLayout.RowCount = 3;
            focusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            focusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            focusLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            Label badge = new Label();
            badge.Text = "DO THIS NOW";
            badge.Dock = DockStyle.Fill;
            badge.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            badge.ForeColor = UiTheme.Primary;
            badge.TextAlign = ContentAlignment.MiddleLeft;
            _focusLabel = new Label();
            _focusLabel.Dock = DockStyle.Fill;
            _focusLabel.Font = new Font("Segoe UI", 13.5f, FontStyle.Bold);
            _focusLabel.ForeColor = UiTheme.Text;
            _focusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _focusLabel.AutoEllipsis = true;
            _focusLabel.Text = "What deserves attention now?";
            _focusDetailLabel = new Label();
            _focusDetailLabel.Dock = DockStyle.Fill;
            _focusDetailLabel.ForeColor = UiTheme.Muted;
            _focusDetailLabel.TextAlign = ContentAlignment.MiddleLeft;
            _focusDetailLabel.AutoEllipsis = true;
            FlowLayoutPanel focusButtons = new FlowLayoutPanel();
            focusButtons.Dock = DockStyle.Fill;
            focusButtons.WrapContents = false;
            focusButtons.BackColor = UiTheme.Surface;
            _focusStartButton = MakeButton("Start focus 25", delegate { FocusButtonAction("start", 25); });
            _focusQuick15Button = MakeButton("15 min", delegate { FocusButtonAction("start", 15); });
            _focusQuick45Button = MakeButton("45 min", delegate { FocusButtonAction("start", 45); });
            _focusPauseButton = MakeButton("Pause", delegate { FocusButtonAction("pause", 0); });
            _focusResumeButton = MakeButton("Resume", delegate { FocusButtonAction("resume", 0); });
            _focusBreakButton = MakeButton("Take 5-min break", delegate { FocusButtonAction("break", 5); });
            _focusCompleteButton = MakeButton("Complete focus", delegate { FocusButtonAction("complete", 0); });
            _focusCancelButton = MakeButton("Cancel", delegate { FocusButtonAction("cancel", 0); });
            focusButtons.Controls.AddRange(new Control[] { _focusStartButton, _focusQuick15Button, _focusQuick45Button,
                _focusPauseButton, _focusResumeButton, _focusBreakButton, _focusCompleteButton, _focusCancelButton });
            focusLayout.Controls.Add(badge, 0, 0);
            focusLayout.Controls.Add(_focusLabel, 0, 1);
            focusLayout.Controls.Add(focusButtons, 0, 2);
            focusPanel.Controls.Add(focusLayout);
            // Detail is shown in the summary text; keep _focusDetailLabel attached for accessibility text.
            _focusDetailLabel.Visible = false;

            Panel summaryPanel = new Panel();
            summaryPanel.Dock = DockStyle.Fill;
            _nowSummary = new TextBox();
            _nowSummary.Dock = DockStyle.Fill;
            _nowSummary.Multiline = true;
            _nowSummary.ReadOnly = true;
            _nowSummary.ScrollBars = ScrollBars.Vertical;
            _nowSummary.Font = new Font("Segoe UI", 9.5f);
            _nowSummary.BackColor = UiTheme.Surface;
            _nowSummary.ForeColor = UiTheme.Text;
            _nowSummary.BorderStyle = BorderStyle.FixedSingle;
            FlowLayoutPanel nowControls = new FlowLayoutPanel();
            nowControls.Dock = DockStyle.Bottom;
            nowControls.Height = 32;
            nowControls.BackColor = UiTheme.Bg;
            _todayToggleButton = MakeButton("Today ▾", delegate { _nowShowToday = !_nowShowToday; RefreshAll(); });
            _weekToggleButton = MakeButton("This week ▾", delegate { _nowShowWeek = !_nowShowWeek; RefreshAll(); });
            nowControls.Controls.Add(_todayToggleButton);
            nowControls.Controls.Add(_weekToggleButton);
            summaryPanel.Controls.Add(_nowSummary);
            summaryPanel.Controls.Add(nowControls);

            _transcript = new RichTextBox();
            _transcript.Dock = DockStyle.Fill;
            _transcript.ReadOnly = true;
            _transcript.BorderStyle = BorderStyle.FixedSingle;
            _transcript.Font = new Font("Segoe UI", 10f);
            _transcript.BackColor = UiTheme.Surface;
            _transcript.ForeColor = UiTheme.Text;
            _transcript.DetectUrls = false;

            TableLayoutPanel inputRow = new TableLayoutPanel();
            inputRow.Dock = DockStyle.Fill;
            inputRow.ColumnCount = 2;
            inputRow.RowCount = 1;
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            _input = new TextBox();
            _input.Dock = DockStyle.Fill;
            _input.Font = new Font("Segoe UI", 10f);
            _input.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode == Keys.Enter)
                {
                    args.SuppressKeyPress = true;
                    RunCommand(_input.Text, false);
                }
            };
            Button run = new Button();
            run.Text = "Run";
            run.Dock = DockStyle.Fill;
            run.Click += delegate { RunCommand(_input.Text, false); };
            inputRow.Controls.Add(_input, 0, 0);
            inputRow.Controls.Add(run, 1, 0);

            FlowLayoutPanel actions = ButtonBar(
                MakeButton("Push to talk", delegate { StartPushToTalk(); }),
                MakeButton("Ask AI", delegate { AskAiButton(); }),
                MakeButton("Read reply", delegate { Speak(_lastSpokenReply, true); }),
                MakeButton("Voice diagnostics", delegate { ShowVoiceDiagnostics(); }),
                MakeButton("Edit transcript", delegate { EditVoiceTranscript(); }),
                MakeButton("Morning", delegate { ShowBriefing(BriefingKind.Morning); }),
                MakeButton("Evening", delegate { ShowBriefing(BriefingKind.Evening); }),
                MakeButton("Weekly", delegate { ShowBriefing(BriefingKind.Weekly); }),
                MakeButton("Sync now", delegate { SyncNow(); }),
                MakeButton("Stop speech", delegate { StopSpeech(); }),
                MakeButton("Backup / restore", delegate { BackupRestore(); }),
                MakeButton("Import roadmap", delegate { ImportRoadmap(); }),
                MakeButton("Settings", delegate { OpenSettings(); }));

            layout.Controls.Add(focusPanel, 0, 0);
            layout.Controls.Add(summaryPanel, 0, 1);
            layout.Controls.Add(_transcript, 0, 2);
            layout.Controls.Add(inputRow, 0, 3);
            layout.Controls.Add(actions, 0, 4);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Tasks tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildTasksTab()
        {
            TabPage page = new TabPage("Tasks");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _logMinutes = new NumericUpDown();
            _logMinutes.Minimum = 5;
            _logMinutes.Maximum = 600;
            _logMinutes.Increment = 5;
            _logMinutes.Value = 30;
            _logMinutes.Width = 60;

            _showCompleted = new CheckBox();
            _showCompleted.Text = "Show completed / cancelled";
            _showCompleted.AutoSize = true;
            _showCompleted.Margin = new Padding(12, 8, 4, 0);
            _showCompleted.CheckedChanged += delegate { RefreshAll(); };

            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Add task", delegate { AddTask(); }),
                MakeButton("Edit", delegate { EditTask(); }),
                MakeButton("Complete / reopen", delegate { ToggleTaskDone(); }),
                MakeButton("Delete", delegate { DeleteTask(); }),
                MakeButton("Log work on selected:", null),
                _logMinutes,
                MakeButton("Log minutes", delegate { LogTaskWork(); }),
                _showCompleted);
            bar.Controls[4].Enabled = false;

            _taskList = MakeList("Task", "Due", "Priority", "Estimate", "Project", "Repeats", "Status");
            SetWidths(_taskList, 300, 150, 80, 75, 150, 150, 80);
            _taskList.DoubleClick += delegate { EditTask(); };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(_taskList, 0, 1);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Projects & Goals tab
        // ----------------------------------------------------------------------------------------
        private TableLayoutPanel BuildEntityPanel(string heading, ListView list, FlowLayoutPanel buttons)
        {
            TableLayoutPanel panel = new TableLayoutPanel();
            panel.Dock = DockStyle.Fill;
            panel.ColumnCount = 1;
            panel.RowCount = 3;
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Label label = new Label();
            label.Text = heading;
            label.Font = Ui.BoldFont;
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            panel.Controls.Add(label, 0, 0);
            panel.Controls.Add(list, 0, 1);
            panel.Controls.Add(buttons, 0, 2);
            return panel;
        }

        private TabPage BuildProjectsGoalsTab()
        {
            TabPage page = new TabPage("Projects & Goals");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 2;
            layout.RowCount = 1;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            _projectList = MakeList("Project", "Status", "Deadline", "Imp", "Goal", "Budget/wk");
            SetWidths(_projectList, 170, 75, 105, 40, 130, 80);
            _projectList.DoubleClick += delegate { EditProject(); };
            FlowLayoutPanel projectButtons = ButtonBar(
                MakeButton("Add", delegate { AddProject(); }),
                MakeButton("Edit", delegate { EditProject(); }),
                MakeButton("Complete", delegate { CompleteProject(); }),
                MakeButton("Delete", delegate { DeleteProject(); }),
                MakeButton("Log 30 min", delegate { LogProjectWork(); }));

            _goalList = MakeList("Goal", "Status", "Target", "Imp", "Horizon");
            SetWidths(_goalList, 180, 80, 105, 40, 150);
            _goalList.DoubleClick += delegate { EditGoal(); };
            FlowLayoutPanel goalButtons = ButtonBar(
                MakeButton("Add", delegate { AddGoal(); }),
                MakeButton("Edit", delegate { EditGoal(); }),
                MakeButton("Complete", delegate { CompleteGoal(); }),
                MakeButton("Delete", delegate { DeleteGoal(); }));

            layout.Controls.Add(BuildEntityPanel("Projects", _projectList, projectButtons), 0, 0);
            layout.Controls.Add(BuildEntityPanel("Goals", _goalList, goalButtons), 1, 0);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Calendar tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildCalendarTab()
        {
            TabPage page = new TabPage("Calendar");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Connect Google", delegate { ConnectGoogle(); }),
                MakeButton("Sync Google", delegate { SyncGoogle(); }),
                MakeButton("Disconnect Google", delegate { DisconnectGoogle(); }),
                MakeButton("Add event", delegate { AddEvent(); }),
                MakeButton("Edit event", delegate { EditEvent(); }),
                MakeButton("Delete event", delegate { DeleteEvent(); }));

            _googleStatus = new Label();
            _googleStatus.Dock = DockStyle.Fill;
            _googleStatus.TextAlign = ContentAlignment.MiddleLeft;
            _googleStatus.ForeColor = Color.DimGray;

            _eventList = MakeList("Start", "End", "Title", "Source", "Busy", "All-day");
            SetWidths(_eventList, 165, 140, 320, 75, 60, 70);
            _eventList.DoubleClick += delegate { EditEvent(); };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(_googleStatus, 0, 1);
            layout.Controls.Add(_eventList, 0, 2);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Plan tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildPlanTab()
        {
            TabPage page = new TabPage("Plan (7 days)");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Refresh plan", delegate { RefreshAll(); }),
                HintLabel("Plan = tasks placed in free time between busy calendar events, respecting capacity, buffer and deadlines."));
            _planText = new TextBox();
            _planText.Dock = DockStyle.Fill;
            _planText.Multiline = true;
            _planText.ReadOnly = true;
            _planText.ScrollBars = ScrollBars.Both;
            _planText.WordWrap = false;
            _planText.Font = new Font("Consolas", 9.5f);
            _planText.BackColor = Color.White;
            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(_planText, 0, 1);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Memory tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildMemoryTab()
        {
            TabPage page = new TabPage("Memory");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 2;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            _memorySearch = new TextBox();
            _memorySearch.Width = 240;
            _memorySearch.Margin = new Padding(3, 6, 6, 3);
            _memorySearch.TextChanged += delegate { lock (_stateGate) { RefreshMemoryLocked(); } };

            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Add memory", delegate { AddMemory(); }),
                MakeButton("Edit", delegate { EditMemory(); }),
                MakeButton("Pin / unpin", delegate { TogglePinMemory(); }),
                MakeButton("Forget (delete)", delegate { DeleteMemory(); }),
                HintLabel("Search:"),
                _memorySearch);

            _memoryList = MakeList("Pinned", "Title", "Category", "Imp", "Content", "Source");
            SetWidths(_memoryList, 55, 200, 90, 45, 430, 70);
            _memoryList.DoubleClick += delegate { EditMemory(); };

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(_memoryList, 0, 1);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Activity tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildActivityTab()
        {
            TabPage page = new TabPage("Activity");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 140));

            _activityEnabled = new CheckBox();
            _activityEnabled.Text = "Enable opt-in Windows activity tracking on this PC";
            _activityEnabled.AutoSize = true;
            _activityEnabled.Margin = new Padding(4, 6, 4, 2);

            _activitySeconds = new NumericUpDown();
            _activitySeconds.Minimum = 15;
            _activitySeconds.Maximum = 300;
            _activitySeconds.Increment = 15;
            _activitySeconds.Value = 60;
            _activitySeconds.Width = 60;

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.WrapContents = true;
            bar.AutoSize = true;
            bar.Controls.Add(MakeButton("Save activity settings", delegate { SaveActivitySettings(); }));
            bar.Controls.Add(HintLabel("Sample every (seconds):"));
            bar.Controls.Add(_activitySeconds);
            bar.Controls.Add(MakeButton("Clear activity history", delegate { ClearActivityHistory(); }));
            _activityLastSample = HintLabel("No sample yet.");
            bar.Controls.Add(_activityLastSample);
            _activityLastSample.AutoSize = true;

            Label privacy = new Label();
            privacy.Text = "Privacy: only the foreground process name, the focus/neutral/distraction category and accumulated whole minutes per hour bucket are stored. Window titles are read only at the moment of classification (to tell apart browser tabs) and are never saved. Idle time (no input for 5 minutes) is not counted, and the Aegis window itself is skipped. Activity records sync as part of your encrypted state.";
            privacy.ForeColor = Color.DimGray;
            privacy.Dock = DockStyle.Fill;
            privacy.Padding = new Padding(4, 2, 4, 4);

            _activitySummary = new TextBox();
            _activitySummary.Dock = DockStyle.Fill;
            _activitySummary.Multiline = true;
            _activitySummary.ReadOnly = true;
            _activitySummary.ScrollBars = ScrollBars.Vertical;
            _activitySummary.Font = new Font("Consolas", 9.5f);
            _activitySummary.BackColor = Color.White;

            Label rulesLabel = new Label();
            rulesLabel.Text = "Classification rules (one per line: pattern = focus | neutral | distraction; first case-insensitive substring match wins, on process name + window title):";
            rulesLabel.AutoSize = true;
            rulesLabel.Margin = new Padding(4, 6, 4, 2);

            _activityRules = new TextBox();
            _activityRules.Dock = DockStyle.Fill;
            _activityRules.Multiline = true;
            _activityRules.ScrollBars = ScrollBars.Vertical;
            _activityRules.Font = new Font("Consolas", 9.5f);

            layout.Controls.Add(_activityEnabled, 0, 0);
            layout.Controls.Add(bar, 0, 1);
            layout.Controls.Add(privacy, 0, 2);
            layout.Controls.Add(rulesLabel, 0, 3);
            layout.Controls.Add(_activityRules, 0, 4);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Insights tab
        // ----------------------------------------------------------------------------------------
        private TabPage BuildInsightsTab()
        {
            TabPage page = new TabPage("Insights & Decisions");
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 5;
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));

            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Refresh insights", delegate { RefreshAll(); }),
                MakeButton("What-if simulate", delegate { ShowSimulationDialog(); }),
                MakeButton("Adaptive profile", delegate { ShowAdaptiveDialog(); }),
                HintLabel("Behavioural analysis uses only your own tasks, work logs, activity samples and settings."));
            Label insightsHeading = new Label();
            insightsHeading.Text = "Behavioural insights";
            insightsHeading.Font = Ui.BoldFont;
            insightsHeading.Dock = DockStyle.Fill;
            insightsHeading.TextAlign = ContentAlignment.MiddleLeft;

            _insightList = MakeList("Severity", "Category", "Title", "Detail", "Recommendation");
            SetWidths(_insightList, 65, 95, 250, 430, 430);

            Label decisionsHeading = new Label();
            decisionsHeading.Text = "Council decisions (saved in your state)";
            decisionsHeading.Font = Ui.BoldFont;
            decisionsHeading.Dock = DockStyle.Fill;
            decisionsHeading.TextAlign = ContentAlignment.MiddleLeft;

            _decisionList = MakeList("When", "Question", "Verdict", "Confidence", "Mode");
            SetWidths(_decisionList, 140, 300, 220, 80, 80);

            layout.Controls.Add(bar, 0, 0);
            layout.Controls.Add(insightsHeading, 0, 1);
            layout.Controls.Add(_insightList, 0, 2);
            layout.Controls.Add(decisionsHeading, 0, 3);
            layout.Controls.Add(_decisionList, 0, 4);
            page.Controls.Add(layout);
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Refresh rendering (always called with _stateGate held, except RefreshAll which takes it)
        // ----------------------------------------------------------------------------------------
        private void RefreshAll()
        {
            if (IsDisposed) return;
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                RefreshFocusLocked(now);
                RefreshNowSummaryLocked(now);
                RefreshTasksLocked(now);
                RefreshProjectsLocked(now);
                RefreshGoalsLocked(now);
                RefreshCalendarLocked(now);
                RefreshPlanLocked(now);
                RefreshMemoryLocked();
                RefreshActivityLocked(now);
                RefreshInsightsLocked(now);
            }
            if (_activityLastSample != null) _activityLastSample.Text = _sampler.LastSampleSummary;
        }

        private void RefreshFocusLocked(long now)
        {
            NowSnapshot snapshot = NowBriefing.Build(_store.State, _store.Device, now);
            FocusStatus focus = snapshot.Focus;
            string title = snapshot.DoThisNow.Title;
            string timeLine;
            if (focus.State == "active" && focus.IsOverrun)
                timeLine = "Overrun by " + Math.Max(1, (int)Math.Ceiling((focus.ElapsedMs - focus.PlannedMinutes * 60000L) / 60000.0)) + " min";
            else if (focus.State == "active")
                timeLine = Math.Max(1, (int)Math.Ceiling(focus.RemainingMs / 60000.0)) + " min left";
            else if (focus.State == "break")
                timeLine = "Break — " + Math.Max(1, (int)Math.Ceiling(focus.BreakRemainingMs / 60000.0)) + " min left";
            else if (focus.State == "paused")
                timeLine = "Paused — " + (focus.RemainingMs / 60000) + " min left";
            else if (snapshot.DoThisNow.Minutes > 0)
                timeLine = "About " + snapshot.DoThisNow.Minutes + " min remaining";
            else
                timeLine = snapshot.DoThisNow.Detail;
            _focusLabel.Text = title + (timeLine.Length > 0 ? "  —  " + timeLine : "");
            _focusDetailLabel.Text = snapshot.DoThisNow.Detail;
            bool idle = focus.State != "active" && focus.State != "paused" && focus.State != "break";
            _focusStartButton.Enabled = idle;
            _focusQuick15Button.Enabled = idle;
            _focusQuick45Button.Enabled = idle;
            _focusPauseButton.Enabled = focus.State == "active";
            _focusResumeButton.Enabled = focus.State == "paused" || focus.State == "break";
            _focusBreakButton.Text = focus.State == "break" ? "On break" : "Take 5-min break";
            _focusBreakButton.Enabled = focus.State == "active" || focus.State == "paused" || idle;
            _focusCompleteButton.Enabled = !idle;
            _focusCancelButton.Enabled = !idle;
        }

        private void RefreshNowSummaryLocked(long now)
        {
            AegisState state = _store.State;
            NowSnapshot snapshot = NowBriefing.Build(state, _store.Device, now);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("NEXT COMMITMENT");
            sb.AppendLine("  " + snapshot.NextCommitment.Title + (snapshot.NextCommitment.Time.Length > 0 ? "  ·  " + snapshot.NextCommitment.Time : ""));
            if (snapshot.NextCommitment.Detail.Length > 0) sb.AppendLine("  " + snapshot.NextCommitment.Detail);
            sb.AppendLine();
            sb.AppendLine("PRESSING ISSUES");
            if (snapshot.PressingIssues.Count == 0) sb.AppendLine("  Nothing pressing right now.");
            else foreach (NowItem issue in snapshot.PressingIssues.Take(3))
            {
                sb.AppendLine("  ! " + issue.Title);
                sb.AppendLine("    " + issue.Detail);
            }
            sb.AppendLine();
            sb.AppendLine("WEEKLY FOCUS");
            sb.AppendLine("  " + snapshot.Weekly.Message);
            sb.AppendLine();
            sb.AppendLine("TODAY" + (_nowShowToday ? " — remaining schedule" : " — collapsed"));
            if (_nowShowToday)
            {
                if (snapshot.TodayItems.Count == 0) sb.AppendLine("  Nothing else scheduled today.");
                else foreach (NowItem item in snapshot.TodayItems)
                    sb.AppendLine("  " + item.Title + "  ·  " + item.Detail);
            }
            else if (snapshot.TodayItems.Count > 0)
                sb.AppendLine("  Next: " + snapshot.TodayItems[0].Title + "  ·  " + snapshot.TodayItems[0].Detail);
            sb.AppendLine();
            sb.AppendLine("THIS WEEK" + (_nowShowWeek ? " — workload and upcoming" : " — collapsed"));
            if (_nowShowWeek)
            {
                foreach (NowItem item in snapshot.ThisWeekItems)
                    sb.AppendLine("  " + item.Title + "  ·  " + item.Detail);
            }
            else if (snapshot.ThisWeekItems.Count > 0)
                sb.AppendLine("  " + snapshot.ThisWeekItems[0].Detail);
            sb.AppendLine();
            DeviceSettings device = _store.Device;
            sb.AppendLine("Open tasks: " + StateQuery.OpenTasks(state).Count
                + " · Active projects: " + state.Projects.Count(p => p.IsActive)
                + " · Active goals: " + state.Goals.Count(g => g.IsActive)
                + " · Memories: " + state.Memories.Count(m => !m.Deleted));
            sb.AppendLine("Google Calendar: " + (device.GoogleConnected
                ? "connected" + (device.LastGoogleSyncAt > 0 ? ", last sync " + TimeUtil.FormatDateTime(device.LastGoogleSyncAt) : "")
                : (String.IsNullOrWhiteSpace(device.GoogleClientId) ? "not configured" : "not connected"))
                + " · Sync: " + (_syncServer != null && _syncServer.Running ? "listening on port " + _syncServer.Port : "off")
                + " · Activity tracking: " + (device.ActivityEnabled ? "on" : "off"));
            sb.AppendLine("AI assistance: " + (device.LlmEnabled ? "enabled (" + device.LlmModel + " at " + device.LlmBaseUrl + ")" : "off (optional)")
                + " · Local fallback: " + (device.LlmFallbackEnabled ? device.LlmFallbackModel + " at " + device.LlmFallbackBaseUrl : "off")
                + " · Cloud voice: " + (device.UseCloudTts ? device.TtsModel + " (" + device.TtsVoice + ")" : "off"));
            _nowSummary.Text = sb.ToString();
            if (_todayToggleButton != null) _todayToggleButton.Text = _nowShowToday ? "Today ▴" : "Today ▾";
            if (_weekToggleButton != null) _weekToggleButton.Text = _nowShowWeek ? "This week ▴" : "This week ▾";
        }

        private void RefreshTasksLocked(long now)
        {
            bool showCompleted = _showCompleted.Checked;
            string selectedId = SelectedId(_taskList);
            List<TaskItem> tasks = _store.State.Tasks
                .Where(t => !t.Deleted && (showCompleted || t.IsOpen))
                .OrderBy(t => t.IsOpen ? 0 : 1)
                .ThenByDescending(t => PriorityEngine.Score(_store.State, t, now))
                .ThenBy(t => t.DueAt > 0 ? t.DueAt : long.MaxValue)
                .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _taskList.BeginUpdate();
            _taskList.Items.Clear();
            foreach (TaskItem task in tasks)
            {
                string due = task.DueAt > 0 ? TimeUtil.FormatDateTime(task.DueAt) : "";
                string priority = PriorityEngine.Explain(_store.State, task, now).Label;
                int estimate = StateQuery.EffectiveEstimate(_store.State.Settings, task);
                string estimateText = estimate + " min" + (task.EstimateMinutes <= 0 ? " (default)" : "");
                string project = StateQuery.ProjectTitle(_store.State, task.ProjectId);
                string repeats = String.IsNullOrEmpty(task.Recurrence) ? "" : RecurrenceRules.Describe(task.Recurrence);
                AddRow(_taskList, new string[] { task.Title, due, priority, estimateText, project, repeats, task.Status }, task, task.Id == selectedId);
            }
            _taskList.EndUpdate();
        }

        private void RefreshProjectsLocked(long now)
        {
            string selectedId = SelectedId(_projectList);
            _projectList.BeginUpdate();
            _projectList.Items.Clear();
            foreach (ProjectItem project in _store.State.Projects.Where(p => !p.Deleted).OrderByDescending(p => p.IsActive).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase))
            {
                GoalItem goal = _store.State.FindGoal(project.GoalId);
                AddRow(_projectList, new string[]
                {
                    project.Title, project.Status,
                    project.Deadline > 0 ? TimeUtil.FormatDate(project.Deadline) : "",
                    project.Importance + "/5",
                    goal == null ? "" : goal.Title,
                    project.BudgetMinutesPerWeek > 0 ? project.BudgetMinutesPerWeek + " min" : ""
                }, project, project.Id == selectedId);
            }
            _projectList.EndUpdate();
        }

        private void RefreshGoalsLocked(long now)
        {
            string selectedId = SelectedId(_goalList);
            _goalList.BeginUpdate();
            _goalList.Items.Clear();
            foreach (GoalItem goal in _store.State.Goals.Where(g => !g.Deleted).OrderByDescending(g => g.IsActive).ThenBy(g => g.Title, StringComparer.OrdinalIgnoreCase))
            {
                AddRow(_goalList, new string[]
                {
                    goal.Title, goal.Status,
                    goal.TargetDate > 0 ? TimeUtil.FormatDate(goal.TargetDate) : "",
                    goal.Importance + "/5",
                    goal.Horizon
                }, goal, goal.Id == selectedId);
            }
            _goalList.EndUpdate();
        }

        private void RefreshCalendarLocked(long now)
        {
            DeviceSettings device = _store.Device;
            string google;
            if (device.GoogleConnected) google = "Google Calendar: connected (read-only)" + (device.LastGoogleSyncAt > 0 ? ", last sync " + TimeUtil.FormatDateTime(device.LastGoogleSyncAt) : ", not synced yet");
            else if (String.IsNullOrWhiteSpace(device.GoogleClientId) || String.IsNullOrWhiteSpace(_store.Secrets.GoogleClientSecret)) google = "Google Calendar: not configured. Add a Google OAuth client ID and secret in Settings > AI & Google, then press Connect Google.";
            else google = "Google Calendar: ready to connect. Press Connect Google to open the browser consent page.";
            _googleStatus.Text = google;

            string selectedId = SelectedId(_eventList);
            long from = now - 7L * 86400000L;
            _eventList.BeginUpdate();
            _eventList.Items.Clear();
            foreach (CalendarEvent ev in _store.State.Events.Where(e => !e.Deleted && e.StartAt >= from).OrderBy(e => e.StartAt).ThenBy(e => e.Title))
            {
                string start = ev.AllDay ? TimeUtil.FormatDate(ev.StartAt) : TimeUtil.FormatDateTime(ev.StartAt);
                string end = ev.AllDay ? TimeUtil.FormatDate(Math.Max(ev.StartAt, ev.EndAt - 1000)) : TimeUtil.FormatTime(ev.EndAt);
                AddRow(_eventList, new string[]
                {
                    start, end, ev.Title, String.IsNullOrEmpty(ev.Source) ? "manual" : ev.Source,
                    ev.Busy ? "yes" : "no", ev.AllDay ? "yes" : "no"
                }, ev, ev.Id == selectedId);
            }
            _eventList.EndUpdate();
        }

        private void RefreshPlanLocked(long now)
        {
            _planText.Text = BuildPlanText(_store.State, now);
            _planText.SelectionStart = 0;
            _planText.SelectionLength = 0;
        }

        private static string BuildPlanText(AegisState state, long now)
        {
            PlanResult result = CapacityEngine.BuildPlan(state, now, 7);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("7-DAY PLAN  (built only from your own tasks, events, working hours and capacity)");
            sb.AppendLine("Available " + FormatMinutes(result.TotalAvailableMinutes) + " | planned " + FormatMinutes(result.TotalPlannedMinutes) + " | due within horizon " + FormatMinutes(result.TotalDueMinutes));
            double threshold = state.Settings.OvercommitThreshold;
            foreach (DayPlan day in result.Days)
            {
                sb.AppendLine();
                string flag = (day.AvailableMinutes > 0 && day.LoadRatio > threshold) || (day.AvailableMinutes <= 0 && day.PlannedMinutes > 0) ? "  ** OVERCOMMITTED **" : "";
                sb.AppendLine(TimeUtil.FormatDayLong(day.Date) + "   capacity " + day.CapacityMinutes + " min | events " + day.EventMinutes + " min | available " + day.AvailableMinutes + " min | planned " + day.PlannedMinutes + " min | load " + ((int)Math.Round(day.LoadRatio * 100)) + "%" + flag);
                foreach (string summary in day.EventSummaries) sb.AppendLine("      event   " + summary);
                foreach (PlanItem item in day.Items)
                {
                    string project = StateQuery.ProjectTitle(state, item.ProjectId);
                    sb.AppendLine("      " + TimeUtil.FormatMinuteOfDay(item.StartMinute) + " - " + TimeUtil.FormatMinuteOfDay(item.EndMinute) + "  " + item.Title + "  [" + item.Minutes + " min, " + item.PriorityLabel + " priority" + (project.Length > 0 ? ", " + project : "") + "]");
                }
                if (day.Items.Count == 0 && day.EventSummaries.Count == 0) sb.AppendLine("      (free)");
            }
            if (result.Unscheduled.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("UNSCHEDULED / DOES NOT FIT");
                foreach (UnscheduledTask item in result.Unscheduled)
                {
                    sb.AppendLine("      - " + item.Title + " (" + item.RemainingMinutes + " min" + (item.DueAt > 0 ? ", due " + TimeUtil.FormatDateTime(item.DueAt) : "") + ") — " + item.Reason + (item.DeadlineAtRisk ? "  [DEADLINE AT RISK]" : ""));
                }
            }
            List<RiskWarning> risks = RiskEngine.DetectAll(state, now, 7);
            if (risks.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("RISK WARNINGS");
                foreach (RiskWarning risk in risks.OrderByDescending(r => r.Severity)) sb.AppendLine("      ! " + risk.Detail);
            }
            return sb.ToString();
        }

        private static string FormatMinutes(int minutes)
        {
            if (minutes < 60) return minutes + " min";
            int hours = minutes / 60;
            int rest = minutes % 60;
            return hours + "h" + (rest > 0 ? " " + rest + "m" : "");
        }

        private void RefreshMemoryLocked()
        {
            string query = (_memorySearch.Text ?? "").Trim();
            string selectedId = SelectedId(_memoryList);
            _memoryList.BeginUpdate();
            _memoryList.Items.Clear();
            foreach (MemoryItem memory in _store.State.Memories
                .Where(m => !m.Deleted)
                .Where(m => query.Length == 0
                    || (m.Title ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || (m.Content ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || (m.Category ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                .OrderByDescending(m => m.Pinned).ThenByDescending(m => m.Importance).ThenByDescending(m => m.UpdatedAt))
            {
                string content = (memory.Content ?? "").Replace("\r", " ").Replace("\n", " ");
                if (content.Length > 240) content = content.Substring(0, 240) + "...";
                AddRow(_memoryList, new string[] { memory.Pinned ? "yes" : "", memory.Title, memory.Category, memory.Importance + "/5", content, memory.Source }, memory, memory.Id == selectedId);
            }
            _memoryList.EndUpdate();
        }

        private void RefreshActivityLocked(long now)
        {
            ActivitySummary summary = ActivityAnalytics.Summarize(_store.State, now - 7L * 86400000L, now);
            StringBuilder sb = new StringBuilder();
            if (summary.TotalMinutes == 0)
            {
                sb.AppendLine("No activity recorded in the last 7 days.");
            }
            else
            {
                sb.AppendLine("Last 7 days — tracked " + FormatMinutes(summary.TotalMinutes)
                    + " (focus " + FormatMinutes(summary.FocusMinutes)
                    + ", neutral " + FormatMinutes(summary.NeutralMinutes)
                    + ", distraction " + FormatMinutes(summary.DistractionMinutes)
                    + ", distraction ratio " + ((int)Math.Round(summary.DistractionRatio * 100)) + "%)");
                sb.AppendLine();
                sb.AppendLine("By device:");
                foreach (KeyValuePair<string, int> pair in summary.DeviceMinutes.OrderByDescending(p => p.Value))
                    sb.AppendLine("  " + pair.Key + " — " + FormatMinutes(pair.Value));
                sb.AppendLine();
                sb.AppendLine("By app (hourly buckets):");
                foreach (AppUsage app in summary.Apps.Take(25))
                    sb.AppendLine("  " + app.AppName + " [" + app.Category + "] — " + FormatMinutes(app.Minutes));
            }
            _activitySummary.Text = sb.ToString();
        }

        private void RefreshInsightsLocked(long now)
        {
            List<BehavioralInsight> insights = BehaviorEngine.Analyze(_store.State, now);
            _insightList.BeginUpdate();
            _insightList.Items.Clear();
            if (insights.Count == 0)
            {
                AddRow(_insightList, new string[] { "", "none", "No behavioural concerns detected yet", "Keep using Aegis: insights appear as tasks, work logs and (optionally) activity samples accumulate.", "" }, null, false);
            }
            else
            {
                foreach (BehavioralInsight insight in insights)
                {
                    string severity = insight.Severity >= 3 ? "High" : (insight.Severity == 2 ? "Medium" : "Low");
                    AddRow(_insightList, new string[] { severity, insight.Category, insight.Title, insight.Detail, insight.Recommendation }, insight, false);
                }
            }
            _insightList.EndUpdate();

            _decisionList.BeginUpdate();
            _decisionList.Items.Clear();
            foreach (DecisionRecord decision in _store.State.Decisions.Where(d => !d.Deleted).OrderByDescending(d => d.UpdatedAt).Take(100))
            {
                AddRow(_decisionList, new string[]
                {
                    TimeUtil.FormatDateTime(decision.CreatedAt),
                    (decision.Question ?? "").Replace("\r", " ").Replace("\n", " "),
                    decision.Verdict, decision.Confidence + "/5", decision.Mode
                }, decision, false);
            }
            _decisionList.EndUpdate();
        }
    }
}
