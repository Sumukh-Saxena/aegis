using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Aegis.Windows
{
    public static partial class CommandProcessor
    {
        public static CommandOutcome Execute(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (cmd == null) return Failure("I didn't understand that.");
            switch (cmd.Intent)
            {
                case CommandIntent.CreateTask:
                    if (cmd.ReviewProposal)
                        return Review(cmd, "Create task '" + cmd.Title + "'" + (cmd.DueAt > 0 ? ", due " + TimeUtil.FormatDateTime(cmd.DueAt) : "") + "?");
                    return ApplyCreateTask(state, cmd, now, source);
                case CommandIntent.CreateProject: return ApplyCreateProject(state, cmd, now, source);
                case CommandIntent.CreateGoal: return ApplyCreateGoal(state, cmd, now, source);
                case CommandIntent.CreateEvent:
                    return cmd.ReviewProposal ? Review(cmd, "Schedule '" + cmd.Title + "' from " + TimeUtil.FormatDateTime(cmd.StartAt)
                        + " to " + TimeUtil.FormatDateTime(cmd.EndAt) + "?") : ApplyCreateEvent(state, cmd, now, source);
                case CommandIntent.Remember:
                    return cmd.ReviewProposal ? Review(cmd, "Save this memory? " + cmd.Text) : ApplyRemember(state, cmd, now, source);
                case CommandIntent.Recall: return ApplyRecall(state, cmd);
                case CommandIntent.Briefing: return ApplyBriefing(state, cmd, now);
                case CommandIntent.Focus: return ApplyFocus(state, now);
                case CommandIntent.StartFocus:
                    if (!cmd.ReviewProposal) return Failure("Focus sessions are started by the local app.");
                    return Review(cmd, "Start a " + FocusCoach.ClampFocusMinutes(cmd.Minutes) + "-minute focus session"
                        + (String.IsNullOrWhiteSpace(cmd.Title) ? "" : " on '" + cmd.Title + "'") + "?");
                case CommandIntent.TakeBreak:
                    if (!cmd.ReviewProposal) return Failure("Breaks are started by the local app.");
                    return Review(cmd, "Take a " + FocusCoach.ClampBreakMinutes(cmd.Minutes) + "-minute break?");
                case CommandIntent.ListTasks: return ApplyListTasks(state, now);
                case CommandIntent.Agenda: return BuildAgenda(state, cmd.Range, now);
                case CommandIntent.Help: return Success(HelpText());
                case CommandIntent.Pause:
                    CommandOutcome pause = Success("Speech stopped.");
                    pause.StopSpeech = true;
                    return pause;
                case CommandIntent.Council:
                    if (String.IsNullOrWhiteSpace(cmd.Query)) return Failure("Tell me the decision after 'council:'. For example: council: should I take on another project this month?");
                    DecisionRecord decision = CouncilEngine.Decide(state, cmd.Query, now, null, false);
                    return Success(CouncilEngine.FormatDecision(decision));
                case CommandIntent.PauseSeries:
                    var series = state.RecurringSeries.Where(item => !item.Deleted && !item.Paused
                        && NormalizeQuery(item.Title) == NormalizeQuery(cmd.Title)).Take(2).ToList();
                    if (series.Count != 1) return Failure("Specify one active recurring commitment by its exact title.");
                    cmd.TargetId = series[0].Id;
                    return Review(cmd, "Pause recurrence for '" + series[0].Title + "' until " + TimeUtil.FormatDate(cmd.DueAt) + "?");
                case CommandIntent.CompleteTask:
                case CommandIntent.RescheduleTask:
                case CommandIntent.DeleteTask:
                case CommandIntent.SetPriority:
                case CommandIntent.SetEstimate:
                case CommandIntent.CompleteProject:
                case CommandIntent.CompleteGoal:
                    return ResolveTaskOrEntity(state, cmd, now, source);
                case CommandIntent.LogProgress:
                    return ResolveLogProgress(state, cmd, now, source);
                case CommandIntent.Forget:
                    return ResolveForget(state, cmd, now, source);
                default:
                    return Failure(String.IsNullOrWhiteSpace(cmd.Hint)
                        ? "I didn't understand that. Try: add task prepare lab report tomorrow, or ask for help."
                        : cmd.Hint);
            }
        }

        private static CommandOutcome Review(ParsedCommand cmd, string message)
        {
            return new CommandOutcome { NeedsConfirmation = true, Pending = cmd, Message = message };
        }

        internal static CommandOutcome Success(string message)
        {
            CommandOutcome outcome = new CommandOutcome();
            outcome.Success = true;
            outcome.Message = message;
            return outcome;
        }

        internal static CommandOutcome Failure(string message)
        {
            CommandOutcome outcome = new CommandOutcome();
            outcome.Success = false;
            outcome.Message = message;
            return outcome;
        }

        public static string NormalizeQuery(string value)
        {
            return Regex.Replace((value ?? "").Trim(), @"\s+", " ").ToLowerInvariant();
        }

        private static IEnumerable<T> MatchRanked<T>(IEnumerable<T> items, Func<T, string> titleSelector, string query) where T : EntityBase
        {
            string q = NormalizeQuery(query);
            if (q.Length == 0) return new List<T>();
            List<T> exact = new List<T>();
            List<T> prefix = new List<T>();
            List<T> contains = new List<T>();
            foreach (T item in items)
            {
                string candidate = NormalizeQuery(titleSelector(item));
                if (candidate.Length == 0) continue;
                if (candidate == q) exact.Add(item);
                else if (candidate.StartsWith(q, StringComparison.Ordinal)) prefix.Add(item);
                else if (candidate.IndexOf(q, StringComparison.Ordinal) >= 0 || q.IndexOf(candidate, StringComparison.Ordinal) >= 0) contains.Add(item);
            }
            return exact.Concat(prefix).Concat(contains);
        }

        public static List<TaskItem> FindOpenTaskMatches(AegisState state, string query)
        {
            return MatchRanked(state.Tasks.Where(t => t.IsOpen), t => t.Title, query).ToList();
        }

        public static List<ProjectItem> FindActiveProjectMatches(AegisState state, string query)
        {
            return MatchRanked(state.Projects.Where(p => p.IsActive), p => p.Title, query).ToList();
        }

        public static List<GoalItem> FindActiveGoalMatches(AegisState state, string query)
        {
            return MatchRanked(state.Goals.Where(g => g.IsActive), g => g.Title, query).ToList();
        }

        public static List<MemoryItem> FindMemoryMatches(AegisState state, string query)
        {
            string q = NormalizeQuery(query);
            if (q.Length == 0) return new List<MemoryItem>();
            List<MemoryItem> exact = state.Memories.Where(m => !m.Deleted && (NormalizeQuery(m.Title) == q || NormalizeQuery(m.Content) == q)).ToList();
            List<MemoryItem> partial = state.Memories.Where(m => !m.Deleted
                && !exact.Contains(m)
                && (NormalizeQuery(m.Title).Contains(q) || NormalizeQuery(m.Content).Contains(q) || NormalizeQuery(m.Category) == q)).ToList();
            return exact.Concat(partial).ToList();
        }

        private static CandidateRef BuildCandidate(AegisState state, string entityType, string id)
        {
            if (entityType == "task")
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == id && t.IsOpen);
                return task == null ? null : new CandidateRef("task", task.Id, task.Title, DescribeTask(state, task, TimeUtil.Now()));
            }
            if (entityType == "project")
            {
                ProjectItem project = state.Projects.FirstOrDefault(p => p.Id == id && p.IsActive);
                return project == null ? null : new CandidateRef("project", project.Id, project.Title, DescribeProject(project));
            }
            if (entityType == "goal")
            {
                GoalItem goal = state.Goals.FirstOrDefault(g => g.Id == id && g.IsActive);
                return goal == null ? null : new CandidateRef("goal", goal.Id, goal.Title, DescribeGoal(goal));
            }
            if (entityType == "memory")
            {
                MemoryItem memory = state.Memories.FirstOrDefault(m => m.Id == id && !m.Deleted);
                return memory == null ? null : new CandidateRef("memory", memory.Id, memory.Title, memory.Content + " (" + memory.Category + ")");
            }
            return null;
        }

        private static string DescribeTask(AegisState state, TaskItem task, long now)
        {
            PriorityBreakdown priority = PriorityEngine.Explain(state, task, now);
            List<string> parts = new List<string>();
            parts.Add(priority.Label + " priority");
            parts.Add(task.DueAt > 0 ? "due " + TimeUtil.FormatDateTime(task.DueAt) : "no deadline");
            string projectTitle = StateQuery.ProjectTitle(state, task.ProjectId);
            if (projectTitle.Length > 0) parts.Add("project " + projectTitle);
            parts.Add(StateQuery.EffectiveEstimate(state.Settings, task) + " min");
            return String.Join(" · ", parts.ToArray());
        }

        private static string DescribeProject(ProjectItem project)
        {
            List<string> parts = new List<string>();
            parts.Add("importance " + project.Importance + "/5");
            parts.Add(project.Deadline > 0 ? "deadline " + TimeUtil.FormatDate(project.Deadline) : "no deadline");
            return String.Join(" · ", parts.ToArray());
        }

        private static string DescribeGoal(GoalItem goal)
        {
            List<string> parts = new List<string>();
            parts.Add("importance " + goal.Importance + "/5");
            parts.Add(goal.TargetDate > 0 ? "target " + TimeUtil.FormatDate(goal.TargetDate) : "no target date");
            return String.Join(" · ", parts.ToArray());
        }

        private static CommandOutcome ResolveTaskOrEntity(AegisState state, ParsedCommand cmd, long now, string source)
        {
            List<CandidateRef> candidates = new List<CandidateRef>();
            if (cmd.Intent == CommandIntent.CompleteProject)
            {
                candidates = FindActiveProjectMatches(state, cmd.Title).Select(p => new CandidateRef("project", p.Id, p.Title, DescribeProject(p))).ToList();
                if (cmd.ReviewProposal) candidates.RemoveAll(candidate => NormalizeQuery(candidate.Title) != NormalizeQuery(cmd.Title));
                if (candidates.Count == 0) return Failure("I couldn't find an active project matching '" + cmd.Title + "'.");
            }
            else if (cmd.Intent == CommandIntent.CompleteGoal)
            {
                candidates = FindActiveGoalMatches(state, cmd.Title).Select(g => new CandidateRef("goal", g.Id, g.Title, DescribeGoal(g))).ToList();
                if (candidates.Count == 0) return Failure("I couldn't find an active goal matching '" + cmd.Title + "'.");
            }
            else
            {
                candidates = FindOpenTaskMatches(state, cmd.Title).Select(t => new CandidateRef("task", t.Id, t.Title, DescribeTask(state, t, now))).ToList();
                if (cmd.ReviewProposal) candidates.RemoveAll(candidate => NormalizeQuery(candidate.Title) != NormalizeQuery(cmd.Title));
                if (candidates.Count == 0) return Failure("I couldn't find an open task matching '" + cmd.Title + "'.");
            }
            if (candidates.Count > 1)
            {
                CommandOutcome choice = new CommandOutcome();
                choice.NeedsChoice = true;
                choice.Pending = cmd;
                choice.Candidates = candidates;
                choice.Message = "I found " + candidates.Count + " matches for '" + cmd.Title + "'. Which one did you mean?";
                return choice;
            }
            return ResolveSingle(state, cmd, candidates[0], now, source);
        }

        private static CommandOutcome ResolveLogProgress(AegisState state, ParsedCommand cmd, long now, string source)
        {
            if (cmd.Minutes <= 0) return Failure("How many minutes should I log?");
            List<CandidateRef> candidates = new List<CandidateRef>();
            foreach (TaskItem task in FindOpenTaskMatches(state, cmd.Title))
                candidates.Add(new CandidateRef("task", task.Id, task.Title, DescribeTask(state, task, now)));
            foreach (ProjectItem project in FindActiveProjectMatches(state, cmd.Title))
                candidates.Add(new CandidateRef("project", project.Id, project.Title, DescribeProject(project)));
            if (cmd.ReviewProposal) candidates.RemoveAll(candidate => NormalizeQuery(candidate.Title) != NormalizeQuery(cmd.Title));
            if (candidates.Count == 0) return Failure("I couldn't find an open task or active project matching '" + cmd.Title + "'.");
            if (candidates.Count > 1)
            {
                CommandOutcome choice = new CommandOutcome();
                choice.NeedsChoice = true;
                choice.Pending = cmd;
                choice.Candidates = candidates;
                choice.Message = "I found " + candidates.Count + " matches for '" + cmd.Title + "'. Where should I log the " + cmd.Minutes + " minutes?";
                return choice;
            }
            return ResolveSingle(state, cmd, candidates[0], now, source);
        }

        private static CommandOutcome ResolveForget(AegisState state, ParsedCommand cmd, long now, string source)
        {
            List<CandidateRef> taskCandidates = FindOpenTaskMatches(state, cmd.Title).Select(t => new CandidateRef("task", t.Id, t.Title, DescribeTask(state, t, now))).ToList();
            if (taskCandidates.Count == 0)
            {
                List<CandidateRef> memoryCandidates = FindMemoryMatches(state, cmd.Title).Select(m => new CandidateRef("memory", m.Id, m.Title, m.Content + " (" + m.Category + ")")).ToList();
                if (memoryCandidates.Count == 0) return Failure("I couldn't find an open task or memory matching '" + cmd.Title + "'.");
                if (memoryCandidates.Count > 1)
                {
                    CommandOutcome choice = new CommandOutcome();
                    choice.NeedsChoice = true;
                    choice.Pending = cmd;
                    choice.Candidates = memoryCandidates;
                    choice.Message = "I found " + memoryCandidates.Count + " memories matching '" + cmd.Title + "'. Which one should I forget?";
                    return choice;
                }
                cmd.TargetType = "memory";
                return ResolveSingle(state, cmd, memoryCandidates[0], now, source);
            }
            if (taskCandidates.Count > 1)
            {
                CommandOutcome choice = new CommandOutcome();
                choice.NeedsChoice = true;
                choice.Pending = cmd;
                choice.Candidates = taskCandidates;
                choice.Message = "I found " + taskCandidates.Count + " tasks matching '" + cmd.Title + "'. Which one should I delete?";
                return choice;
            }
            cmd.TargetType = "task";
            return ResolveSingle(state, cmd, taskCandidates[0], now, source);
        }

        /// <summary>
        /// After the user picked a candidate, either applies the change or asks for confirmation.
        /// </summary>
        public static CommandOutcome Choose(AegisState state, ParsedCommand pending, string entityType, string entityId, long now, string source)
        {
            if (pending == null) return Failure("No pending command.");
            CandidateRef candidate = BuildCandidate(state, entityType, entityId);
            if (candidate == null) return Failure("That item is no longer available.");
            return ResolveSingle(state, pending, candidate, now, source);
        }

        private static CommandOutcome ResolveSingle(AegisState state, ParsedCommand cmd, CandidateRef candidate, long now, string source)
        {
            if (cmd.Intent == CommandIntent.LogProgress)
            {
                if (!cmd.ReviewProposal) return ApplyLogProgress(state, candidate, cmd.Minutes, "", now, source);
                cmd.TargetId = candidate.Id;
                cmd.TargetType = candidate.EntityType;
                return Review(cmd, "Log " + cmd.Minutes + " minutes on " + candidate.EntityType + " '" + candidate.Title + "'?");
            }

            if (cmd.Intent == CommandIntent.SetPriority)
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == candidate.Id && t.IsOpen);
                if (task == null) return Failure("That task is no longer open.");
                task.Importance = StateQuery.ClampImportance(cmd.Importance);
                task.UpdatedAt = now;
                return Success("Set '" + task.Title + "' to " + ImportanceLabel(task.Importance) + " priority (importance " + task.Importance + " of 5).");
            }
            if (cmd.Intent == CommandIntent.SetEstimate)
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == candidate.Id && t.IsOpen);
                if (task == null) return Failure("That task is no longer open.");
                task.EstimateMinutes = Math.Max(1, cmd.EstimateMinutes);
                task.UpdatedAt = now;
                return Success("Set the estimate for '" + task.Title + "' to " + task.EstimateMinutes + " minutes.");
            }

            cmd.TargetId = candidate.Id;
            cmd.TargetType = candidate.EntityType;
            cmd.TargetTitle = candidate.Title;
            CommandOutcome confirm = new CommandOutcome();
            confirm.NeedsConfirmation = true;
            confirm.Pending = cmd;
            if (cmd.Intent == CommandIntent.CompleteTask)
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == candidate.Id);
                confirm.Message = "Mark '" + candidate.Title + "' complete?" + (task != null && !String.IsNullOrEmpty(task.Recurrence) ? " It repeats " + RecurrenceRules.Describe(task.Recurrence) + "." : "");
            }
            else if (cmd.Intent == CommandIntent.RescheduleTask)
                confirm.Message = "Move '" + candidate.Title + "' to " + TimeUtil.FormatDateTime(cmd.DueAt) + "?";
            else if (cmd.Intent == CommandIntent.DeleteTask)
                confirm.Message = "Delete task '" + candidate.Title + "'?";
            else if (cmd.Intent == CommandIntent.Forget)
                confirm.Message = candidate.EntityType == "memory" ? "Forget the memory '" + candidate.Title + "'?" : "Forget (delete) the task '" + candidate.Title + "'?";
            else if (cmd.Intent == CommandIntent.CompleteProject)
                confirm.Message = "Mark project '" + candidate.Title + "' complete? Open tasks inside it are left unchanged.";
            else if (cmd.Intent == CommandIntent.CompleteGoal)
                confirm.Message = "Mark goal '" + candidate.Title + "' complete?";
            else
                confirm.Message = "Apply this change to '" + candidate.Title + "'?";
            return confirm;
        }

        private static string ImportanceLabel(int importance)
        {
            if (importance >= 5) return "Critical";
            if (importance == 4) return "High";
            if (importance == 3) return "Medium";
            return "Low";
        }

        private static CommandOutcome ApplyLogProgress(AegisState state, CandidateRef candidate, int minutes, string note, long now, string source)
        {
            WorkLog log = new WorkLog();
            log.EntityType = candidate.EntityType;
            log.EntityId = candidate.Id;
            log.Title = candidate.Title;
            log.Minutes = Math.Max(1, minutes);
            log.Note = note ?? "";
            log.At = now;
            log.Source = source;
            log.CreatedAt = now;
            log.UpdatedAt = now;
            state.WorkLogs.Add(log);
            if (candidate.EntityType == "task")
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == candidate.Id);
                if (task != null)
                {
                    task.LastWorkedAt = now;
                    task.UpdatedAt = now;
                }
            }
            return Success("Logged " + log.Minutes + " minutes on '" + candidate.Title + "' (" + candidate.EntityType + ").");
        }

        /// <summary>Applies a pending change after explicit confirmation.</summary>
        public static CommandOutcome Confirm(AegisState state, ParsedCommand pending, bool confirmed, long now, string source)
        {
            if (pending == null) return Failure("No pending command.");
            if (!confirmed)
            {
                CommandOutcome cancelled = new CommandOutcome();
                cancelled.Success = false;
                cancelled.Message = "Cancelled. No changes were made.";
                return cancelled;
            }
            if (pending.ReviewProposal)
            {
                if (pending.DueAt > 0 && pending.DueAt <= now) return Failure("That time has already passed.");
                if (pending.Intent == CommandIntent.CreateTask) return ApplyCreateTask(state, pending, now, source);
                if (pending.Intent == CommandIntent.Remember) return ApplyRemember(state, pending, now, source);
                if (pending.Intent == CommandIntent.CreateEvent)
                {
                    if (pending.StartAt <= now) return Failure("That work block is in the past.");
                    if (state.Events.Any(e => !e.Deleted && e.Busy && e.StartAt < pending.EndAt && e.EndAt > pending.StartAt))
                        return Failure("That work block overlaps a busy calendar commitment.");
                    return ApplyCreateEvent(state, pending, now, source);
                }
                if (pending.Intent == CommandIntent.PauseSeries)
                {
                    var series = state.RecurringSeries.FirstOrDefault(item => item.Id == pending.TargetId && !item.Deleted && !item.Paused);
                    if (series == null || state.Projects.Any(project => project.Id == series.ProjectId && project.IsActive && project.MinWeeklyMinutes > 0))
                        return Failure("That recurrence is unavailable or has protected time.");
                    series.Paused = true;
                    series.PausedUntil = pending.DueAt;
                    series.UpdatedAt = now;
                    return Success("Paused new occurrences of '" + series.Title + "' until " + TimeUtil.FormatDate(pending.DueAt) + ".");
                }
                if (pending.Intent == CommandIntent.LogProgress)
                    return LogManualProgress(state, pending.TargetType, pending.TargetId, pending.Minutes, "", now, source);
            }
            if (pending.Intent == CommandIntent.CompleteTask)
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == pending.TargetId && t.IsOpen);
                if (task == null) return Failure("That task is no longer open.");
                task.Status = "done";
                task.CompletedAt = now;
                task.UpdatedAt = now;
                string message = "Completed '" + task.Title + "'.";
                if (!String.IsNullOrEmpty(task.Recurrence))
                {
                    long nextDue = RecurrenceRules.NextDue(task.DueAt, task.Recurrence);
                    if (nextDue <= 0) nextDue = RecurrenceRules.FirstDue(task.Recurrence, now, 18 * 60);
                    if (nextDue > 0)
                    {
                        TaskItem next = CloneForRecurrence(task, now, nextDue);
                        state.Tasks.Add(next);
                        message += " Next occurrence: " + TimeUtil.FormatDateTime(nextDue) + ".";
                    }
                }
                return Success(message);
            }
            if (pending.Intent == CommandIntent.RescheduleTask)
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == pending.TargetId && t.IsOpen);
                if (task == null) return Failure("That task is no longer open.");
                if (pending.ReviewProposal && (task.Fixed || task.LockedStartAt > 0))
                    return Failure("That task is locked to its schedule.");
                if (pending.DueAt <= 0) return Failure("No new date was understood.");
                task.DueAt = pending.DueAt;
                task.RescheduleCount++;
                task.ReminderSentAt = 0;
                task.UpdatedAt = now;
                return Success("Moved '" + task.Title + "' to " + TimeUtil.FormatDateTime(task.DueAt) + ".");
            }
            if (pending.Intent == CommandIntent.DeleteTask || (pending.Intent == CommandIntent.Forget && pending.TargetType == "task"))
            {
                TaskItem task = state.Tasks.FirstOrDefault(t => t.Id == pending.TargetId && !t.Deleted);
                if (task == null) return Failure("That task no longer exists.");
                task.Deleted = true;
                task.UpdatedAt = now;
                return Success("Deleted task '" + task.Title + "'.");
            }
            if (pending.Intent == CommandIntent.Forget && pending.TargetType == "memory")
            {
                MemoryItem memory = state.Memories.FirstOrDefault(m => m.Id == pending.TargetId && !m.Deleted);
                if (memory == null) return Failure("That memory no longer exists.");
                memory.Deleted = true;
                memory.UpdatedAt = now;
                return Success("Forgot the memory '" + memory.Title + "'.");
            }
            if (pending.Intent == CommandIntent.CompleteProject)
            {
                ProjectItem project = state.Projects.FirstOrDefault(p => p.Id == pending.TargetId && p.IsActive);
                if (project == null) return Failure("That project is no longer active.");
                project.Status = "done";
                project.UpdatedAt = now;
                return Success("Marked project '" + project.Title + "' complete.");
            }
            if (pending.Intent == CommandIntent.CompleteGoal)
            {
                GoalItem goal = state.Goals.FirstOrDefault(g => g.Id == pending.TargetId && g.IsActive);
                if (goal == null) return Failure("That goal is no longer active.");
                goal.Status = "done";
                goal.UpdatedAt = now;
                return Success("Marked goal '" + goal.Title + "' complete.");
            }
            return Failure("That change is not supported.");
        }

        private static TaskItem CloneForRecurrence(TaskItem source, long now, long nextDue)
        {
            TaskItem next = new TaskItem();
            next.Title = source.Title;
            next.Notes = source.Notes;
            next.Status = "open";
            next.ProjectId = source.ProjectId;
            next.GoalId = source.GoalId;
            next.Importance = source.Importance;
            next.EstimateMinutes = source.EstimateMinutes;
            next.DueAt = nextDue;
            next.Recurrence = source.Recurrence;
            next.Energy = source.Energy;
            next.Tags = new List<string>(source.Tags ?? new List<string>());
            next.Source = "recurrence";
            next.CreatedAt = now;
            next.UpdatedAt = now;
            return next;
        }
    }
}
