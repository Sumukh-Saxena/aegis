using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Aegis.Windows
{
    public static partial class CommandProcessor
    {
        private static ProjectItem FindOrCreateProject(AegisState state, string title, long now, out bool created)
        {
            created = false;
            ProjectItem existing = state.FindProjectByTitle(title);
            if (existing != null) return existing;
            ProjectItem project = new ProjectItem();
            project.Title = title.Trim();
            project.Status = "active";
            project.Importance = 3;
            project.CreatedAt = now;
            project.UpdatedAt = now;
            state.Projects.Add(project);
            created = true;
            return project;
        }

        private static GoalItem FindOrCreateGoal(AegisState state, string title, long now, out bool created)
        {
            created = false;
            GoalItem existing = state.Goals.FirstOrDefault(g => !g.Deleted && String.Equals(g.Title, title.Trim(), StringComparison.OrdinalIgnoreCase));
            if (existing != null) return existing;
            GoalItem goal = new GoalItem();
            goal.Title = title.Trim();
            goal.Status = "active";
            goal.Importance = 3;
            goal.CreatedAt = now;
            goal.UpdatedAt = now;
            state.Goals.Add(goal);
            created = true;
            return goal;
        }

        private static CommandOutcome ApplyCreateTask(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (String.IsNullOrWhiteSpace(cmd.Title)) return Failure("What should the task be called?");
            TaskItem task = new TaskItem();
            task.Title = cmd.Title.Trim();
            task.DueAt = cmd.DueAt;
            task.Importance = StateQuery.ClampImportance(cmd.Importance);
            task.EstimateMinutes = Math.Max(0, cmd.EstimateMinutes);
            task.Recurrence = RecurrenceRules.Normalize(cmd.Recurrence);
            task.Source = source;
            task.CreatedAt = now;
            task.UpdatedAt = now;
            string projectNote = "";
            if (!String.IsNullOrWhiteSpace(cmd.ProjectTitle))
            {
                bool created;
                ProjectItem project = FindOrCreateProject(state, cmd.ProjectTitle, now, out created);
                task.ProjectId = project.Id;
                projectNote = created ? " (new project '" + project.Title + "')" : " in project '" + project.Title + "'";
                if (created) projectNote = " in new project '" + project.Title + "'";
            }
            state.Tasks.Add(task);
            StringBuilder message = new StringBuilder();
            message.Append("Added task '").Append(task.Title).Append("'").Append(projectNote);
            if (task.DueAt > 0) message.Append(", due ").Append(TimeUtil.FormatDateTime(task.DueAt));
            if (task.EstimateMinutes > 0) message.Append(", estimated ").Append(task.EstimateMinutes).Append(" minutes");
            if (task.Recurrence.Length > 0) message.Append(", repeats ").Append(RecurrenceRules.Describe(task.Recurrence));
            message.Append(".");
            CommandOutcome outcome = Success(message.ToString());
            outcome.TaskId = task.Id;
            return outcome;
        }

        private static CommandOutcome ApplyCreateProject(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (String.IsNullOrWhiteSpace(cmd.Title)) return Failure("What should the project be called?");
            if (state.Projects.Any(p => !p.Deleted && String.Equals(p.Title, cmd.Title.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Failure("A project named '" + cmd.Title.Trim() + "' already exists.");
            ProjectItem project = new ProjectItem();
            project.Title = cmd.Title.Trim();
            project.Importance = StateQuery.ClampImportance(cmd.Importance);
            project.Deadline = cmd.DueAt;
            project.Status = "active";
            project.CreatedAt = now;
            project.UpdatedAt = now;
            string goalNote = "";
            if (!String.IsNullOrWhiteSpace(cmd.GoalTitle))
            {
                bool goalCreated;
                GoalItem goal = FindOrCreateGoal(state, cmd.GoalTitle, now, out goalCreated);
                project.GoalId = goal.Id;
                goalNote = goalCreated ? " under new goal '" + goal.Title + "'" : " under goal '" + goal.Title + "'";
            }
            state.Projects.Add(project);
            string message = "Added project '" + project.Title + "'" + goalNote
                + (project.Deadline > 0 ? ", deadline " + TimeUtil.FormatDate(project.Deadline) : "")
                + ", importance " + project.Importance + " of 5.";
            return Success(message);
        }

        private static CommandOutcome ApplyCreateGoal(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (String.IsNullOrWhiteSpace(cmd.Title)) return Failure("What should the goal be called?");
            if (state.Goals.Any(g => !g.Deleted && String.Equals(g.Title, cmd.Title.Trim(), StringComparison.OrdinalIgnoreCase)))
                return Failure("A goal named '" + cmd.Title.Trim() + "' already exists.");
            GoalItem goal = new GoalItem();
            goal.Title = cmd.Title.Trim();
            goal.Importance = StateQuery.ClampImportance(cmd.Importance);
            goal.TargetDate = cmd.DueAt;
            goal.Status = "active";
            goal.CreatedAt = now;
            goal.UpdatedAt = now;
            state.Goals.Add(goal);
            return Success("Added goal '" + goal.Title + "'" + (goal.TargetDate > 0 ? ", target " + TimeUtil.FormatDate(goal.TargetDate) : "") + ", importance " + goal.Importance + " of 5.");
        }

        private static CommandOutcome ApplyCreateEvent(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (String.IsNullOrWhiteSpace(cmd.Title)) return Failure("What should the event be called?");
            if (cmd.StartAt <= 0 || cmd.EndAt <= cmd.StartAt) return Failure("I need a valid start and end time for the event.");
            CalendarEvent item = new CalendarEvent();
            item.Title = cmd.Title.Trim();
            item.StartAt = cmd.StartAt;
            item.EndAt = cmd.EndAt;
            item.AllDay = cmd.AllDay;
            item.Busy = !cmd.AllDay;
            item.Source = "manual";
            item.CreatedAt = now;
            item.UpdatedAt = now;
            state.Events.Add(item);
            string when = item.AllDay
                ? "all day " + TimeUtil.FormatDate(item.StartAt)
                : TimeUtil.FormatDateTime(item.StartAt) + " to " + TimeUtil.FormatTime(item.EndAt) + (TimeUtil.DateKey(item.StartAt) != TimeUtil.DateKey(item.EndAt - 1) ? " (next day)" : "");
            return Success("Added event '" + item.Title + "' " + when + ".");
        }

        private static CommandOutcome ApplyRemember(AegisState state, ParsedCommand cmd, long now, string source)
        {
            string content = (cmd.Text ?? "").Trim();
            if (content.Length == 0) return Failure("What should I remember?");
            MemoryItem duplicate = state.Memories.FirstOrDefault(m => !m.Deleted && String.Equals(m.Content.Trim(), content, StringComparison.OrdinalIgnoreCase));
            if (duplicate != null)
            {
                duplicate.UpdatedAt = now;
                return Success("I already remember that: " + duplicate.Content);
            }
            MemoryItem memory = new MemoryItem();
            memory.Title = String.IsNullOrWhiteSpace(cmd.Title) ? "Note" : cmd.Title.Trim();
            memory.Content = content;
            memory.Category = String.IsNullOrWhiteSpace(cmd.MemoryCategory) ? "fact" : cmd.MemoryCategory;
            memory.Importance = StateQuery.ClampImportance(cmd.Importance);
            memory.Source = source;
            memory.CreatedAt = now;
            memory.UpdatedAt = now;
            state.Memories.Add(memory);
            return Success("Remembered: " + memory.Content);
        }

        private static CommandOutcome ApplyRecall(AegisState state, ParsedCommand cmd)
        {
            List<MemoryItem> all = state.Memories.Where(m => !m.Deleted).OrderByDescending(m => m.Pinned).ThenByDescending(m => m.Importance).ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
            string query = (cmd.Query ?? "").Trim();
            List<MemoryItem> matches;
            if (query.Length == 0)
            {
                if (all.Count == 0) return Success("You haven't saved any memories yet. Say: remember that ...");
                matches = all;
            }
            else
            {
                matches = FindMemoryMatches(state, query);
                if (matches.Count == 0)
                {
                    string[] words = query.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToArray();
                    if (words.Length > 0)
                    {
                        string q = query.ToLowerInvariant();
                        matches = all.Where(m => words.Any(w => (m.Title + " " + m.Content + " " + m.Category).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                    }
                }
                if (matches.Count == 0) return Success("I don't have any saved memories about '" + query + "'.");
            }
            StringBuilder builder = new StringBuilder();
            builder.Append("Saved memories (").Append(matches.Count).Append("):");
            foreach (MemoryItem memory in matches.Take(8))
                builder.Append(Environment.NewLine).Append("• ").Append(memory.Title).Append(": ").Append(memory.Content).Append(" [").Append(memory.Category).Append("]");
            if (matches.Count > 8) builder.Append(Environment.NewLine).Append("And ").Append(matches.Count - 8).Append(" more.");
            return Success(builder.ToString());
        }

        private static CommandOutcome ApplyBriefing(AegisState state, ParsedCommand cmd, long now)
        {
            BriefingKind kind;
            string requested = cmd.BriefingKind ?? "";
            if (requested == "Morning") kind = BriefingKind.Morning;
            else if (requested == "Evening") kind = BriefingKind.Evening;
            else if (requested == "Weekly") kind = BriefingKind.Weekly;
            else kind = BriefingEngine.ResolveAny(state, now);
            Briefing briefing = BriefingEngine.Generate(state, now, kind);
            CommandOutcome outcome = Success(briefing.Text);
            outcome.Briefing = briefing;
            return outcome;
        }

        private static CommandOutcome ApplyFocus(AegisState state, long now)
        {
            FocusSuggestion suggestion = FocusEngine.Suggest(state, now);
            return Success(suggestion.Message);
        }

        private static CommandOutcome ApplyListTasks(AegisState state, long now)
        {
            List<TaskItem> open = StateQuery.OpenTasks(state)
                .Select(t => new { Task = t, Priority = PriorityEngine.Explain(state, t, now) })
                .OrderByDescending(x => x.Priority.Score)
                .ThenBy(x => x.Task.DueAt > 0 ? x.Task.DueAt : long.MaxValue)
                .Select(x => x.Task)
                .ToList();
            if (open.Count == 0) return Success("You have no open tasks.");
            StringBuilder builder = new StringBuilder();
            builder.Append("Open tasks (").Append(open.Count).Append("):");
            foreach (TaskItem task in open.Take(10))
            {
                PriorityBreakdown priority = PriorityEngine.Explain(state, task, now);
                builder.Append(Environment.NewLine).Append("• ").Append(task.Title).Append(" — ").Append(priority.Label);
                if (task.DueAt > 0) builder.Append(", due ").Append(TimeUtil.FormatDateTime(task.DueAt));
                string projectTitle = StateQuery.ProjectTitle(state, task.ProjectId);
                if (projectTitle.Length > 0) builder.Append(", project ").Append(projectTitle);
                builder.Append(", ").Append(StateQuery.EffectiveEstimate(state.Settings, task)).Append(" min");
            }
            if (open.Count > 10) builder.Append(Environment.NewLine).Append("And ").Append(open.Count - 10).Append(" more.");
            return Success(builder.ToString());
        }

        private static CommandOutcome BuildAgenda(AegisState state, string range, long now)
        {
            DateTime today = TimeUtil.MillsToLocal(now).Date;
            string normalizedRange = (range ?? "today").ToLowerInvariant();
            DateTime fromDate = today;
            DateTime toDate = today;
            if (normalizedRange == "tomorrow") { fromDate = today.AddDays(1); toDate = fromDate; }
            else if (normalizedRange == "week") { fromDate = today; toDate = today.AddDays(6); }
            long fromMs = TimeUtil.DayStart(fromDate);
            long toEndMs = TimeUtil.DayStart(toDate.AddDays(1)) - 1;

            StringBuilder builder = new StringBuilder();
            string label = normalizedRange == "tomorrow" ? "Tomorrow" : (normalizedRange == "week" ? "Next 7 days" : "Today");
            if (normalizedRange == "today") label = "Today";
            builder.Append(label).Append(" (").Append(TimeUtil.FormatDate(fromDate));
            if (toDate != fromDate) builder.Append(" to ").Append(TimeUtil.FormatDate(toDate));
            builder.Append("):");

            List<CalendarEvent> events = state.Events.Where(e => !e.Deleted && e.EndAt >= fromMs && e.StartAt <= toEndMs).OrderBy(e => e.StartAt).ToList();
            builder.Append(Environment.NewLine).Append("Calendar:");
            if (events.Count == 0) builder.Append(Environment.NewLine).Append("• No events.");
            foreach (CalendarEvent item in events.Take(10))
            {
                string time = item.AllDay ? "all day" : TimeUtil.FormatDateTime(item.StartAt) + "–" + TimeUtil.FormatTime(item.EndAt);
                builder.Append(Environment.NewLine).Append("• ").Append(time).Append("  ").Append(item.Title);
            }
            if (events.Count > 10) builder.Append(Environment.NewLine).Append("• And ").Append(events.Count - 10).Append(" more.");

            List<TaskItem> due = StateQuery.OpenTasks(state).Where(t => t.DueAt > 0 && t.DueAt <= toEndMs
                && (normalizedRange != "tomorrow" || t.DueAt >= fromMs)).OrderBy(t => t.DueAt).ToList();
            builder.Append(Environment.NewLine).Append("Due:");
            if (due.Count == 0) builder.Append(Environment.NewLine).Append("• Nothing due.");
            foreach (TaskItem task in due.Take(10))
            {
                builder.Append(Environment.NewLine).Append("• ").Append(task.Title).Append(" — ");
                builder.Append(task.DueAt < now ? "overdue since " : "due ").Append(TimeUtil.FormatDateTime(task.DueAt));
                builder.Append(" (").Append(PriorityEngine.Explain(state, task, now).Label).Append(")");
            }
            if (due.Count > 10) builder.Append(Environment.NewLine).Append("• And ").Append(due.Count - 10).Append(" more.");
            return Success(builder.ToString());
        }

        public static CommandOutcome LogManualProgress(AegisState state, string entityType, string entityId, int minutes, string note, long now, string source)
        {
            if (minutes <= 0) return Failure("Enter a duration in minutes.");
            CandidateRef candidate = BuildCandidate(state, entityType, entityId);
            if (candidate == null) return Failure("That task or project is no longer active.");
            return ApplyLogProgress(state, candidate, minutes, note ?? "", now, source);
        }

        private static string HelpText()
        {
            return "Here is what you can say or type:" + Environment.NewLine
                + "• add task prepare lab report tomorrow at 5pm for 45 minutes in project Thesis high priority" + Environment.NewLine
                + "• add task weekly review every Friday 4pm" + Environment.NewLine
                + "• complete lab report / move lab report to Friday 3pm / delete task lab report" + Environment.NewLine
                + "• worked on lab report for 45 minutes / log 30 minutes on project Thesis" + Environment.NewLine
                + "• make lab report high priority / lab report will take 90 minutes" + Environment.NewLine
                + "• what should I work on now? / briefing / morning briefing / evening review / weekly review" + Environment.NewLine
                + "• what's on my calendar today? / what's due this week? / list tasks" + Environment.NewLine
                + "• add project Thesis due 2027-03-30 important" + Environment.NewLine
                + "• add goal finish degree by 2027-06-30" + Environment.NewLine
                + "• add event Dentist tomorrow 3pm to 4pm" + Environment.NewLine
                + "• remember that I prefer deep work in the morning / what do you remember about deep work? / forget <memory>" + Environment.NewLine
                + "• add task X in project Alpha, then: complete project Alpha / complete goal <goal>" + Environment.NewLine
                + "• council: should I take on another project this month?" + Environment.NewLine
                + "• stop talking, help";
        }
    }
}
