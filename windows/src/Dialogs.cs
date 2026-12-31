using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Aegis.Windows
{
    /// <summary>Small reusable helpers for building consistent WinForms dialogs.</summary>
    internal static class Ui
    {
        public static readonly Font BodyFont = new Font("Segoe UI", 9.5f);
        public static readonly Font BoldFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);

        public static Form Dialog(string title, int labelWidth, int controlWidth)
        {
            Form form = new Form();
            form.Text = title;
            form.AutoScaleMode = AutoScaleMode.Font;
            form.Font = BodyFont;
            form.AutoSize = true;
            form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            form.StartPosition = FormStartPosition.CenterParent;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelWidth));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, controlWidth));
            table.Dock = DockStyle.Fill;
            form.Controls.Add(table);
            form.Tag = table;
            return form;
        }

        public static TableLayoutPanel Table(Form form)
        {
            return (TableLayoutPanel)form.Tag;
        }

        public static int Row(Form form, string label, Control control)
        {
            TableLayoutPanel table = Table(form);
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Label caption = new Label();
            caption.Text = label;
            caption.AutoSize = true;
            caption.Anchor = AnchorStyles.Left;
            caption.Margin = new Padding(0, 7, 8, 4);
            table.Controls.Add(caption, 0, row);
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(0, 4, 0, 4);
            table.Controls.Add(control, 1, row);
            return row;
        }

        public static int FullRow(Form form, Control control)
        {
            TableLayoutPanel table = Table(form);
            int row = table.RowCount;
            table.RowCount = row + 1;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            control.Margin = new Padding(0, 6, 0, 4);
            table.Controls.Add(control, 0, row);
            table.SetColumnSpan(control, 2);
            return row;
        }

        public static Button[] AddButtons(Form form, string okText, EventHandler onOk)
        {
            FlowLayoutPanel panel = new FlowLayoutPanel();
            panel.FlowDirection = FlowDirection.RightToLeft;
            panel.AutoSize = true;
            panel.Dock = DockStyle.Fill;
            panel.Margin = new Padding(0, 10, 0, 0);
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            cancel.MinimumSize = new Size(86, 28);
            Button ok = new Button();
            ok.Text = okText;
            ok.AutoSize = true;
            ok.MinimumSize = new Size(86, 28);
            ok.Click += onOk;
            panel.Controls.Add(cancel);
            panel.Controls.Add(ok);
            FullRow(form, panel);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            return new Button[] { ok, cancel };
        }

        public static TextBox TextBox(string value, bool multiline)
        {
            TextBox box = new TextBox();
            box.Text = value ?? "";
            if (multiline)
            {
                box.Multiline = true;
                box.ScrollBars = ScrollBars.Vertical;
                box.Height = 70;
            }
            return box;
        }

        public static ComboBox Combo(IEnumerable<string> items, string selected, bool editable)
        {
            ComboBox combo = new ComboBox();
            combo.DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList;
            if (items != null)
                foreach (string item in items) combo.Items.Add(item);
            if (selected != null) combo.Text = selected;
            return combo;
        }

        public static NumericUpDown Number(int minimum, int maximum, int value, int increment)
        {
            NumericUpDown number = new NumericUpDown();
            number.Minimum = minimum;
            number.Maximum = maximum;
            number.Increment = increment;
            number.Value = Math.Max(minimum, Math.Min(maximum, value));
            return number;
        }

        public static DateTimePicker When(long millis, string format, bool optional)
        {
            DateTimePicker picker = new DateTimePicker();
            picker.Format = DateTimePickerFormat.Custom;
            picker.CustomFormat = format;
            picker.ShowCheckBox = optional;
            picker.Value = millis > 0 ? TimeUtil.MillsToLocal(millis) : DateTime.Now.AddHours(1);
            picker.Checked = millis > 0;
            return picker;
        }

        public static long PickerMillis(DateTimePicker picker, bool optional)
        {
            if (optional && !picker.Checked) return 0;
            return TimeUtil.DateTimeToMillis(picker.Value);
        }

        public static void Info(IWin32Window owner, string message)
        {
            MessageBox.Show(owner, message, "Aegis", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    public sealed class DialogOption
    {
        public DialogOption(string id, string text) { Id = id ?? ""; Text = text ?? ""; }
        public string Id { get; private set; }
        public string Text { get; private set; }
        public override string ToString() { return Text; }
    }

    /// <summary>Lets the user pick between ambiguous command candidates.</summary>
    public sealed class ChoiceDialog : Form
    {
        private readonly ListBox _list;
        public CandidateRef Selected { get; private set; }

        public ChoiceDialog(string prompt, string message, List<CandidateRef> candidates)
        {
            Text = prompt;
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(540, 340);
            Padding = new Padding(12);
            Label heading = new Label();
            heading.Text = message;
            heading.Dock = DockStyle.Top;
            heading.Height = 40;
            _list = new ListBox();
            _list.Dock = DockStyle.Fill;
            _list.IntegralHeight = false;
            foreach (CandidateRef candidate in candidates)
            {
                _list.Items.Add(new DialogOption(candidate.Id, candidate.Title + (String.IsNullOrWhiteSpace(candidate.Detail) ? "" : "  —  " + candidate.Detail)));
            }
            _list.DoubleClick += delegate { AcceptChoice(); };
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 40;
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            Button ok = new Button();
            ok.Text = "Choose";
            ok.AutoSize = true;
            ok.Click += delegate { AcceptChoice(); };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(_list);
            Controls.Add(heading);
            Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
            _candidates = candidates;
        }

        private readonly List<CandidateRef> _candidates;

        private void AcceptChoice()
        {
            int index = _list.SelectedIndex;
            if (index < 0 || index >= _candidates.Count)
            {
                Ui.Info(this, "Select one of the matches first.");
                return;
            }
            Selected = _candidates[index];
            DialogResult = DialogResult.OK;
            Close();
        }

        public static CandidateRef Pick(IWin32Window owner, string prompt, string message, List<CandidateRef> candidates)
        {
            using (ChoiceDialog dialog = new ChoiceDialog(prompt, message, candidates))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Selected : null;
            }
        }
    }

    public sealed class TextPromptDialog : Form
    {
        private readonly TextBox _box;
        public string Value { get; private set; }

        public TextPromptDialog(string title, string prompt, string initial, bool password)
        {
            Text = title;
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(460, 170);
            Padding = new Padding(12);
            Label label = new Label();
            label.Text = prompt;
            label.Dock = DockStyle.Top;
            label.Height = 44;
            _box = new TextBox();
            _box.Text = initial ?? "";
            _box.Dock = DockStyle.Top;
            if (password) _box.UseSystemPasswordChar = true;
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 42;
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            Button ok = new Button();
            ok.Text = "OK";
            ok.AutoSize = true;
            ok.Click += delegate
            {
                Value = _box.Text;
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(buttons);
            Controls.Add(_box);
            Controls.Add(label);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static bool Ask(IWin32Window owner, string title, string prompt, string initial, bool password, out string value)
        {
            using (TextPromptDialog dialog = new TextPromptDialog(title, prompt, initial, password))
            {
                value = dialog.ShowDialog(owner) == DialogResult.OK ? dialog.Value : null;
                return value != null;
            }
        }
    }

    /// <summary>Add/edit dialog for tasks. Mutates the task only after the user confirms valid input.</summary>
    public sealed class TaskEditDialog : Form
    {
        private readonly TaskItem _task;
        private readonly TextBox _title;
        private readonly TextBox _notes;
        private readonly ComboBox _project;
        private readonly ComboBox _goal;
        private readonly NumericUpDown _importance;
        private readonly NumericUpDown _estimate;
        private readonly NumericUpDown _confirmedProgress;
        private readonly NumericUpDown _remaining;
        private readonly DateTimePicker _due;
        private readonly ComboBox _recurrence;
        private readonly ComboBox _energy;
        private readonly TextBox _tags;
        private readonly ComboBox _status;

        public TaskEditDialog(TaskItem task, AegisState state, bool isNew)
        {
            _task = task;
            Form form = this;
            form.Text = isNew ? "New task" : "Edit task";
            // Rebuild using Ui helpers on this form.
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            Controls.Add(table);
            form.Tag = table;

            _title = Ui.TextBox(task.Title, false);
            Ui.Row(this, "Title", _title);
            _notes = Ui.TextBox(task.Notes, true);
            Ui.Row(this, "Notes", _notes);

            _project = new ComboBox();
            _project.DropDownStyle = ComboBoxStyle.DropDownList;
            _project.Items.Add(new DialogOption("", "(none)"));
            if (state != null)
                foreach (ProjectItem project in state.Projects.Where(p => !p.Deleted && (p.IsActive || p.Id == task.ProjectId)).OrderBy(p => p.Title))
                    _project.Items.Add(new DialogOption(project.Id, project.Title + (project.IsActive ? "" : " [" + project.Status + "]")));
            SelectOption(_project, task.ProjectId ?? "");
            Ui.Row(this, "Project", _project);

            _goal = new ComboBox();
            _goal.DropDownStyle = ComboBoxStyle.DropDownList;
            _goal.Items.Add(new DialogOption("", "(none)"));
            if (state != null)
                foreach (GoalItem goal in state.Goals.Where(g => !g.Deleted && (g.IsActive || g.Id == task.GoalId)).OrderBy(g => g.Title))
                    _goal.Items.Add(new DialogOption(goal.Id, goal.Title + (goal.IsActive ? "" : " [" + goal.Status + "]")));
            SelectOption(_goal, task.GoalId ?? "");
            Ui.Row(this, "Goal", _goal);

            _importance = Ui.Number(1, 5, task.Importance, 1);
            Ui.Row(this, "Importance (1-5)", _importance);
            _estimate = Ui.Number(0, 1440, task.EstimateMinutes, 5);
            Ui.Row(this, "Estimate minutes (0 = default)", _estimate);
            _confirmedProgress = Ui.Number(0, 1440, task.ConfirmedProgressMinutes, 5);
            Ui.Row(this, "Confirmed progress minutes", _confirmedProgress);
            _remaining = Ui.Number(0, 1440, task.RemainingMinutes, 5);
            Ui.Row(this, "Remaining override (0 = auto)", _remaining);
            _due = Ui.When(task.DueAt, "ddd yyyy-MM-dd HH:mm", true);
            Ui.Row(this, "Due (tick to set)", _due);

            _recurrence = Ui.Combo(new string[] { "", "every day", "every weekday", "every week", "every month", "every Monday", "every Friday", "every Monday and Wednesday" }, "", true);
            _recurrence.Text = String.IsNullOrEmpty(task.Recurrence) ? "" : RecurrenceRules.Describe(task.Recurrence);
            Ui.Row(this, "Recurrence", _recurrence);
            _energy = Ui.Combo(new string[] { "any", "low", "medium", "high" }, String.IsNullOrEmpty(task.Energy) ? "any" : task.Energy, false);
            Ui.Row(this, "Energy", _energy);
            _tags = Ui.TextBox(String.Join(", ", (task.Tags ?? new List<string>()).ToArray()), false);
            Ui.Row(this, "Tags (comma separated)", _tags);
            _status = Ui.Combo(new string[] { "open", "done", "cancelled" }, String.IsNullOrEmpty(task.Status) ? "open" : task.Status, false);
            Ui.Row(this, "Status", _status);

            Ui.AddButtons(this, isNew ? "Add task" : "Save", delegate { TryApply(); });
        }

        private static void SelectOption(ComboBox combo, string id)
        {
            int index = 0;
            for (int i = 0; i < combo.Items.Count; i++)
            {
                DialogOption option = combo.Items[i] as DialogOption;
                if (option != null && option.Id == id) { index = i; break; }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = index;
        }

        private static string SelectedId(ComboBox combo)
        {
            DialogOption option = combo.SelectedItem as DialogOption;
            return option == null ? "" : option.Id;
        }

        private void TryApply()
        {
            string title = _title.Text.Trim();
            if (title.Length == 0)
            {
                Ui.Info(this, "Enter a task title.");
                _title.Focus();
                return;
            }
            string recurrenceRaw = _recurrence.Text.Trim();
            string recurrence = recurrenceRaw.Length == 0 ? "" : RecurrenceRules.Normalize(recurrenceRaw);
            if (recurrenceRaw.Length > 0 && recurrence.Length == 0)
            {
                Ui.Info(this, "Recurrence not understood. Try: every day, every weekday, every Monday and Wednesday, every week, or every month.");
                _recurrence.Focus();
                return;
            }
            long now = TimeUtil.Now();
            long due = Ui.PickerMillis(_due, true);
            long oldDue = _task.DueAt;
            string oldStatus = _task.Status;

            _task.Title = title;
            _task.Notes = _notes.Text.Trim();
            _task.ProjectId = SelectedId(_project);
            _task.GoalId = SelectedId(_goal);
            _task.Importance = (int)_importance.Value;
            _task.EstimateMinutes = (int)_estimate.Value;
            _task.ConfirmedProgressMinutes = (int)_confirmedProgress.Value;
            _task.RemainingMinutes = (int)_remaining.Value;
            _task.DueAt = due;
            if (due != oldDue) _task.ReminderSentAt = 0;
            _task.Recurrence = recurrence;
            _task.Energy = Convert.ToString(_energy.SelectedItem ?? "any");
            List<string> tags = new List<string>();
            foreach (string raw in _tags.Text.Split(','))
            {
                string tag = raw.Trim();
                if (tag.Length > 0 && !tags.Contains(tag)) tags.Add(tag);
            }
            _task.Tags = tags;
            string status = Convert.ToString(_status.SelectedItem ?? "open");
            _task.Status = status;
            if (String.Equals(status, "done", StringComparison.OrdinalIgnoreCase))
            {
                if (!String.Equals(oldStatus, "done", StringComparison.OrdinalIgnoreCase) || _task.CompletedAt == 0)
                    _task.CompletedAt = now;
            }
            else
            {
                _task.CompletedAt = 0;
            }
            if (_task.CreatedAt == 0) _task.CreatedAt = now;
            _task.UpdatedAt = now;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static bool Edit(IWin32Window owner, AegisState state, TaskItem task, bool isNew)
        {
            using (TaskEditDialog dialog = new TaskEditDialog(task, state, isNew))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    public sealed class ProjectEditDialog : Form
    {
        private readonly ProjectItem _project;
        private readonly TextBox _title;
        private readonly TextBox _description;
        private readonly ComboBox _goal;
        private readonly NumericUpDown _importance;
        private readonly DateTimePicker _deadline;
        private readonly ComboBox _status;
        private readonly NumericUpDown _budget;
        private readonly NumericUpDown _minWeekly;
        private readonly TextBox _lifeArea;

        public ProjectEditDialog(ProjectItem project, AegisState state, bool isNew)
        {
            _project = project;
            Text = isNew ? "New project" : "Edit project";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            Controls.Add(table);
            Tag = table;

            _title = Ui.TextBox(project.Title, false);
            Ui.Row(this, "Title", _title);
            _description = Ui.TextBox(project.Description, true);
            Ui.Row(this, "Description", _description);
            _goal = new ComboBox();
            _goal.DropDownStyle = ComboBoxStyle.DropDownList;
            _goal.Items.Add(new DialogOption("", "(none)"));
            if (state != null)
                foreach (GoalItem goal in state.Goals.Where(g => !g.Deleted).OrderBy(g => g.Title))
                    _goal.Items.Add(new DialogOption(goal.Id, goal.Title));
            int selected = 0;
            for (int i = 0; i < _goal.Items.Count; i++)
            {
                DialogOption option = _goal.Items[i] as DialogOption;
                if (option != null && option.Id == (project.GoalId ?? "")) { selected = i; break; }
            }
            _goal.SelectedIndex = selected;
            Ui.Row(this, "Goal", _goal);
            _importance = Ui.Number(1, 5, project.Importance, 1);
            Ui.Row(this, "Importance (1-5)", _importance);
            _deadline = Ui.When(project.Deadline, "yyyy-MM-dd", true);
            Ui.Row(this, "Deadline (tick to set)", _deadline);
            _status = Ui.Combo(new string[] { "active", "paused", "completed" }, String.IsNullOrEmpty(project.Status) ? "active" : project.Status, false);
            Ui.Row(this, "Status", _status);
            _budget = Ui.Number(0, 10080, project.BudgetMinutesPerWeek, 30);
            Ui.Row(this, "Budget minutes per week (0 = none)", _budget);
            _minWeekly = Ui.Number(0, 10080, project.MinWeeklyMinutes, 15);
            Ui.Row(this, "Protected minimum weekly min", _minWeekly);
            _lifeArea = Ui.TextBox(project.LifeArea ?? "", false);
            Ui.Row(this, "Life area (optional)", _lifeArea);
            Ui.AddButtons(this, isNew ? "Add project" : "Save", delegate { TryApply(); });
        }

        private void TryApply()
        {
            string title = _title.Text.Trim();
            if (title.Length == 0) { Ui.Info(this, "Enter a project title."); _title.Focus(); return; }
            long now = TimeUtil.Now();
            DialogOption goal = _goal.SelectedItem as DialogOption;
            _project.Title = title;
            _project.Description = _description.Text.Trim();
            _project.GoalId = goal == null ? "" : goal.Id;
            _project.Importance = (int)_importance.Value;
            _project.Deadline = Ui.PickerMillis(_deadline, true);
            _project.Status = Convert.ToString(_status.SelectedItem ?? "active");
            _project.BudgetMinutesPerWeek = (int)_budget.Value;
            _project.MinWeeklyMinutes = (int)_minWeekly.Value;
            _project.LifeArea = _lifeArea.Text.Trim();
            if (_project.CreatedAt == 0) _project.CreatedAt = now;
            _project.UpdatedAt = now;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static bool Edit(IWin32Window owner, AegisState state, ProjectItem project, bool isNew)
        {
            using (ProjectEditDialog dialog = new ProjectEditDialog(project, state, isNew))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    public sealed class GoalEditDialog : Form
    {
        private readonly GoalItem _goal;
        private readonly TextBox _title;
        private readonly TextBox _description;
        private readonly NumericUpDown _importance;
        private readonly TextBox _horizon;
        private readonly DateTimePicker _target;
        private readonly ComboBox _status;

        public GoalEditDialog(GoalItem goal, bool isNew)
        {
            _goal = goal;
            Text = isNew ? "New goal" : "Edit goal";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
            Controls.Add(table);
            Tag = table;

            _title = Ui.TextBox(goal.Title, false);
            Ui.Row(this, "Title", _title);
            _description = Ui.TextBox(goal.Description, true);
            Ui.Row(this, "Description", _description);
            _importance = Ui.Number(1, 5, goal.Importance, 1);
            Ui.Row(this, "Importance (1-5)", _importance);
            _horizon = Ui.TextBox(goal.Horizon, false);
            Ui.Row(this, "Horizon (e.g. this semester)", _horizon);
            _target = Ui.When(goal.TargetDate, "yyyy-MM-dd", true);
            Ui.Row(this, "Target date (tick to set)", _target);
            _status = Ui.Combo(new string[] { "active", "paused", "completed" }, String.IsNullOrEmpty(goal.Status) ? "active" : goal.Status, false);
            Ui.Row(this, "Status", _status);
            Ui.AddButtons(this, isNew ? "Add goal" : "Save", delegate { TryApply(); });
        }

        private void TryApply()
        {
            string title = _title.Text.Trim();
            if (title.Length == 0) { Ui.Info(this, "Enter a goal title."); _title.Focus(); return; }
            long now = TimeUtil.Now();
            _goal.Title = title;
            _goal.Description = _description.Text.Trim();
            _goal.Importance = (int)_importance.Value;
            _goal.Horizon = _horizon.Text.Trim();
            _goal.TargetDate = Ui.PickerMillis(_target, true);
            _goal.Status = Convert.ToString(_status.SelectedItem ?? "active");
            if (_goal.CreatedAt == 0) _goal.CreatedAt = now;
            _goal.UpdatedAt = now;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static bool Edit(IWin32Window owner, GoalItem goal, bool isNew)
        {
            using (GoalEditDialog dialog = new GoalEditDialog(goal, isNew))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    public sealed class EventEditDialog : Form
    {
        private readonly CalendarEvent _event;
        private readonly TextBox _title;
        private readonly TextBox _notes;
        private readonly DateTimePicker _start;
        private readonly DateTimePicker _end;
        private readonly CheckBox _allDay;
        private readonly CheckBox _busy;

        public EventEditDialog(CalendarEvent calendarEvent, bool isNew)
        {
            _event = calendarEvent;
            Text = isNew ? "New calendar event" : "Edit calendar event";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 330));
            Controls.Add(table);
            Tag = table;

            _title = Ui.TextBox(calendarEvent.Title, false);
            Ui.Row(this, "Title", _title);
            _notes = Ui.TextBox(calendarEvent.Notes, true);
            Ui.Row(this, "Notes", _notes);
            _start = Ui.When(calendarEvent.StartAt, "yyyy-MM-dd HH:mm", false);
            if (calendarEvent.StartAt <= 0) _start.Value = DateTime.Now.Date.AddHours(9);
            Ui.Row(this, "Start", _start);
            _end = Ui.When(calendarEvent.EndAt, "yyyy-MM-dd HH:mm", false);
            if (calendarEvent.EndAt <= 0) _end.Value = _start.Value.AddHours(1);
            Ui.Row(this, "End", _end);
            _allDay = new CheckBox();
            _allDay.Text = "All-day event (does not consume capacity)";
            _allDay.Checked = calendarEvent.AllDay;
            Ui.Row(this, "", _allDay);
            _busy = new CheckBox();
            _busy.Text = "Busy (blocks free time for planning)";
            _busy.Checked = calendarEvent.Busy;
            Ui.Row(this, "", _busy);
            _allDay.CheckedChanged += delegate { ApplyAllDayFormat(); };
            ApplyAllDayFormat();
            Ui.AddButtons(this, isNew ? "Add event" : "Save", delegate { TryApply(); });
        }

        private void ApplyAllDayFormat()
        {
            string format = _allDay.Checked ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm";
            _start.Format = DateTimePickerFormat.Custom;
            _end.Format = DateTimePickerFormat.Custom;
            _start.CustomFormat = format;
            _end.CustomFormat = format;
            _busy.Enabled = !_allDay.Checked;
        }

        private void TryApply()
        {
            string title = _title.Text.Trim();
            if (title.Length == 0) { Ui.Info(this, "Enter an event title."); _title.Focus(); return; }
            long start;
            long end;
            if (_allDay.Checked)
            {
                DateTime s = _start.Value.Date;
                DateTime e = _end.Value.Date;
                if (e <= s) e = s.AddDays(1);
                start = TimeUtil.DateTimeToMillis(s);
                end = TimeUtil.DateTimeToMillis(e);
            }
            else
            {
                if (_end.Value <= _start.Value)
                {
                    Ui.Info(this, "The end time must be after the start time.");
                    _end.Focus();
                    return;
                }
                start = TimeUtil.DateTimeToMillis(_start.Value);
                end = TimeUtil.DateTimeToMillis(_end.Value);
            }
            long now = TimeUtil.Now();
            _event.Title = title;
            _event.Notes = _notes.Text.Trim();
            _event.StartAt = start;
            _event.EndAt = end;
            _event.AllDay = _allDay.Checked;
            _event.Busy = _allDay.Checked ? false : _busy.Checked;
            if (String.IsNullOrEmpty(_event.Source)) _event.Source = "manual";
            if (_event.CreatedAt == 0) _event.CreatedAt = now;
            _event.UpdatedAt = now;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static bool Edit(IWin32Window owner, CalendarEvent calendarEvent, bool isNew)
        {
            using (EventEditDialog dialog = new EventEditDialog(calendarEvent, isNew))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    public sealed class MemoryEditDialog : Form
    {
        private readonly MemoryItem _memory;
        private readonly TextBox _title;
        private readonly TextBox _content;
        private readonly ComboBox _category;
        private readonly NumericUpDown _importance;
        private readonly CheckBox _pinned;

        public MemoryEditDialog(MemoryItem memory, bool isNew)
        {
            _memory = memory;
            Text = isNew ? "New memory" : "Edit memory";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Padding = new Padding(12);
            TableLayoutPanel table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 360));
            Controls.Add(table);
            Tag = table;

            _title = Ui.TextBox(memory.Title, false);
            Ui.Row(this, "Title", _title);
            _content = Ui.TextBox(memory.Content, true);
            _content.Height = 110;
            Ui.Row(this, "Content", _content);
            _category = Ui.Combo(new string[] { "fact", "preference", "person", "routine", "context", "other" }, String.IsNullOrEmpty(memory.Category) ? "fact" : memory.Category, true);
            Ui.Row(this, "Category", _category);
            _importance = Ui.Number(1, 5, memory.Importance, 1);
            Ui.Row(this, "Importance (1-5)", _importance);
            _pinned = new CheckBox();
            _pinned.Text = "Pinned (always considered)";
            _pinned.Checked = memory.Pinned;
            Ui.Row(this, "", _pinned);
            Ui.AddButtons(this, isNew ? "Add memory" : "Save", delegate { TryApply(); });
        }

        private void TryApply()
        {
            string content = _content.Text.Trim();
            string title = _title.Text.Trim();
            if (content.Length == 0)
            {
                Ui.Info(this, "Enter what Aegis should remember.");
                _content.Focus();
                return;
            }
            if (title.Length == 0) title = content.Length > 60 ? content.Substring(0, 60).TrimEnd() + "..." : content;
            long now = TimeUtil.Now();
            _memory.Title = title;
            _memory.Content = content;
            _memory.Category = String.IsNullOrWhiteSpace(_category.Text) ? "fact" : _category.Text.Trim().ToLowerInvariant();
            _memory.Importance = (int)_importance.Value;
            _memory.Pinned = _pinned.Checked;
            _memory.Source = String.IsNullOrEmpty(_memory.Source) ? "user" : _memory.Source;
            if (_memory.CreatedAt == 0) _memory.CreatedAt = now;
            _memory.UpdatedAt = now;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static bool Edit(IWin32Window owner, MemoryItem memory, bool isNew)
        {
            using (MemoryEditDialog dialog = new MemoryEditDialog(memory, isNew))
                return dialog.ShowDialog(owner) == DialogResult.OK;
        }
    }

    /// <summary>Collects export/import backup choices and the passphrase.</summary>
    public sealed class BackupDialog : Form
    {
        public bool ExportMode { get; private set; }
        public string Passphrase { get; private set; }

        public BackupDialog(bool exportMode)
        {
            ExportMode = exportMode;
            Text = exportMode ? "Export encrypted backup" : "Import encrypted backup";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(480, 190);
            Padding = new Padding(12);
            Label info = new Label();
            info.Dock = DockStyle.Top;
            info.Height = 44;
            info.Text = exportMode
                ? "The backup contains tasks, projects, goals, calendar events, memories, work logs, decisions, activity summaries and settings, encrypted with your passphrase (AES-256 + HMAC). Secrets and API keys are never exported."
                : "Select an Aegis backup file and enter the passphrase used when it was exported. Importing replaces the current data on this PC (the current files are kept as .bak).";
            TableLayoutPanel table = new TableLayoutPanel();
            table.Dock = DockStyle.Top;
            table.ColumnCount = 2;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.RowCount = 2;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            TextBox pass = new TextBox();
            pass.UseSystemPasswordChar = true;
            pass.Dock = DockStyle.Fill;
            TextBox confirm = new TextBox();
            confirm.UseSystemPasswordChar = true;
            confirm.Dock = DockStyle.Fill;
            table.Controls.Add(new Label { Text = "Passphrase", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 0);
            table.Controls.Add(pass, 1, 0);
            if (exportMode)
            {
                table.Controls.Add(new Label { Text = "Confirm passphrase", TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill }, 0, 1);
                table.Controls.Add(confirm, 1, 1);
            }
            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.FlowDirection = FlowDirection.RightToLeft;
            buttons.Height = 42;
            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.DialogResult = DialogResult.Cancel;
            cancel.AutoSize = true;
            Button ok = new Button();
            ok.Text = exportMode ? "Choose file..." : "Choose file...";
            ok.AutoSize = true;
            ok.Click += delegate
            {
                string value = pass.Text;
                if (value.Length < 8)
                {
                    Ui.Info(this, "Use a passphrase of at least 8 characters.");
                    pass.Focus();
                    return;
                }
                if (exportMode && value != confirm.Text)
                {
                    Ui.Info(this, "The passphrases do not match.");
                    confirm.Focus();
                    return;
                }
                Passphrase = value;
                DialogResult = DialogResult.OK;
                Close();
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            Controls.Add(buttons);
            Controls.Add(table);
            Controls.Add(info);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static bool Ask(IWin32Window owner, bool exportMode, out string passphrase)
        {
            passphrase = null;
            using (BackupDialog dialog = new BackupDialog(exportMode))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
                passphrase = dialog.Passphrase;
                return true;
            }
        }
    }

    /// <summary>
    /// Lets the user inspect, edit, or pick an alternative candidate for a low-confidence or
    /// uncalibrated voice transcript before executing any command.
    /// </summary>
    public sealed class VoiceConfirmDialog : Form
    {
        private readonly TextBox _transcript;
        private readonly ListBox _candidates;

        public string SelectedTranscript { get; private set; }

        public VoiceConfirmDialog(SpeechRecognitionResult result, string reason)
        {
            Text = "Confirm voice command";
            AutoScaleMode = AutoScaleMode.Font;
            Font = Ui.BodyFont;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(520, 310);

            string conf = result.ConfidenceUnknown
                ? "n/a (uncalibrated backend)"
                : ((int)Math.Round(Math.Max(0f, Math.Min(1f, result.Confidence)) * 100f)) + "%";

            Label header = new Label();
            header.Text = reason + Environment.NewLine
                + "Engine: " + result.Engine + "  |  Language: " + result.Language + "  |  Confidence: " + conf + Environment.NewLine
                + "Microphone: " + result.Microphone;
            header.Location = new Point(14, 12);
            header.Size = new Size(492, 54);
            header.ForeColor = Color.DarkSlateBlue;

            Label editLabel = new Label();
            editLabel.Text = "Edit transcript or confirm as heard:";
            editLabel.Location = new Point(14, 72);
            editLabel.AutoSize = true;

            _transcript = new TextBox();
            _transcript.Location = new Point(14, 92);
            _transcript.Size = new Size(492, 24);
            _transcript.Text = result.Transcript ?? "";

            Label altLabel = new Label();
            altLabel.Text = "Alternative candidates (double-click or select to use):";
            altLabel.Location = new Point(14, 126);
            altLabel.AutoSize = true;

            _candidates = new ListBox();
            _candidates.Location = new Point(14, 146);
            _candidates.Size = new Size(492, 102);
            if (result.Alternatives != null && result.Alternatives.Count > 0)
            {
                foreach (SpeechCandidate cand in result.Alternatives)
                    _candidates.Items.Add(cand);
            }
            else
            {
                _candidates.Items.Add("(no additional candidates reported by recognizer)");
                _candidates.Enabled = false;
            }
            _candidates.SelectedIndexChanged += delegate
            {
                SpeechCandidate picked = _candidates.SelectedItem as SpeechCandidate;
                if (picked != null) _transcript.Text = picked.Text;
            };
            _candidates.DoubleClick += delegate
            {
                SpeechCandidate picked = _candidates.SelectedItem as SpeechCandidate;
                if (picked != null)
                {
                    _transcript.Text = picked.Text;
                    SelectedTranscript = _transcript.Text.Trim();
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };

            Button ok = new Button();
            ok.Text = "Run command";
            ok.Location = new Point(296, 262);
            ok.Size = new Size(112, 30);
            ok.Click += delegate
            {
                SelectedTranscript = _transcript.Text.Trim();
                if (SelectedTranscript.Length == 0)
                {
                    Ui.Info(this, "Enter or pick a command, or press Cancel.");
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.Location = new Point(416, 262);
            cancel.Size = new Size(90, 30);
            cancel.DialogResult = DialogResult.Cancel;

            Controls.Add(header);
            Controls.Add(editLabel);
            Controls.Add(_transcript);
            Controls.Add(altLabel);
            Controls.Add(_candidates);
            Controls.Add(ok);
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        public static bool Confirm(IWin32Window owner, SpeechRecognitionResult result, string reason, out string finalTranscript)
        {
            finalTranscript = null;
            using (VoiceConfirmDialog dialog = new VoiceConfirmDialog(result, reason))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return false;
                finalTranscript = dialog.SelectedTranscript;
                return !String.IsNullOrWhiteSpace(finalTranscript);
            }
        }
    }
}
