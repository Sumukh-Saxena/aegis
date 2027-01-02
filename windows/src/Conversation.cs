using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    public sealed class ConversationSession
    {
        private string _taskId = "";
        private string _moveTitle;
        private string _dayIntent;
        private string _period = "";
        private long _day;

        private static string Clean(string value)
        {
            return Regex.Replace((value ?? "").Replace('’', '\''), @"\s+", " ").Trim();
        }

        public ParsedCommand Parse(string input, long now)
        {
            string text = Clean(input).TrimEnd('.', '!', '?', ',', ' ').Trim();
            text = Regex.Replace(text, @"^(?:(?:hey|hi|hello|okay|ok|um|uh|well|aegis|please|good morning|good afternoon|good evening)[\s,]+(?=.)|(?:can|could|would) you\s+)+", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"[,\s]+please$", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"^(?:(?:actually|sorry)[,\s]+(?:forget that[.!?,\s]+)?|(?:no|wait)[,\s]+(?=move|reschedule))", "", RegexOptions.IgnoreCase);
            string key = Regex.Replace(text.ToLowerInvariant(), @"\bwhat'?s\b", "what is");
            key = Regex.Replace(key, @"\bi'?m\b", "i am");
            key = Regex.Replace(key, @"\bhow're\b", "how are");
            key = Regex.Replace(key, @"\bwhat've\b", "what have");
            key = Regex.Replace(key, @"[,;]+", " ");
            key = Regex.Replace(key, @"\s+", " ").Trim();

            var words = new System.Collections.Generic.HashSet<string>(key.Split(' '));
            bool asking = HasAny(words, "what", "how", "when", "any", "show", "tell", "give", "read")
                || Regex.IsMatch(key, @"^(?:am i|will i|do i|have i|is there)\b");
            if (Regex.IsMatch(key, @"^(?:hi|hey|hello|hello there|hi there|good (?:morning|afternoon|evening)|hey aegis|hi aegis|hello aegis)$"))
                return Reply("greeting", key);
            if (Regex.IsMatch(key, @"^(?:how are you(?: doing)?|how is it going|how'?s it going|what is up)$"))
                return Reply("check-in");
            if (Regex.IsMatch(key, @"^(?:(?:i am|i feel|feeling) (?:really |very |a bit |pretty |so )?)?(?:tired|exhausted|worn out|low on energy)(?: today)?$"))
                return Reply("tired");
            if ((asking && HasAny(words, "neglect", "neglecting", "neglected", "slipping", "overdue"))
                || (asking && (key.Contains("falling behind") || key.Contains("putting off"))))
                return Reply("neglect");
            if (HasAny(words, "left", "remaining", "outstanding") && HasAny(words, "work", "tasks", "workload")
                && (asking || words.Count <= 3))
                return Reply("workload");
            if ((asking || words.Count <= 2) && HasAny(words, "productive", "productivity"))
                return Reply("productivity", words.Contains("today") ? "today" : "");

            if (Regex.IsMatch(key, @"^(?:add|create)(?: (?:a )?task)?$"))
                return Reply("clarify", "What should the task be called?");
            if (Regex.IsMatch(key, @"^(?:remind me|remind me to)$"))
                return Reply("clarify", "What would you like me to remind you about?");
            if (key == "never mind" || key == "forget it") return Reply("clarify", "All right.");
            string commandText = Regex.Replace(text, @"\s*,?\s+but\s+(?:(?:i\s+)?(?:still\s+)?haven['’]?t|i did not|i didn['’]?t)\s+finish(?:ed)?\s*[.!?]*$", "", RegexOptions.IgnoreCase);
            var progress = Regex.Match(commandText, @"^(?<work>(?:i\s+)?(?:worked on|spent)\s+.+?\s+(?:for\s+)?)(?<number>two|three|four|five|six|seven|eight|nine|ten)(?<unit>\s+(?:hours?|minutes?))$", RegexOptions.IgnoreCase);
            if (progress.Success)
            {
                string[] numberWords = { "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten" };
                commandText = progress.Groups["work"].Value + (Array.IndexOf(numberWords, progress.Groups["number"].Value.ToLowerInvariant()) + 2)
                    + progress.Groups["unit"].Value;
            }
            ParsedCommand direct = CommandProcessor.Parse(commandText, now);
            if (direct.Intent == CommandIntent.RescheduleTask) return direct;
            var move = Regex.Match(text, @"^(?:(?:can|could|should) (?:we|i)\s+|let'?s\s+)?(?:move|reschedule|push back|postpone)(?:\s+(?<body>.+))?$", RegexOptions.IgnoreCase);
            if (move.Success)
            {
                string body = move.Groups["body"].Value.Trim();
                var destination = Regex.Match(body, @"^(?<title>.+?)\s+(?:to|until|for)\s+(?<date>.+)$", RegexOptions.IgnoreCase);
                string title = destination.Success ? destination.Groups["title"].Value : body;
                if (Regex.IsMatch(title, @"^(?:some (?:things|tasks|work)|a few (?:things|tasks)|something|things|tasks)$", RegexOptions.IgnoreCase)) title = "";
                if (destination.Success && title.Length > 0)
                    return Move(title, destination.Groups["date"].Value, now);
                return Reply("move", title);
            }

            string dateText = Regex.Replace(key, @"^(?:and |what about |how about |on )+", "");
            long day;
            bool timed;
            bool dateOnly = DateParser.TryParseDateTime(dateText, now, 0, out day, out timed) && !timed;
            if (_moveTitle != null)
            {
                if (_moveTitle.Length > 0 && DateParser.TryParseDateTime(dateText, now, 18 * 60, out day, out timed))
                    return Move(_moveTitle, dateText, now);
                if (_moveTitle.Length == 0 && (direct.Intent == CommandIntent.Unknown || direct.Intent == CommandIntent.CompleteTask) && !asking)
                {
                    var details = Regex.Match(text, @"^(.+?)\s+(?:to|until|for)\s+(.+)$", RegexOptions.IgnoreCase);
                    if (details.Success) return Move(details.Groups[1].Value, details.Groups[2].Value, now);
                    if (!dateOnly && Regex.IsMatch(text, @"^[\p{L}\p{N}][\p{L}\p{N} '&_-]{0,79}$"))
                        return Reply("move-target", text);
                }
            }

            bool calendarQuestion = HasAny(words, "schedule", "agenda", "calendar", "deadlines", "commitments")
                || key.StartsWith("what do i have") || key.StartsWith("what have i got") || key.StartsWith("what is on");
            if (calendarQuestion || (_dayIntent != null && (_dayIntent == "agenda" || _dayIntent == "schedule-range")))
            {
                ParsedCommand range = ParseRange(key, now);
                if (range != null) return range;
            }

            Match date = Regex.Match(key, @"\b(today|tomorrow|(?:(?:this|next) )?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)|\d{4}-\d{2}-\d{2})\b");
            string period = Regex.Match(key, @"\b(morning|afternoon|evening|tonight)\b").Value;
            bool followUp = _dayIntent != null && (dateOnly || (period.Length > 0 && Regex.IsMatch(key, @"^(?:and |what about |how about )")));
            if ((HasAny(words, "free", "available", "availability", "openings") &&
                    (Regex.IsMatch(key, @"^(?:am i|will i be|when (?:am i|will i be)|do i have|have i got|is there|any|how much|free|availability)\b")
                        || (period.Length > 0 && HasAny(words, "i", "my"))))
                || (followUp && _dayIntent == "free"))
                return Day("free", date.Success ? date.Value : dateOnly ? dateText : "", period.Length > 0 ? period : (followUp ? _period : ""), now, followUp ? _day : now);
            if (direct.Intent != CommandIntent.Unknown) return direct;
            bool schedule = HasAny(words, "schedule", "agenda", "calendar") || key.Contains("my day")
                || key.StartsWith("what do i have", StringComparison.Ordinal) || key.StartsWith("what have i got", StringComparison.Ordinal)
                || key.StartsWith("what is on", StringComparison.Ordinal) || key.StartsWith("what is happening", StringComparison.Ordinal);
            if (schedule && (asking || date.Success || period.Length > 0))
                return Day("agenda", date.Value, period, now, now);
            if (followUp) return Day("agenda", date.Success ? date.Value : dateOnly ? dateText : "",
                period.Length > 0 ? period : _period, now, _day);
            if (Regex.IsMatch(key, @"^(?:what is (?:up |coming )?next(?: for me)?|next up|what (?:should|can) i (?:work on|do|start)(?: now| next)?)$"))
                return new ParsedCommand { Intent = CommandIntent.Focus };
            if (direct.Hint.Length > 0 && direct.Hint != CommandProcessor.UnknownHint) return Reply("clarify", direct.Hint);
            return direct;
        }

        private static bool HasAny(System.Collections.Generic.HashSet<string> words, params string[] options)
        {
            return options.Any(words.Contains);
        }

        private static ParsedCommand Reply(string intent, string text = "")
        {
            return new ParsedCommand { Intent = CommandIntent.Conversation, Range = intent, Text = text };
        }

        private static ParsedCommand ParseRange(string text, long now)
        {
            Match relative = Regex.Match(text, @"\b(?:(this|next) (week|month)|(?:next|upcoming) (?:(\d{1,2}) )?months)\b");
            Match explicitDates = Regex.Match(text, @"\b(\d{4}-\d{2}-\d{2})\s+(?:to|through|until|and)\s+(\d{4}-\d{2}-\d{2})\b");
            DateTime start, end;
            if (explicitDates.Success)
            {
                if (!DateTime.TryParseExact(explicitDates.Groups[1].Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out start)
                    || !DateTime.TryParseExact(explicitDates.Groups[2].Value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out end)
                    || end < start || start.Year < 1900 || end.Year > 9998) return null;
            }
            else if (relative.Success)
            {
                DateTime day = TimeUtil.MillsToLocal(now).Date;
                bool next = relative.Groups[1].Value == "next";
                string unit = relative.Groups[2].Value;
                if (unit == "week")
                {
                    start = day.AddDays(-(((int)day.DayOfWeek + 6) % 7) + (next ? 7 : 0));
                    end = start.AddDays(6);
                }
                else if (unit == "month")
                {
                    start = new DateTime(day.Year, day.Month, 1).AddMonths(next ? 1 : 0);
                    end = start.AddMonths(1).AddDays(-1);
                }
                else
                {
                    int months;
                    if (!Int32.TryParse(relative.Groups[3].Value, out months)) months = 3;
                    if (months < 1) return null;
                    start = day;
                    end = day.AddMonths(months).AddDays(-1);
                }
            }
            else return null;
            var request = Reply("schedule-range");
            request.StartAt = TimeUtil.DayStart(start);
            request.EndAt = TimeUtil.DayStart(end);
            return request;
        }

        private static ParsedCommand Day(string intent, string date, string period, long now, long fallback)
        {
            var cmd = Reply(intent, period);
            long parsed;
            bool timed;
            cmd.DueAt = DateParser.TryParseDateTime(date, now, 0, out parsed, out timed) ? parsed : fallback;
            return cmd;
        }

        private static ParsedCommand Move(string title, string date, long now)
        {
            long due;
            bool timed;
            if (!DateParser.TryParseDateTime(date, now, 18 * 60, out due, out timed)) return Reply("move", title);
            return new ParsedCommand { Intent = CommandIntent.RescheduleTask, Title = title, DueAt = due };
        }

        public CommandOutcome Execute(AegisState state, ParsedCommand cmd, long now, string source, DeviceSettings device = null)
        {
            if (cmd.Intent == CommandIntent.Conversation && cmd.Range == "schedule-range")
            {
                _dayIntent = cmd.Range;
                _day = cmd.StartAt;
                _period = "";
                _taskId = "";
                _moveTitle = null;
                return CommandProcessor.Success(DialogueTools.ScheduleRows(state, device, TimeUtil.MillsToLocal(cmd.StartAt).Date, TimeUtil.MillsToLocal(cmd.EndAt).Date));
            }
            string previousTask = _taskId;
            _taskId = "";
            _moveTitle = null;
            _dayIntent = null;
            if (!cmd.ReviewProposal && (cmd.Intent == CommandIntent.RescheduleTask || cmd.Intent == CommandIntent.LogProgress) && IsReference(cmd.Title))
            {
                var task = StateQuery.OpenTasks(state).FirstOrDefault(t => t.Id == previousTask);
                if (task == null) return CommandProcessor.Success(cmd.Intent == CommandIntent.LogProgress
                    ? "Which task did you work on?" : "Which task would you like to move?");
                _taskId = task.Id;
                if (cmd.Intent == CommandIntent.RescheduleTask) _moveTitle = "that";
                return CommandProcessor.Choose(state, cmd, "task", task.Id, now, source);
            }
            if (cmd.Intent == CommandIntent.Focus)
            {
                var focus = FocusEngine.Suggest(state, now);
                if (focus.Task != null) _taskId = focus.Task.Id;
                return CommandProcessor.Success(focus.Message);
            }
            if (cmd.Intent == CommandIntent.Agenda)
            {
                _dayIntent = "agenda";
                _period = "";
                DateTime date = TimeUtil.MillsToLocal(now).Date.AddDays(cmd.Range == "tomorrow" ? 1 : 0);
                _day = TimeUtil.DayStart(date);
                if (cmd.Range != "week")
                {
                    long end = TimeUtil.DayStart(date.AddDays(1));
                    var tasks = StateQuery.OpenTasks(state).Where(t => t.DueAt >= _day && t.DueAt < end).Take(2).ToList();
                    if (tasks.Count == 1 && !state.Events.Any(e => !e.Deleted && e.StartAt < end && e.EndAt > _day))
                        _taskId = tasks[0].Id;
                }
            }
            if (cmd.Intent != CommandIntent.Conversation)
            {
                var result = CommandProcessor.Execute(state, cmd, now, source);
                if (result.Success && cmd.Intent == CommandIntent.CreateTask) _taskId = result.TaskId;
                if (!cmd.ReviewProposal && cmd.Intent == CommandIntent.RescheduleTask && result.NeedsConfirmation)
                {
                    _taskId = cmd.TargetId;
                    _moveTitle = "that";
                }
                return result;
            }
            switch (cmd.Range)
            {
                case "greeting":
                    return CommandProcessor.Success((cmd.Text.StartsWith("good ") ? Char.ToUpperInvariant(cmd.Text[0]) + cmd.Text.Substring(1) : "Hello") + "! How can I help?");
                case "clarify": return CommandProcessor.Success(cmd.Text);
                case "check-in": return CommandProcessor.Success("I'm ready to help. How's your day going?");
                case "move-target":
                    if (CommandProcessor.FindOpenTaskMatches(state, cmd.Text).Count == 0)
                    {
                        _moveTitle = "";
                        return CommandProcessor.Success("Which open task would you like to move?");
                    }
                    goto case "move";
                case "move":
                    _taskId = previousTask;
                    _moveTitle = cmd.Text;
                    return CommandProcessor.Success(cmd.Text.Length == 0
                        ? "Of course. Which task would you like to move, and when?"
                        : "When would you like to move " + (IsReference(cmd.Text) ? "it" : cmd.Text) + "?");
                case "tired":
                    var focus = FocusEngine.Suggest(state, now);
                    if (focus.Task != null) _taskId = focus.Task.Id;
                    return CommandProcessor.Success("That sounds like a good day to pace yourself. " + (focus.Task == null
                        ? "You could take a break and check in later."
                        : "If you have energy for one thing, I'd start with " + focus.Task.Title + "."));
                case "neglect":
                    var insight = BehaviorEngine.Analyze(state, now).FirstOrDefault(i => i.Category == "neglect");
                    var overdue = RiskEngine.DetectAll(state, now, 7).FirstOrDefault(i => i.Kind == "overdue");
                    return CommandProcessor.Success(insight != null ? insight.Detail : overdue != null ? overdue.Detail : "I don't see signs of neglected or overdue work.");
                case "workload":
                    var tasks = StateQuery.OpenTasks(state);
                    return CommandProcessor.Success(tasks.Count == 0 ? "You have no open tasks." : "You have " + tasks.Count
                        + (tasks.Count == 1 ? " open task" : " open tasks") + " with about "
                        + tasks.Sum(t => (long)StateQuery.RemainingEstimate(state.Settings, t)) + " minutes of work left.");
                case "productivity":
                    long from = TimeUtil.DayStart(TimeUtil.MillsToLocal(now).Date.AddDays(cmd.Text == "today" ? 0 : -6));
                    var activity = ActivityAnalytics.Summarize(state, from, now);
                    long logged = BehaviorEngine.LoggedWorkMinutes(state, from, now);
                    return CommandProcessor.Success((cmd.Text == "today" ? "Today" : "Over the past seven days") + ", you logged " + logged
                        + " minutes of work. " + (activity.TotalMinutes > 0 ? "Activity tracking recorded " + activity.FocusMinutes
                        + " focused minutes." : "There's no tracked activity for that period."));
                default:
                    _dayIntent = cmd.Range;
                    _period = cmd.Text;
                    _day = cmd.DueAt;
                    CommandOutcome day = DescribeDay(state, cmd, now);
                    if (device != null && (cmd.Range == "agenda" || cmd.Range == "free"))
                    {
                        DateTime localDate = TimeUtil.MillsToLocal(cmd.DueAt).Date;
                        day.Message += " " + DialogueTools.CalendarCoverage(device, localDate, localDate, state.Settings);
                    }
                    return day;
            }
        }

        private static bool IsReference(string title)
        {
            return Regex.IsMatch(title, @"^(?:it|that|this)(?: (?:one|task))?$", RegexOptions.IgnoreCase);
        }

        private CommandOutcome DescribeDay(AegisState state, ParsedCommand cmd, long now)
        {
            DateTime date = TimeUtil.MillsToLocal(cmd.DueAt).Date;
            int from = cmd.Text == "afternoon" ? 720 : cmd.Text == "evening" || cmd.Text == "tonight" ? 1080 : 0;
            int until = cmd.Text == "morning" ? 720 : cmd.Text == "afternoon" ? 1080 : 1440;
            long start = TimeUtil.DateTimeToMillis(date.AddMinutes(from));
            long end = TimeUtil.DateTimeToMillis(date.AddMinutes(until));
            string label = TimeUtil.FormatDayLong(date) + (cmd.Text.Length > 0 ? " " + cmd.Text : "");
            var events = state.Events.Where(e => !e.Deleted && e.StartAt < end && e.EndAt > start).OrderBy(e => e.StartAt).ToList();
            if (cmd.Range == "free")
            {
                var busy = events.Where(e => e.EndAt > now).ToList();
                if (end <= now) return CommandProcessor.Success("That time has already passed.");
                if (busy.Count == 0) return CommandProcessor.Success("Your calendar is clear for " + label + ".");
                return CommandProcessor.Success("On " + label + ", you have " + String.Join(", and ", busy.Take(3)
                    .Select(e => e.Title + (e.AllDay ? " all day" : " from " + TimeUtil.FormatTime(e.StartAt) + " to " + TimeUtil.FormatTime(e.EndAt))).ToArray())
                    + (busy.Count > 3 ? ", plus " + (busy.Count - 3) + " more events." : "."));
            }

            var due = StateQuery.OpenTasks(state).Where(t => t.DueAt >= start && t.DueAt < end).OrderBy(t => t.DueAt).ToList();
            if (due.Count == 1 && events.Count == 0) _taskId = due[0].Id;
            if (due.Count == 0 && events.Count == 0) return CommandProcessor.Success("You have no events or tasks due on " + label + ".");
            var items = events.Take(5).Select(e => e.Title + (e.AllDay ? " all day" : " at " + TimeUtil.FormatTime(e.StartAt)))
                .Concat(due.Take(5).Select(t => t.Title + " due at " + TimeUtil.FormatTime(t.DueAt)));
            int more = Math.Max(0, events.Count - 5) + Math.Max(0, due.Count - 5);
            return CommandProcessor.Success("On " + label + ", you have " + String.Join(", ", items.ToArray())
                + (more > 0 ? ", plus " + more + " more items." : "."));
        }
    }
}
