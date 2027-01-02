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
        private readonly LocalStore _store;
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

        private Panel _workspace;
        private Panel[] _workspacePages;
        private ToolStripMenuItem _workspaceMenu;
        private static readonly string[] WorkspaceNames = { "Dashboard", "Tasks", "Projects & goals", "Calendar", "Plan", "Memory", "Activity", "Insights" };
        private NotifyIcon _tray;
        private System.Windows.Forms.Timer _timer;
        private bool _allowClose;

        // Now tab
        private Label _focusLabel;
        private Label _focusDetailLabel, _focusCountdown, _nextTitle, _nextCountdown, _nextDetail, _timeline, _weeklyCapacity, _warnings;
        private NowItem _nextCommitment;
        private Button _focusStartButton;
        private Button _focusPauseButton, _focusResumeButton, _focusCompleteButton;
        private Button _todayToggleButton, _weekToggleButton;
        private bool _nowShowToday, _nowShowWeek;
        private RichTextBox _transcript;
        private TextBox _input;
        private StatusStrip _statusStrip;
        private ToolStripStatusLabel _statusLabel, _phaseLabel;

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

        public MainForm(bool startInBackground) : this(startInBackground, new LocalStore()) { }

        internal MainForm(bool startInBackground, LocalStore store)
        {
            _store = store;
            _startInBackground = startInBackground;
            _store.Load();
            lock (_stateGate)
            {
                long now = TimeUtil.Now();
                if (RecurrenceEngine.Materialize(_store.State, now, 7) > 0) _store.SaveState();
                if (StateQuery.PruneOldActivities(_store.State, now) > 0) _store.SaveState();
            }
            Text = "Aegis";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(560, 440);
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
            Resize += delegate { if (WindowState == FormWindowState.Minimized) MinimizeToTray(); };
            UpdateSyncServer();
            RefreshAll();
            AppendTranscript("Aegis", "Ready. Ask a question or press Mic to start a voice turn.", UiTheme.Text);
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
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowCount = 4;
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            MenuStrip navigation = new MenuStrip { Dock = DockStyle.Fill, GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(8, 5, 8, 5) };
            var brand = new ToolStripLabel("AEGIS") { Font = new Font("Segoe UI Semibold", 13) };
            navigation.Items.Add(brand);
            _workspaceMenu = new ToolStripMenuItem("Dashboard");
            for (int index = 0; index < WorkspaceNames.Length; index++)
            {
                int target = index;
                AddMenuAction(_workspaceMenu, WorkspaceNames[index], delegate { ShowWorkspace(target); });
            }
            var actions = new ToolStripMenuItem("Actions");
            AddMenuAction(actions, "Read reply", delegate { Speak(_lastSpokenReply, true); });
            AddMenuAction(actions, "Stop speech", delegate { StopSpeech(); });
            var mute = new ToolStripMenuItem("Mute voice");
            actions.DropDownOpening += delegate { mute.Text = _store.Device.SpeechMuted ? "Unmute voice" : "Mute voice"; };
            mute.Click += delegate
            {
                lock (_stateGate)
                {
                    _store.Device.SpeechMuted = !_store.Device.SpeechMuted;
                    _store.SaveDevice();
                }
                if (_store.Device.SpeechMuted)
                {
                    _speechTurn++;
                    _followUpArmed = false;
                    _speech.Stop();
                }
                SetStatus(_store.Device.SpeechMuted ? "Voice muted" : "Voice unmuted");
            };
            actions.DropDownItems.Add(mute);
            AddMenuAction(actions, "Edit transcript", delegate { EditVoiceTranscript(); });
            AddMenuAction(actions, "Voice diagnostics", delegate { ShowVoiceDiagnostics(); });
            AddMenuAction(actions, "Ask AI directly", delegate { AskAiButton(); });
            actions.DropDownItems.Add(new ToolStripSeparator());
            AddMenuAction(actions, "Morning briefing", delegate { ShowBriefing(BriefingKind.Morning); });
            AddMenuAction(actions, "Evening briefing", delegate { ShowBriefing(BriefingKind.Evening); });
            AddMenuAction(actions, "Weekly review", delegate { ShowBriefing(BriefingKind.Weekly); });
            actions.DropDownItems.Add(new ToolStripSeparator());
            AddMenuAction(actions, "Sync now", delegate { SyncNow(); });
            AddMenuAction(actions, "Back up or restore", delegate { BackupRestore(); });
            AddMenuAction(actions, "Import roadmap", delegate { ImportRoadmap(); });
            actions.DropDownItems.Add(new ToolStripSeparator());
            AddMenuAction(actions, "Minimize to tray", delegate { MinimizeToTray(); });
            AddMenuAction(actions, "Exit Aegis", delegate { _allowClose = true; Close(); });
            navigation.Items.AddRange(new ToolStripItem[] { _workspaceMenu, actions });
            MainMenuStrip = navigation;

            _workspace = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Tag = UiTheme.Bg };
            _workspacePages = new[] { BuildNowTab(), BuildTasksTab(), BuildProjectsGoalsTab(), BuildCalendarTab(),
                BuildPlanTab(), BuildMemoryTab(), BuildActivityTab(), BuildInsightsTab() };
            foreach (var page in _workspacePages) page.Dock = DockStyle.Fill;
            ShowWorkspace(0);
            Disposed += delegate
            {
                foreach (var page in _workspacePages)
                    if (!page.IsDisposed) page.Dispose();
            };

            _statusStrip = new StatusStrip();
            _statusStrip.Dock = DockStyle.Fill;
            _statusStrip.SizingGrip = false;
            _statusStrip.ShowItemToolTips = true;
            _phaseLabel = new ToolStripStatusLabel("Ready") { Font = new Font("Segoe UI Semibold", 10), Padding = new Padding(10, 3, 8, 3) };
            _statusStrip.Items.Add(_phaseLabel);
            _statusLabel = new ToolStripStatusLabel();
            _statusLabel.Spring = true;
            _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            _statusLabel.Text = "Microphone off";
            _statusStrip.Items.Add(_statusLabel);

            root.Controls.Add(navigation, 0, 0);
            root.Controls.Add(_workspace, 0, 1);
            root.Controls.Add(BuildComposer(), 0, 2);
            root.Controls.Add(_statusStrip, 0, 3);
            Controls.Add(root);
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
        private void ShowWorkspace(int index)
        {
            var page = _workspacePages[index];
            if (page.Parent != _workspace)
            {
                _workspace.SuspendLayout();
                _workspace.Controls.Clear();
                _workspace.Controls.Add(page);
                _workspace.ResumeLayout();
            }
            _workspaceMenu.Text = WorkspaceNames[index];
        }

        private static void AddMenuAction(ToolStripMenuItem menu, string name, Action action)
        {
            menu.DropDownItems.Add(name, null, delegate { action(); });
        }

        private TableLayoutPanel BuildComposer()
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, Padding = new Padding(8, 6, 12, 6) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int index = 0; index < 3; index++) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _input = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.None, Font = new Font("Segoe UI", 12),
                AccessibleName = "Message Aegis" };
            var inputWell = new Panel { Anchor = AnchorStyles.Left | AnchorStyles.Right, Height = 34, Tag = UiTheme.SurfaceAlt, Padding = new Padding(11, 7, 8, 5),
                Margin = new Padding(4, 4, 4, 4), MinimumSize = new Size(80, 32) };
            inputWell.Controls.Add(_input);
            inputWell.Click += delegate { _input.Focus(); };
            inputWell.Paint += delegate(object sender, PaintEventArgs args)
            {
                using (var border = new Pen(_input.Focused ? UiTheme.Primary : UiTheme.Border))
                    args.Graphics.DrawRectangle(border, 0, 0, inputWell.Width - 1, inputWell.Height - 1);
            };
            _input.Enter += delegate { inputWell.Invalidate(); };
            _input.Leave += delegate { inputWell.Invalidate(); };
            _input.KeyDown += delegate(object sender, KeyEventArgs args)
            {
                if (args.KeyCode != Keys.Enter) return;
                args.SuppressKeyPress = true;
                ShowWorkspace(0);
                RunCommand(_input.Text, false);
            };
            row.Controls.Add(inputWell, 0, 0);
            var send = MakeButton("Send", delegate { ShowWorkspace(0); RunCommand(_input.Text, false); });
            send.Tag = UiTheme.Primary;
            row.Controls.Add(send, 1, 0);
            row.Controls.Add(MakeButton("Mic", delegate { ShowWorkspace(0); StartPushToTalk(); }), 2, 0);
            row.Controls.Add(MakeButton("Settings", delegate { OpenSettings(); }), 3, 0);
            return row;
        }

        private static TableLayoutPanel DashboardCard(string caption)
        {
            var card = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Padding = new Padding(14, 9, 14, 12), Margin = new Padding(5) };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.Controls.Add(DashboardLabel(caption, 9, UiTheme.Primary, true));
            card.SizeChanged += delegate
            {
                int width = Math.Max(40, card.ClientSize.Width - card.Padding.Horizontal - 8);
                foreach (Label label in card.Controls.OfType<Label>()) label.MaximumSize = new Size(width, 0);
            };
            return card;
        }

        private static Label DashboardLabel(string text, float size, Color color, bool heading = false)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Top,
                Margin = new Padding(3, 4, 3, 4), MaximumSize = new Size(390, 0),
                Font = new Font(heading ? "Segoe UI Semibold" : "Segoe UI", size), ForeColor = color };
        }

        private Panel BuildNowTab()
        {
            var page = new Panel { Tag = UiTheme.Bg };
            var viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8), Tag = UiTheme.Bg };
            var grid = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Tag = UiTheme.Bg };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));

            var focus = DashboardCard("DO THIS NOW");
            focus.Tag = UiTheme.PrimarySoft;
            _focusLabel = DashboardLabel("", 23, UiTheme.Text, true);
            _focusCountdown = DashboardLabel("", 19, UiTheme.Primary, true);
            _focusDetailLabel = DashboardLabel("", 10, UiTheme.Muted);
            focus.Controls.Add(_focusLabel);
            focus.Controls.Add(_focusCountdown);
            focus.Controls.Add(_focusDetailLabel);
            _focusStartButton = MakeButton("Start focus", delegate { FocusButtonAction("start", 25); });
            _focusPauseButton = MakeButton("Pause", delegate { FocusButtonAction("pause", 0); });
            _focusResumeButton = MakeButton("Resume", delegate { FocusButtonAction("resume", 0); });
            _focusCompleteButton = MakeButton("Finish", delegate { FocusButtonAction("complete", 0); });
            var focusMenu = new ContextMenuStrip();
            focusMenu.Items.Add("Start 15-minute focus", null, delegate { FocusButtonAction("start", 15); });
            focusMenu.Items.Add("Start 45-minute focus", null, delegate { FocusButtonAction("start", 45); });
            focusMenu.Items.Add("Take a 5-minute break", null, delegate { FocusButtonAction("break", 5); });
            focusMenu.Items.Add("Cancel focus session", null, delegate { FocusButtonAction("cancel", 0); });
            var secondary = MakeButton("Focus options", delegate { });
            secondary.Click += delegate
            {
                focusMenu.Items[0].Enabled = _focusStartButton.Visible;
                focusMenu.Items[1].Enabled = _focusStartButton.Visible;
                focusMenu.Items[3].Enabled = !_focusStartButton.Visible;
                focusMenu.Show(secondary, new Point(0, secondary.Height));
            };
            var buttons = ButtonBar(_focusStartButton, _focusPauseButton, _focusResumeButton, _focusCompleteButton, secondary);
            buttons.Dock = DockStyle.Top;
            buttons.AutoSize = true;
            buttons.WrapContents = true;
            focus.Controls.Add(buttons);

            var next = DashboardCard("NEXT COMMITMENT");
            _nextTitle = DashboardLabel("", 16, UiTheme.Text, true);
            _nextCountdown = DashboardLabel("", 14, UiTheme.Primary, true);
            _nextDetail = DashboardLabel("", 10, UiTheme.Muted);
            next.Controls.Add(_nextTitle);
            next.Controls.Add(_nextCountdown);
            next.Controls.Add(_nextDetail);
            var timeline = DashboardCard("TODAY");
            _timeline = DashboardLabel("", 11, UiTheme.Text);
            _todayToggleButton = MakeButton("Full schedule", delegate { _nowShowToday = !_nowShowToday; RefreshAll(); });
            timeline.Controls.Add(_timeline);
            timeline.Controls.Add(_todayToggleButton);
            var weekly = DashboardCard("WEEKLY CAPACITY");
            _weeklyCapacity = DashboardLabel("", 11, UiTheme.Text);
            _warnings = DashboardLabel("", 10, UiTheme.Warn);
            _weekToggleButton = MakeButton("Weekly details", delegate { _nowShowWeek = !_nowShowWeek; RefreshAll(); });
            weekly.Controls.Add(_weeklyCapacity);
            weekly.Controls.Add(_warnings);
            weekly.Controls.Add(_weekToggleButton);

            var conversation = DashboardCard("CONVERSATION");
            var overview = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, Margin = Padding.Empty, Tag = UiTheme.Bg };
            overview.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var card in new[] { focus, next, timeline, weekly }) overview.Controls.Add(card);
            _transcript = new RichTextBox { Dock = DockStyle.Top, Height = 166, ReadOnly = true, BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 11), DetectUrls = false, AccessibleName = "Conversation transcript" };
            conversation.Controls.Add(_transcript);
            int columns = 0;
            Action arrange = delegate
            {
                int desired = viewport.ClientSize.Width >= TextRenderer.MeasureText(new string('M', 75), Font).Width ? 2 : 1;
                if (columns == desired) return;
                columns = desired;
                grid.SuspendLayout();
                grid.Controls.Clear();
                grid.ColumnCount = columns;
                grid.Controls.Add(overview, 0, 0);
                grid.Controls.Add(conversation, columns == 2 ? 1 : 0, columns == 2 ? 0 : 1);
                _transcript.Height = columns == 2 ? 320 : 200;
                grid.ResumeLayout();
            };
            viewport.Controls.Add(grid);
            page.Controls.Add(viewport);
            viewport.SizeChanged += delegate { arrange(); };
            arrange();
            return page;
        }

        // ----------------------------------------------------------------------------------------
        // Tasks tab
        // ----------------------------------------------------------------------------------------
        private Panel BuildTasksTab()
        {
            var page = new Panel();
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

        private Panel BuildProjectsGoalsTab()
        {
            var page = new Panel();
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
        private Panel BuildCalendarTab()
        {
            var page = new Panel();
            page.Padding = new Padding(8);
            TableLayoutPanel layout = new TableLayoutPanel();
            layout.Dock = DockStyle.Fill;
            layout.ColumnCount = 1;
            layout.RowCount = 3;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            FlowLayoutPanel bar = ButtonBar(
                MakeButton("Connect Google", delegate { ConnectGoogle(); }),
                MakeButton("Sync Google", delegate { SyncGoogle(); }),
                MakeButton("Disconnect Google", delegate { DisconnectGoogle(); }),
                MakeButton("Add event", delegate { AddEvent(); }),
                MakeButton("Edit event", delegate { EditEvent(); }),
                MakeButton("Delete event", delegate { DeleteEvent(); }));

            _googleStatus = new Label();
            bar.AutoSize = true;
            _googleStatus.AutoSize = true;
            _googleStatus.Dock = DockStyle.Top;
            layout.SizeChanged += delegate { _googleStatus.MaximumSize = new Size(Math.Max(80, layout.Width - 10), 0); };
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
        private Panel BuildPlanTab()
        {
            var page = new Panel();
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
        private Panel BuildMemoryTab()
        {
            var page = new Panel();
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
        private Panel BuildActivityTab()
        {
            var page = new Panel();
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
        private Panel BuildInsightsTab()
        {
            var page = new Panel();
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
            _focusLabel.Text = title;
            _focusCountdown.Text = timeLine;
            _focusDetailLabel.Text = snapshot.DoThisNow.Detail;
            bool idle = focus.State != "active" && focus.State != "paused" && focus.State != "break";
            _focusStartButton.Visible = idle;
            _focusPauseButton.Visible = focus.State == "active";
            _focusResumeButton.Visible = focus.State == "paused" || focus.State == "break";
            _focusCompleteButton.Visible = !idle;
        }

        private void RefreshNowSummaryLocked(long now)
        {
            NowSnapshot snapshot = NowBriefing.Build(_store.State, _store.Device, now);
            _nextCommitment = snapshot.NextCommitment;
            _nextTitle.Text = _nextCommitment.Title;
            RefreshCommitmentCountdown(now);
            _nextDetail.Text = String.Join(Environment.NewLine, new[] { snapshot.NextCommitment.Time, snapshot.NextCommitment.Detail }
                .Where(value => !String.IsNullOrWhiteSpace(value)).ToArray());
            _timeline.Text = snapshot.TodayItems.Count == 0 ? "Nothing else scheduled today." :
                String.Join(Environment.NewLine, snapshot.TodayItems.Take(_nowShowToday ? Int32.MaxValue : 4)
                    .Select(item => item.Title + "  ·  " + item.Detail).ToArray());
            _todayToggleButton.Visible = snapshot.TodayItems.Count > 4;
            _todayToggleButton.Text = _nowShowToday ? "Show less" : "Full schedule";
            _weeklyCapacity.Text = snapshot.Weekly.Message + Environment.NewLine
                + String.Join(Environment.NewLine, snapshot.ThisWeekItems.Take(_nowShowWeek ? Int32.MaxValue : 1)
                    .Select(item => item.Detail).ToArray());
            _warnings.Text = String.Join(Environment.NewLine, snapshot.PressingIssues.Take(3)
                .Select(item => item.Title + "  ·  " + item.Detail).ToArray());
            _warnings.Visible = _warnings.Text.Length > 0;
            _weekToggleButton.Visible = snapshot.ThisWeekItems.Count > 1;
            _weekToggleButton.Text = _nowShowWeek ? "Show less" : "Weekly details";
        }

        private void RefreshCommitmentCountdown(long now)
        {
            long at = _nextCommitment == null ? 0 : _nextCommitment.At;
            _nextCountdown.Visible = at > 0;
            if (at <= 0) return;
            long minutes = Math.Max(0, (long)Math.Ceiling((at - now) / 60000.0));
            _nextCountdown.Text = minutes == 0 ? "Now" : minutes < 60 ? "In " + minutes + " min"
                : minutes < 1440 ? "In " + minutes / 60 + " h " + minutes % 60 + " min"
                : "In " + minutes / 1440 + " d " + (minutes % 1440) / 60 + " h";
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
            else if (String.IsNullOrWhiteSpace(device.GoogleClientId) || String.IsNullOrWhiteSpace(_store.Secrets.GoogleClientSecret)) google = "Google Calendar: not configured. Add a Google OAuth client ID and secret in Settings > Calendar, then press Connect Google.";
            else google = "Google Calendar: ready to connect. Press Connect Google to open the browser consent page.";
            if (!String.IsNullOrWhiteSpace(device.LastGoogleSyncError))
                google += Environment.NewLine + device.LastGoogleSyncError;
            _googleStatus.Text = google;

            string selectedId = SelectedId(_eventList);
            long from = now - _store.State.Settings.CalendarPastDays * 86400000L;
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
