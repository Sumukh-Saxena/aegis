using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aegis.Windows.Tests
{
    internal static partial class CoreTests
    {
        private static int _checks;

        private static int Main(string[] args)
        {
            DateTime localNow = new DateTime(2026, 12, 31, 10, 0, 0);
            long now = TimeUtil.DateTimeToMillis(localNow);
            try
            {
                RunDateAndCommandTests(now);
                RunTaskFlowTests(now);
                RunProjectGoalEventTests(now);
                RunMemoryTests(now);
                RunImportTests(now);
                RunCouncilTests(now);
                RunBriefingTests(now);
                RunEngineTests(now);
                RunUpgradeTests(now);
                RunBehaviorTests(now);
                RunSyncTests(now);
                RunStoreTests(now);
                Console.WriteLine("Windows core tests passed (" + _checks + " checks).");
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("TEST FAILURE: " + exception.Message);
                Console.Error.WriteLine(exception.StackTrace);
                return 1;
            }
        }

        private static void Assert(bool condition, string name)
        {
            _checks++;
            if (!condition) throw new InvalidOperationException("Failed: " + name);
        }

        private static void AssertEqual(object expected, object actual, string name)
        {
            _checks++;
            if (!Object.Equals(expected, actual))
                throw new InvalidOperationException("Failed: " + name + " (expected '" + expected + "', got '" + actual + "')");
        }

        private static AegisState NewState()
        {
            AegisState state = new AegisState();
            state.Normalize();
            state.Settings.DailyCapacityMinutes = 240;
            state.Settings.WeekendCapacityMinutes = 60;
            state.Settings.WorkdayStartMinute = 9 * 60;
            state.Settings.WorkdayEndMinute = 17 * 60;
            state.Settings.BufferMinutes = 0;
            state.Settings.DefaultTaskMinutes = 60;
            state.Settings.WorkingDays = new List<int> { 1, 2, 3, 4, 5 };
            return state;
        }

        private static CommandOutcome Run(AegisState state, string text, long now)
        {
            return CommandProcessor.Execute(state, CommandProcessor.Parse(text, now), now, "test");
        }

        private static CommandOutcome RunConfirmed(AegisState state, string text, long now)
        {
            CommandOutcome outcome = Run(state, text, now);
            if (outcome.NeedsChoice) throw new InvalidOperationException("Unexpected choice for: " + text);
            if (outcome.NeedsConfirmation) return CommandProcessor.Confirm(state, outcome.Pending, true, now, "test");
            return outcome;
        }

        private static void RunDateAndCommandTests(long now)
        {
            long parsed; bool hasTime;
            Assert(DateParser.TryParseDateTime("tomorrow", now, 18 * 60, out parsed, out hasTime), "parse tomorrow");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 18, 0, 0)), parsed, "tomorrow at 18:00");
            Assert(DateParser.TryParseDateTime("tomorrow at 3pm", now, 18 * 60, out parsed, out hasTime), "parse tomorrow 3pm");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 15, 0, 0)), parsed, "tomorrow 15:00");
            Assert(hasTime, "explicit time flag");
            Assert(DateParser.TryParseDateTime("Friday", now, 18 * 60, out parsed, out hasTime), "parse weekday");
            AssertEqual(DayOfWeek.Friday, TimeUtil.MillsToLocal(parsed).DayOfWeek, "weekday");
            AssertEqual(new DateTime(2027, 1, 1), TimeUtil.MillsToLocal(parsed).Date, "next Friday from Thursday");
            Assert(DateParser.TryParseDateTime("next Friday", now, 18 * 60, out parsed, out hasTime), "parse next weekday");
            AssertEqual(new DateTime(2027, 1, 8), TimeUtil.MillsToLocal(parsed).Date, "next Friday means following week");
            Assert(DateParser.TryParseDateTime("2027-01-15 at 09:30", now, 18 * 60, out parsed, out hasTime), "parse ISO datetime");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 15, 9, 30, 0)), parsed, "ISO 09:30");
            Assert(DateParser.TryParseDateTime("on 2027-01-15", now, 18 * 60, out parsed, out hasTime), "parse on ISO");
            Assert(!DateParser.TryParseDateTime("someday", now, 18 * 60, out parsed, out hasTime), "reject vague date");
            Assert(!DateParser.TryParseDateTime("tomorrow meeting", now, 18 * 60, out parsed, out hasTime), "reject trailing junk after date");
            int minutes;
            Assert(DateParser.TryParseDuration("1 hour 30 minutes", out minutes) && minutes == 90, "duration 1h30m");
            Assert(DateParser.TryParseDuration("45m", out minutes) && minutes == 45, "duration 45m");
            Assert(DateParser.TryParseDuration("half an hour", out minutes) && minutes == 30, "duration half hour");
            Assert(DateParser.TryParseDuration("for 2 hours", out minutes) && minutes == 120, "duration for 2 hours");
            Assert(!DateParser.TryParseDuration("45 minutes maybe", out minutes), "reject duration junk");

            ParsedCommand create = CommandProcessor.Parse("Add task prepare lab report tomorrow", now);
            AssertEqual(CommandIntent.CreateTask, create.Intent, "create intent");
            AssertEqual("prepare lab report", create.Title, "create title");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 18, 0, 0)), create.DueAt, "create due");

            ParsedCommand move = CommandProcessor.Parse("Move lab report to Friday", now);
            AssertEqual(CommandIntent.RescheduleTask, move.Intent, "reschedule intent");
            AssertEqual(DayOfWeek.Friday, TimeUtil.MillsToLocal(move.DueAt).DayOfWeek, "reschedule weekday");

            ParsedCommand complete = CommandProcessor.Parse("Complete lab report", now);
            AssertEqual(CommandIntent.CompleteTask, complete.Intent, "complete intent");
            AssertEqual("lab report", complete.Title, "complete title");
            AssertEqual(CommandIntent.Unknown, CommandProcessor.Parse("open the window", now).Intent, "unknown command safety");
            Assert(CommandProcessor.Parse("open the window", now).Hint.Length > 0, "unknown has hint");

            ParsedCommand full = CommandProcessor.Parse("Add task Write report tomorrow at 5pm for 45 minutes in project Thesis high priority", now);
            AssertEqual(CommandIntent.CreateTask, full.Intent, "full create intent");
            AssertEqual("Write report", full.Title, "full create title");
            AssertEqual("Thesis", full.ProjectTitle, "full create project");
            AssertEqual(45, full.EstimateMinutes, "full create estimate");
            AssertEqual(4, full.Importance, "full create importance");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 17, 0, 0)), full.DueAt, "full create due");

            ParsedCommand mixedOrder = CommandProcessor.Parse("add task Read chapter for 30 minutes in project Thesis tomorrow", now);
            AssertEqual("Read chapter", mixedOrder.Title, "modifier order title");
            AssertEqual("Thesis", mixedOrder.ProjectTitle, "modifier order project");
            AssertEqual(30, mixedOrder.EstimateMinutes, "modifier order estimate");
            AssertEqual(new DateTime(2027, 1, 1), TimeUtil.DateOnly(mixedOrder.DueAt), "modifier order date");

            ParsedCommand recurring = CommandProcessor.Parse("add task weekly review every Friday 4pm", now);
            AssertEqual("weekly:FRI", recurring.Recurrence, "weekly recurrence rule keeps weekday");
            AssertEqual("weekly review", recurring.Title, "recurring title");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 16, 0, 0)), recurring.DueAt, "recurring first due");

            ParsedCommand weekdayRecurring = CommandProcessor.Parse("add task standup every weekday at 9am", now);
            AssertEqual("weekdays", weekdayRecurring.Recurrence, "weekday recurrence rule");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 9, 0, 0)), weekdayRecurring.DueAt, "weekday first due");

            ParsedCommand multiRecurring = CommandProcessor.Parse("add task gym every monday and wednesday", now);
            AssertEqual("weekly:MON,WED", multiRecurring.Recurrence, "multi-day recurrence rule");
            AssertEqual(DayOfWeek.Monday, TimeUtil.MillsToLocal(multiRecurring.DueAt).DayOfWeek, "multi recurrence first due");

            ParsedCommand remind = CommandProcessor.Parse("remind me to call mom tomorrow", now);
            AssertEqual(CommandIntent.CreateTask, remind.Intent, "remind me intent");
            AssertEqual("call mom", remind.Title, "remind me title");

            ParsedCommand rememberTo = CommandProcessor.Parse("remember to submit the form tomorrow", now);
            AssertEqual(CommandIntent.CreateTask, rememberTo.Intent, "remember to is a task");
            AssertEqual("submit the form", rememberTo.Title, "remember to title");

            ParsedCommand priority = CommandProcessor.Parse("make lab report high priority", now);
            AssertEqual(CommandIntent.SetPriority, priority.Intent, "set priority intent");
            AssertEqual(4, priority.Importance, "set priority value");
            AssertEqual("lab report", priority.Title, "set priority title");

            ParsedCommand estimate = CommandProcessor.Parse("lab report will take 90 minutes", now);
            AssertEqual(CommandIntent.SetEstimate, estimate.Intent, "set estimate intent");
            AssertEqual(90, estimate.EstimateMinutes, "set estimate value");

            ParsedCommand noDuration = CommandProcessor.Parse("I worked on lab report", now);
            AssertEqual(CommandIntent.Unknown, noDuration.Intent, "progress without duration asks clarification");
            Assert(noDuration.Hint.Contains("How long"), "progress clarification hint");

            ParsedCommand help = CommandProcessor.Parse("help", now);
            AssertEqual(CommandIntent.Help, help.Intent, "help intent");
            ParsedCommand pause = CommandProcessor.Parse("stop talking", now);
            AssertEqual(CommandIntent.Pause, pause.Intent, "pause intent");

            ParsedCommand focus = CommandProcessor.Parse("What should I work on now?", now);
            AssertEqual(CommandIntent.Focus, focus.Intent, "focus intent");
            AssertEqual(CommandIntent.Briefing, CommandProcessor.Parse("Give me a briefing", now).Intent, "briefing intent");
            AssertEqual("Evening", CommandProcessor.Parse("evening review", now).BriefingKind, "evening review kind");
            AssertEqual("Weekly", CommandProcessor.Parse("weekly review", now).BriefingKind, "weekly review kind");
            AssertEqual(CommandIntent.Recall, CommandProcessor.Parse("what do you remember about deep work?", now).Intent, "recall intent");
            AssertEqual(CommandIntent.Agenda, CommandProcessor.Parse("what's on my calendar today?", now).Intent, "agenda calendar intent");
            AssertEqual("week", CommandProcessor.Parse("what's due this week?", now).Range, "agenda due week");
            AssertEqual(CommandIntent.Council, CommandProcessor.Parse("council: should I take on another project?", now).Intent, "council intent");

            List<TaskItem> matches = CommandProcessor.FindOpenTaskMatches(NewState(), "x");
            AssertEqual(0, matches.Count, "empty state no matches");
            AegisState matchState = NewState();
            matchState.Tasks.Add(new TaskItem { Title = "Lab report", Status = "open" });
            matchState.Tasks.Add(new TaskItem { Title = "Lab report review", Status = "open" });
            matchState.Tasks.Add(new TaskItem { Title = "Old lab report", Status = "done" });
            List<TaskItem> found = CommandProcessor.FindOpenTaskMatches(matchState, "lab report");
            AssertEqual(2, found.Count, "ambiguous task lookup keeps all candidates and excludes completed");
            AssertEqual("Lab report", found[0].Title, "exact match ranked first");
        }

        private static void RunTaskFlowTests(long now)
        {
            AegisState state = NewState();
            CommandOutcome add = Run(state, "Add task prepare lab report tomorrow", now);
            Assert(add.Success, "add task succeeds");
            AssertEqual(1, state.Tasks.Count, "task stored");
            TaskItem task = state.Tasks[0];
            AssertEqual("prepare lab report", task.Title, "stored title");
            AssertEqual("test", task.Source, "stored source");
            AssertEqual(now, task.UpdatedAt, "stored updatedAt");

            CommandOutcome complete = Run(state, "complete lab report", now + 1000);
            Assert(complete.NeedsConfirmation, "complete asks confirmation");
            AssertEqual(task.Id, complete.Pending.TargetId, "confirmation targets task");
            CommandOutcome cancel = CommandProcessor.Confirm(state, complete.Pending, false, now + 1000, "test");
            Assert(!cancel.Success && task.IsOpen, "cancelling confirm changes nothing");
            CommandOutcome confirmed = CommandProcessor.Confirm(state, complete.Pending, true, now + 2000, "test");
            Assert(confirmed.Success && task.IsCompleted, "confirmed complete marks done");
            AssertEqual(now + 2000, task.CompletedAt, "completedAt set");

            // Recurring task completion creates the next occurrence.
            CommandOutcome recAdd = Run(state, "add task weekly review every Friday 4pm", now);
            Assert(recAdd.Success, "recurring add");
            TaskItem recurring = state.Tasks.First(t => t.Title == "weekly review");
            AssertEqual("weekly:FRI", recurring.Recurrence, "recurring stored rule");
            CommandOutcome recComplete = RunConfirmed(state, "complete weekly review", now);
            Assert(recComplete.Success && recComplete.Message.Contains("Next occurrence"), "recurring completion schedules next");
            TaskItem nextOccurrence = state.Tasks.FirstOrDefault(t => t.Title == "weekly review" && t.IsOpen);
            Assert(nextOccurrence != null, "next recurrence exists");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 8, 16, 0, 0)), nextOccurrence.DueAt, "next occurrence advanced 7 days");
            AssertEqual(1, state.Tasks.Count(t => t.Title == "weekly review" && t.IsCompleted), "old occurrence kept as history");

            // Disambiguation and reschedule.
            AegisState ambiguous = NewState();
            Run(ambiguous, "add task Lab report tomorrow", now);
            Run(ambiguous, "add task Lab report review tomorrow", now);
            CommandOutcome choice = Run(ambiguous, "complete lab report", now);
            Assert(choice.NeedsChoice, "ambiguous complete asks which task");
            AssertEqual(2, choice.Candidates.Count, "two candidates");
            AssertEqual("Lab report", choice.Candidates[0].Title, "exact candidate first");
            CommandOutcome afterChoice = CommandProcessor.Choose(ambiguous, choice.Pending, choice.Candidates[1].EntityType, choice.Candidates[1].Id, now, "test");
            Assert(afterChoice.NeedsConfirmation, "choice then confirmation");
            AssertEqual("Lab report review", afterChoice.Pending.TargetTitle, "chosen target retained");
            CommandOutcome doneChoice = CommandProcessor.Confirm(ambiguous, afterChoice.Pending, true, now, "test");
            Assert(doneChoice.Success, "chosen task completed");
            Assert(ambiguous.Tasks.First(t => t.Title == "Lab report").IsOpen, "other task untouched");
            Assert(ambiguous.Tasks.First(t => t.Title == "Lab report review").IsCompleted, "chosen task done");

            CommandOutcome move = Run(ambiguous, "move lab report to Friday 3pm", now);
            Assert(move.NeedsConfirmation, "reschedule asks confirmation");
            CommandOutcome moved = CommandProcessor.Confirm(ambiguous, move.Pending, true, now, "test");
            TaskItem movedTask = ambiguous.Tasks.First(t => t.Title == "Lab report");
            Assert(moved.Success && movedTask.DueAt == TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 15, 0, 0)), "rescheduled to Friday 15:00");
            AssertEqual(1, movedTask.RescheduleCount, "reschedule count incremented");
            AssertEqual(0L, movedTask.ReminderSentAt, "reschedule resets reminder");

            CommandOutcome priority = Run(ambiguous, "make lab report high priority", now);
            Assert(priority.Success && movedTask.Importance == 4, "priority applied");
            CommandOutcome estimate = Run(ambiguous, "lab report will take 90 minutes", now);
            Assert(estimate.Success && movedTask.EstimateMinutes == 90, "estimate applied");
            CommandOutcome progress = Run(ambiguous, "worked on lab report for 45 minutes", now + 5000);
            Assert(progress.Success, "progress logged");
            AssertEqual(1, ambiguous.WorkLogs.Count, "work log added");
            AssertEqual(45, ambiguous.WorkLogs[0].Minutes, "work log minutes");
            AssertEqual("task", ambiguous.WorkLogs[0].EntityType, "work log entity type");
            AssertEqual(movedTask.Id, ambiguous.WorkLogs[0].EntityId, "work log entity id");
            AssertEqual(now + 5000, movedTask.LastWorkedAt, "task lastWorkedAt updated");

            CommandOutcome delete = Run(ambiguous, "delete task lab report", now);
            Assert(delete.NeedsConfirmation, "delete asks confirmation");
            CommandOutcome deleted = CommandProcessor.Confirm(ambiguous, delete.Pending, true, now, "test");
            Assert(deleted.Success && movedTask.Deleted, "task deleted with tombstone");

            // Logging on a project.
            AegisState projectState = NewState();
            Run(projectState, "add task Draft introduction tomorrow in project Thesis", now);
            CommandOutcome projectLog = Run(projectState, "log 90 minutes on project Thesis", now);
            Assert(projectLog.Success, "project progress logged");
            AssertEqual("project", projectState.WorkLogs[0].EntityType, "project work log entity type");
            AssertEqual(90, projectState.WorkLogs[0].Minutes, "project work log minutes");

            CommandOutcome list = Run(ambiguous, "list tasks", now);
            Assert(list.Success, "list tasks");
        }

        private static void RunProjectGoalEventTests(long now)
        {
            AegisState state = NewState();
            ParsedCommand projectCmd = CommandProcessor.Parse("add project Thesis due 2027-03-30 important", now);
            AssertEqual(CommandIntent.CreateProject, projectCmd.Intent, "project intent");
            AssertEqual("Thesis", projectCmd.Title, "project title");
            AssertEqual(4, projectCmd.Importance, "project importance");
            AssertEqual(new DateTime(2027, 3, 30), TimeUtil.DateOnly(projectCmd.DueAt), "project deadline");
            CommandOutcome projectAdded = CommandProcessor.Execute(state, projectCmd, now, "test");
            Assert(projectAdded.Success && state.Projects.Count == 1, "project added");
            CommandOutcome duplicate = Run(state, "add project Thesis tomorrow", now);
            Assert(!duplicate.Success, "duplicate project rejected");

            CommandOutcome goalAdded = Run(state, "add goal Finish degree by 2027-06-30", now);
            Assert(goalAdded.Success && state.Goals.Count == 1, "goal added");
            AssertEqual(new DateTime(2027, 6, 30), TimeUtil.DateOnly(state.Goals[0].TargetDate), "goal target date");

            CommandOutcome eventAdded = Run(state, "add event Dentist tomorrow 3pm to 4pm", now);
            Assert(eventAdded.Success && state.Events.Count == 1, "event added");
            CalendarEvent appointment = state.Events[0];
            AssertEqual("Dentist", appointment.Title, "event title");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 15, 0, 0)), appointment.StartAt, "event start");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 16, 0, 0)), appointment.EndAt, "event end");
            Assert(!appointment.AllDay && appointment.Busy, "timed event is busy");

            CommandOutcome allDay = Run(state, "add event Conference on 2027-02-01", now);
            Assert(allDay.Success, "all-day event added");
            CalendarEvent conference = state.Events.Last();
            Assert(conference.AllDay && !conference.Busy, "all-day event not busy");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 2, 1, 0, 0, 0)), conference.StartAt, "all-day start");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 2, 2, 0, 0, 0)), conference.EndAt, "all-day end");

            CommandOutcome withDuration = Run(state, "add event Lab meeting tomorrow for 90 minutes", now);
            Assert(withDuration.Success, "event with duration added");
            CalendarEvent meeting = state.Events.Last();
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 9, 0, 0)), meeting.StartAt, "timed-by-duration start");
            AssertEqual(TimeUtil.DateTimeToMillis(new DateTime(2027, 1, 1, 10, 30, 0)), meeting.EndAt, "timed-by-duration end");

            CommandOutcome completeProject = Run(state, "complete project Thesis", now);
            Assert(completeProject.NeedsConfirmation, "complete project asks confirmation");
            CommandOutcome confirmed = CommandProcessor.Confirm(state, completeProject.Pending, true, now, "test");
            Assert(confirmed.Success && state.Projects[0].Status == "done", "project completed");

            Run(state, "add task Draft chapter", now);
            CommandOutcome link = Run(state, "add task Run experiment tomorrow in project Thesis", now);
            Assert(link.Success, "task in existing/inactive project still links");
            TaskItem linked = state.Tasks.Last();
            AssertEqual(state.Projects[0].Id, linked.ProjectId, "existing project linked");

            CommandOutcome newProject = Run(state, "add task Literature search in project NewProject", now);
            Assert(newProject.Success && state.Projects.Any(p => p.Title == "NewProject" && p.IsActive), "project auto-created from task command");
        }

        private static void RunMemoryTests(long now)
        {
            AegisState state = NewState();
            ParsedCommand parsed = CommandProcessor.Parse("remember that I prefer deep work in the morning", now);
            AssertEqual(CommandIntent.Remember, parsed.Intent, "remember intent");
            AssertEqual("preference", parsed.MemoryCategory, "memory category");
            AssertEqual(4, parsed.Importance, "memory importance");
            Assert(parsed.Title.StartsWith("Prefer deep work"), "memory title derived: " + parsed.Title);
            CommandOutcome added = CommandProcessor.Execute(state, parsed, now, "test");
            Assert(added.Success && state.Memories.Count == 1, "memory added");
            CommandOutcome duplicate = Run(state, "remember that I prefer deep work in the morning", now);
            Assert(duplicate.Success && state.Memories.Count == 1, "duplicate memory not repeated");

            Run(state, "remember that my supervisor prefers written updates", now);
            AssertEqual(2, state.Memories.Count, "second memory added");
            CommandOutcome recall = Run(state, "what do you remember about deep work?", now);
            Assert(recall.Success && recall.Message.Contains("deep work in the morning") && !recall.Message.Contains("supervisor"), "recall filters by query");
            CommandOutcome recallAll = Run(state, "what are my memories", now);
            Assert(recallAll.Message.Contains("deep work") && recallAll.Message.Contains("supervisor"), "recall all");
            CommandOutcome recallNone = Run(state, "what do you remember about scuba diving?", now);
            Assert(recallNone.Message.Contains("don't have"), "recall miss");

            CommandOutcome forget = Run(state, "forget deep work", now);
            Assert(forget.NeedsConfirmation && forget.Pending.TargetType == "memory", "forget memory asks confirmation");
            CommandOutcome forgotten = CommandProcessor.Confirm(state, forget.Pending, true, now, "test");
            Assert(forgotten.Success && state.Memories.First(m => m.Title.StartsWith("Prefer")).Deleted, "memory tombstoned");
            CommandOutcome recallAfter = Run(state, "what do you remember about deep work?", now);
            Assert(recallAfter.Message.Contains("don't have"), "forgotten memory not recalled");

            CommandOutcome forgetMissing = Run(state, "forget nonexistent thing", now);
            Assert(!forgetMissing.Success && !forgetMissing.NeedsConfirmation, "forget missing fails cleanly");
        }

        private static void RunImportTests(long now)
        {
            string markdown = "# Machine Learning Roadmap\n\n"
                + "Intro text that is not a task.\n\n"
                + "## Week 1: Foundations\n"
                + "- [ ] Linear algebra review (90 min) due 2027-01-10\n"
                + "- [x] Install Python environment (20m)\n"
                + "- [ ] Watch lecture 1 - 45 minutes due Friday !high\n"
                + "1. Read chapter 1 (high priority) by 2027-01-05\n"
                + "2. [ ] Nested checkbox bullet (30 min)\n\n"
                + "## Phase 2: Modelling\n"
                + "### Week 2: Training\n"
                + "* Train baseline model [2h] due tomorrow\n";
            ImportResult result = ImportParser.Parse(markdown, now);
            AssertEqual("Machine Learning Roadmap", result.ProjectTitle, "import project title");
            AssertEqual(6, result.Tasks.Count, "import task count");
            ImportedTask first = result.Tasks[0];
            AssertEqual("Linear algebra review", first.Title, "import first title");
            AssertEqual(90, first.EstimateMinutes, "import first estimate");
            AssertEqual(new DateTime(2027, 1, 10), TimeUtil.DateOnly(first.DueAt), "import first due");
            Assert(first.Notes.Contains("Week 1: Foundations"), "import section note");
            Assert(result.Tasks[1].Completed, "checked item marked completed");
            AssertEqual(20, result.Tasks[1].EstimateMinutes, "checked item estimate");
            AssertEqual("Watch lecture 1", result.Tasks[2].Title, "dash duration stripped");
            AssertEqual(45, result.Tasks[2].EstimateMinutes, "dash duration value");
            AssertEqual(4, result.Tasks[2].Importance, "bang priority parsed");
            AssertEqual(new DateTime(2027, 1, 1), TimeUtil.DateOnly(result.Tasks[2].DueAt), "due Friday in title stripped");
            AssertEqual("Read chapter 1", result.Tasks[3].Title, "numbered item title");
            AssertEqual(4, result.Tasks[3].Importance, "paren priority parsed");
            AssertEqual(new DateTime(2027, 1, 5), TimeUtil.DateOnly(result.Tasks[3].DueAt), "by date parsed");
            AssertEqual("Nested checkbox bullet", result.Tasks[4].Title, "numbered checkbox item parsed");
            AssertEqual(30, result.Tasks[4].EstimateMinutes, "numbered checkbox estimate parsed");
            Assert(result.Tasks[4].Notes.Contains("Week 1: Foundations"), "numbered checkbox keeps section note");
            AssertEqual("Train baseline model", result.Tasks[5].Title, "second section title");
            AssertEqual(120, result.Tasks[5].EstimateMinutes, "bracket hours parsed");
            AssertEqual(new DateTime(2027, 1, 1), TimeUtil.DateOnly(result.Tasks[5].DueAt), "due tomorrow parsed");
            Assert(result.Tasks[5].Notes.Contains("Week 2: Training"), "latest section note");

            AegisState state = NewState();
            ImportApplicationResult applied = ImportParser.Apply(state, result, now, "import");
            Assert(applied.CreatedProject && applied.TasksAdded == 6 && applied.CompletedTasks == 1, "import applied");
            AssertEqual(1, state.Projects.Count, "import creates one project");
            AssertEqual(6, state.Tasks.Count(t => t.ProjectId == applied.ProjectId), "import tasks linked");
            AssertEqual(1, state.Tasks.Count(t => t.IsCompleted), "import completed task status count");
            ImportApplicationResult second = ImportParser.Apply(state, ImportParser.Parse(markdown, now), now, "import");
            AssertEqual(6, second.SkippedDuplicates, "re-import skips duplicates");
            Assert(!second.CreatedProject, "re-import reuses project");

            ImportResult empty = ImportParser.Parse("Just some prose\nwith no lists.", now);
            AssertEqual(0, empty.Tasks.Count, "prose yields no tasks");
            Assert(empty.Warnings.Count > 0, "empty import warning");
        }

        private static void RunCouncilTests(long now)
        {
            AegisState overloaded = NewState();
            overloaded.Tasks.Add(new TaskItem { Title = "Big deadline", Status = "open", DueAt = now + 4 * 3600000L, EstimateMinutes = 600, Importance = 5, CreatedAt = now - 3 * 86400000L, UpdatedAt = now });
            DecisionRecord record = CouncilEngine.Decide(overloaded, "Should I join another project or focus on my thesis?", now, null, false);
            AssertEqual(6, record.Perspectives.Count, "six council voices");
            Assert(record.Verdict.StartsWith(CouncilEngine.Reduce) || record.Verdict.StartsWith(CouncilEngine.Decline), "overloaded council recommends reduce/decline: " + record.Verdict);
            Assert(record.Context.Contains("Capacity next 7 days"), "council context includes capacity");
            AssertEqual(1, overloaded.Decisions.Count, "decision stored");
            string formatted = CouncilEngine.FormatDecision(record);
            Assert(formatted.Contains("Council verdict") && formatted.Contains("Contrarian") && formatted.Contains("Chairman"), "council formatted output");

            AegisState light = NewState();
            DecisionRecord easy = CouncilEngine.Decide(light, "Should I try a one session workshop?", now, null, false);
            Assert(easy.Verdict.StartsWith(CouncilEngine.Proceed), "light reversible trial proceeds: " + easy.Verdict);
        }

        private static void RunBriefingTests(long now)
        {
            AegisState state = NewState();
            state.Settings.UserName = "Sam";
            Run(state, "add event Lab meeting tomorrow 10am to 11am", now);
            Run(state, "add task Submit report tomorrow at 5pm", now);
            Run(state, "add task Overdue essay yesterday", now);
            Run(state, "worked on Submit report for 30 minutes", now);

            Briefing morning = BriefingEngine.Generate(state, now, BriefingKind.Morning);
            Assert(morning.Title == "Morning briefing" && morning.Text.Contains("Sam") && morning.Text.Contains("Submit report"), "morning briefing content");
            Assert(morning.Spoken.Length > 50 && !morning.Spoken.Contains("•"), "morning briefing speech cleans bullets");
            Briefing evening = BriefingEngine.Generate(state, now + 11L * 3600000L, BriefingKind.Evening);
            Assert(evening.Title == "Evening review" && evening.Text.Contains("evening review") && evening.Text.Contains("Submit report"), "evening briefing content");
            Briefing weekly = BriefingEngine.Generate(state, now, BriefingKind.Weekly);
            Assert(weekly.Text.Contains("Weekly review") && weekly.Text.Contains("Next 7 days"), "weekly briefing content");
            Assert(BriefingEngine.Generate(state, now, BriefingKind.Morning).Text.Contains("overdue"), "morning briefing mentions overdue");

            DeviceSettings device = new DeviceSettings();
            Assert(!BriefingEngine.DueScheduledBriefing(state, device, now).HasValue, "no scheduled briefing by default");
            state.Settings.MorningBriefingEnabled = true;
            state.Settings.MorningBriefingMinute = 8 * 60;
            BriefingKind? due = BriefingEngine.DueScheduledBriefing(state, device, now);
            Assert(due.HasValue && due.Value == BriefingKind.Morning, "morning briefing due after scheduled time");
            BriefingEngine.MarkDelivered(device, BriefingKind.Morning, now);
            Assert(!BriefingEngine.DueScheduledBriefing(state, device, now).HasValue, "delivered briefing not repeated same day");
            Assert(!BriefingEngine.DueScheduledBriefing(state, device, now + 86400000L - 3L * 3600000L).HasValue, "next day delivered? should be due only at time");
            BriefingKind? nextDay = BriefingEngine.DueScheduledBriefing(state, device, now + 86400000L);
            Assert(nextDay.HasValue && nextDay.Value == BriefingKind.Morning, "briefing due again next day");
        }
    }
}
