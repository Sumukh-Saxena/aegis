package com.aegis.voice

import org.junit.Test
import com.aegis.voice.TestSupport.DAY
import com.aegis.voice.TestSupport.assertEqual
import com.aegis.voice.TestSupport.assertTrue
import com.aegis.voice.TestSupport.local
import com.aegis.voice.TestSupport.newState
import com.aegis.voice.TestSupport.runCommand
import com.aegis.voice.TestSupport.runConfirmed
import com.aegis.voice.TestSupport.testNow
import java.time.DayOfWeek

/** Mirrors RunDateAndCommandTests / RunTaskFlowTests / RunProjectGoalEventTests / RunMemoryTests from windows/tests/CoreTests.cs. */
class CoreCommandTest {

    @Test
    fun dateAndCommandParsing() {
        val now = testNow()

        var parsed = DateParser.tryParseDateTime("tomorrow", now, 18 * 60)
        assertTrue(parsed != null, "parse tomorrow")
        assertEqual(local(2027, 1, 1, 18, 0), parsed!!.millis, "tomorrow at 18:00")

        parsed = DateParser.tryParseDateTime("tomorrow at 3pm", now, 18 * 60)
        assertTrue(parsed != null, "parse tomorrow 3pm")
        assertEqual(local(2027, 1, 1, 15, 0), parsed!!.millis, "tomorrow 15:00")
        assertTrue(parsed.hasExplicitTime, "explicit time flag")

        parsed = DateParser.tryParseDateTime("Friday", now, 18 * 60)
        assertTrue(parsed != null, "parse weekday")
        assertEqual(DayOfWeek.FRIDAY, TimeUtil.millsToLocal(parsed!!.millis).dayOfWeek, "weekday")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 1)), TimeUtil.dateOnly(parsed.millis), "next Friday from Thursday")

        parsed = DateParser.tryParseDateTime("next Friday", now, 18 * 60)
        assertTrue(parsed != null, "parse next weekday")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 8)), TimeUtil.dateOnly(parsed!!.millis), "next Friday means following week")

        parsed = DateParser.tryParseDateTime("2027-01-15 at 09:30", now, 18 * 60)
        assertTrue(parsed != null, "parse ISO datetime")
        assertEqual(local(2027, 1, 15, 9, 30), parsed!!.millis, "ISO 09:30")

        assertTrue(DateParser.tryParseDateTime("on 2027-01-15", now, 18 * 60) != null, "parse on ISO")
        assertTrue(DateParser.tryParseDateTime("someday", now, 18 * 60) == null, "reject vague date")
        assertTrue(DateParser.tryParseDateTime("tomorrow meeting", now, 18 * 60) == null, "reject trailing junk after date")

        assertEqual(90, DateParser.tryParseDuration("1 hour 30 minutes"), "duration 1h30m")
        assertEqual(45, DateParser.tryParseDuration("45m"), "duration 45m")
        assertEqual(30, DateParser.tryParseDuration("half an hour"), "duration half hour")
        assertEqual(120, DateParser.tryParseDuration("for 2 hours"), "duration for 2 hours")
        assertTrue(DateParser.tryParseDuration("45 minutes maybe") == null, "reject duration junk")

        val create = CommandProcessor.parse("Add task prepare lab report tomorrow", now)
        assertEqual(CommandIntent.CREATE_TASK, create.intent, "create intent")
        assertEqual("prepare lab report", create.title, "create title")
        assertEqual(local(2027, 1, 1, 18, 0), create.dueAt, "create due")

        val move = CommandProcessor.parse("Move lab report to Friday", now)
        assertEqual(CommandIntent.RESCHEDULE_TASK, move.intent, "reschedule intent")
        assertEqual(DayOfWeek.FRIDAY, TimeUtil.millsToLocal(move.dueAt).dayOfWeek, "reschedule weekday")

        val complete = CommandProcessor.parse("Complete lab report", now)
        assertEqual(CommandIntent.COMPLETE_TASK, complete.intent, "complete intent")
        assertEqual("lab report", complete.title, "complete title")
        assertEqual(CommandIntent.UNKNOWN, CommandProcessor.parse("open the window", now).intent, "unknown command safety")
        assertTrue(CommandProcessor.parse("open the window", now).hint.isNotEmpty(), "unknown has hint")

        val full = CommandProcessor.parse("Add task Write report tomorrow at 5pm for 45 minutes in project Thesis high priority", now)
        assertEqual(CommandIntent.CREATE_TASK, full.intent, "full create intent")
        assertEqual("Write report", full.title, "full create title")
        assertEqual("Thesis", full.projectTitle, "full create project")
        assertEqual(45, full.estimateMinutes, "full create estimate")
        assertEqual(4, full.importance, "full create importance")
        assertEqual(local(2027, 1, 1, 17, 0), full.dueAt, "full create due")

        val mixedOrder = CommandProcessor.parse("add task Read chapter for 30 minutes in project Thesis tomorrow", now)
        assertEqual("Read chapter", mixedOrder.title, "modifier order title")
        assertEqual("Thesis", mixedOrder.projectTitle, "modifier order project")
        assertEqual(30, mixedOrder.estimateMinutes, "modifier order estimate")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 1)), TimeUtil.dateOnly(mixedOrder.dueAt), "modifier order date")

        val recurring = CommandProcessor.parse("add task weekly review every Friday 4pm", now)
        assertEqual("weekly:FRI", recurring.recurrence, "weekly recurrence rule keeps weekday")
        assertEqual("weekly review", recurring.title, "recurring title")
        assertEqual(local(2027, 1, 1, 16, 0), recurring.dueAt, "recurring first due")

        val weekdayRecurring = CommandProcessor.parse("add task standup every weekday at 9am", now)
        assertEqual("weekdays", weekdayRecurring.recurrence, "weekday recurrence rule")
        assertEqual(local(2027, 1, 1, 9, 0), weekdayRecurring.dueAt, "weekday first due")

        val multiRecurring = CommandProcessor.parse("add task gym every monday and wednesday", now)
        assertEqual("weekly:MON,WED", multiRecurring.recurrence, "multi-day recurrence rule")
        assertEqual(DayOfWeek.MONDAY, TimeUtil.millsToLocal(multiRecurring.dueAt).dayOfWeek, "multi recurrence first due")

        val remind = CommandProcessor.parse("remind me to call mom tomorrow", now)
        assertEqual(CommandIntent.CREATE_TASK, remind.intent, "remind me intent")
        assertEqual("call mom", remind.title, "remind me title")

        val rememberTo = CommandProcessor.parse("remember to submit the form tomorrow", now)
        assertEqual(CommandIntent.CREATE_TASK, rememberTo.intent, "remember to is a task")
        assertEqual("submit the form", rememberTo.title, "remember to title")

        val priority = CommandProcessor.parse("make lab report high priority", now)
        assertEqual(CommandIntent.SET_PRIORITY, priority.intent, "set priority intent")
        assertEqual(4, priority.importance, "set priority value")
        assertEqual("lab report", priority.title, "set priority title")

        val estimate = CommandProcessor.parse("lab report will take 90 minutes", now)
        assertEqual(CommandIntent.SET_ESTIMATE, estimate.intent, "set estimate intent")
        assertEqual(90, estimate.estimateMinutes, "set estimate value")

        val noDuration = CommandProcessor.parse("I worked on lab report", now)
        assertEqual(CommandIntent.UNKNOWN, noDuration.intent, "progress without duration asks clarification")
        assertTrue(noDuration.hint.contains("How long"), "progress clarification hint")

        assertEqual(CommandIntent.HELP, CommandProcessor.parse("help", now).intent, "help intent")
        assertEqual(CommandIntent.PAUSE, CommandProcessor.parse("stop talking", now).intent, "pause intent")
        assertEqual(CommandIntent.FOCUS, CommandProcessor.parse("What should I work on now?", now).intent, "focus intent")
        assertEqual(CommandIntent.BRIEFING, CommandProcessor.parse("Give me a briefing", now).intent, "briefing intent")
        assertEqual("Evening", CommandProcessor.parse("evening review", now).briefingKind, "evening review kind")
        assertEqual("Weekly", CommandProcessor.parse("weekly review", now).briefingKind, "weekly review kind")
        assertEqual(CommandIntent.RECALL, CommandProcessor.parse("what do you remember about deep work?", now).intent, "recall intent")
        assertEqual(CommandIntent.AGENDA, CommandProcessor.parse("what's on my calendar today?", now).intent, "agenda calendar intent")
        assertEqual("week", CommandProcessor.parse("what's due this week?", now).range, "agenda due week")
        assertEqual(CommandIntent.COUNCIL, CommandProcessor.parse("council: should I take on another project?", now).intent, "council intent")

        assertEqual(0, CommandProcessor.findOpenTaskMatches(newState(), "x").size, "empty state no matches")
        val matchState = newState()
        matchState.tasks.add(TaskItem().also { it.title = "Lab report"; it.status = "open" })
        matchState.tasks.add(TaskItem().also { it.title = "Lab report review"; it.status = "open" })
        matchState.tasks.add(TaskItem().also { it.title = "Old lab report"; it.status = "done" })
        val found = CommandProcessor.findOpenTaskMatches(matchState, "lab report")
        assertEqual(2, found.size, "ambiguous task lookup keeps all candidates and excludes completed")
        assertEqual("Lab report", found[0].title, "exact match ranked first")
    }

    @Test
    fun taskFlow() {
        val now = testNow()
        val state = newState()
        val add = runCommand(state, "Add task prepare lab report tomorrow", now)
        assertTrue(add.success, "add task succeeds")
        assertEqual(1, state.tasks.size, "task stored")
        val task = state.tasks[0]
        assertEqual("prepare lab report", task.title, "stored title")
        assertEqual("test", task.source, "stored source")
        assertEqual(now, task.updatedAt, "stored updatedAt")

        val complete = runCommand(state, "complete lab report", now + 1000)
        assertTrue(complete.needsConfirmation, "complete asks confirmation")
        assertEqual(task.id, complete.pending!!.targetId, "confirmation targets task")
        val cancel = CommandProcessor.confirm(state, complete.pending, false, now + 1000, "test")
        assertTrue(!cancel.success && task.isOpen, "cancelling confirm changes nothing")
        val confirmed = CommandProcessor.confirm(state, complete.pending, true, now + 2000, "test")
        assertTrue(confirmed.success && task.isCompleted, "confirmed complete marks done")
        assertEqual(now + 2000, task.completedAt, "completedAt set")

        // Recurring task completion creates the next occurrence.
        val recAdd = runCommand(state, "add task weekly review every Friday 4pm", now)
        assertTrue(recAdd.success, "recurring add")
        val recurring = state.tasks.first { it.title == "weekly review" }
        assertEqual("weekly:FRI", recurring.recurrence, "recurring stored rule")
        val recComplete = runConfirmed(state, "complete weekly review", now)
        assertTrue(recComplete.success && recComplete.message.contains("Next occurrence"), "recurring completion schedules next")
        val nextOccurrence = state.tasks.firstOrNull { it.title == "weekly review" && it.isOpen }
        assertTrue(nextOccurrence != null, "next recurrence exists")
        assertEqual(local(2027, 1, 8, 16, 0), nextOccurrence!!.dueAt, "next occurrence advanced 7 days")
        assertEqual(1, state.tasks.count { it.title == "weekly review" && it.isCompleted }, "old occurrence kept as history")

        // Disambiguation and reschedule.
        val ambiguous = newState()
        runCommand(ambiguous, "add task Lab report tomorrow", now)
        runCommand(ambiguous, "add task Lab report review tomorrow", now)
        val choice = runCommand(ambiguous, "complete lab report", now)
        assertTrue(choice.needsChoice, "ambiguous complete asks which task")
        assertEqual(2, choice.candidates.size, "two candidates")
        assertEqual("Lab report", choice.candidates[0].title, "exact candidate first")
        val afterChoice = CommandProcessor.choose(ambiguous, choice.pending, choice.candidates[1].entityType, choice.candidates[1].id, now, "test")
        assertTrue(afterChoice.needsConfirmation, "choice then confirmation")
        assertEqual("Lab report review", afterChoice.pending!!.targetTitle, "chosen target retained")
        val doneChoice = CommandProcessor.confirm(ambiguous, afterChoice.pending, true, now, "test")
        assertTrue(doneChoice.success, "chosen task completed")
        assertTrue(ambiguous.tasks.first { it.title == "Lab report" }.isOpen, "other task untouched")
        assertTrue(ambiguous.tasks.first { it.title == "Lab report review" }.isCompleted, "chosen task done")

        val move = runCommand(ambiguous, "move lab report to Friday 3pm", now)
        assertTrue(move.needsConfirmation, "reschedule asks confirmation")
        val moved = CommandProcessor.confirm(ambiguous, move.pending, true, now, "test")
        val movedTask = ambiguous.tasks.first { it.title == "Lab report" }
        assertTrue(moved.success && movedTask.dueAt == local(2027, 1, 1, 15, 0), "rescheduled to Friday 15:00")
        assertEqual(1, movedTask.rescheduleCount, "reschedule count incremented")
        assertEqual(0L, movedTask.reminderSentAt, "reschedule resets reminder")

        val priority = runCommand(ambiguous, "make lab report high priority", now)
        assertTrue(priority.success && movedTask.importance == 4, "priority applied")
        val estimate = runCommand(ambiguous, "lab report will take 90 minutes", now)
        assertTrue(estimate.success && movedTask.estimateMinutes == 90, "estimate applied")
        val progress = runCommand(ambiguous, "worked on lab report for 45 minutes", now + 5000)
        assertTrue(progress.success, "progress logged")
        assertEqual(1, ambiguous.workLogs.size, "work log added")
        assertEqual(45, ambiguous.workLogs[0].minutes, "work log minutes")
        assertEqual("task", ambiguous.workLogs[0].entityType, "work log entity type")
        assertEqual(movedTask.id, ambiguous.workLogs[0].entityId, "work log entity id")
        assertEqual(now + 5000, movedTask.lastWorkedAt, "task lastWorkedAt updated")

        val delete = runCommand(ambiguous, "delete task lab report", now)
        assertTrue(delete.needsConfirmation, "delete asks confirmation")
        val deleted = CommandProcessor.confirm(ambiguous, delete.pending, true, now, "test")
        assertTrue(deleted.success && movedTask.deleted, "task deleted with tombstone")

        // Logging on a project.
        val projectState = newState()
        runCommand(projectState, "add task Draft introduction tomorrow in project Thesis", now)
        val projectLog = runCommand(projectState, "log 90 minutes on project Thesis", now)
        assertTrue(projectLog.success, "project progress logged")
        assertEqual("project", projectState.workLogs[0].entityType, "project work log entity type")
        assertEqual(90, projectState.workLogs[0].minutes, "project work log minutes")

        val list = runCommand(ambiguous, "list tasks", now)
        assertTrue(list.success, "list tasks")
    }

    @Test
    fun projectGoalEventFlow() {
        val now = testNow()
        val state = newState()
        val projectCmd = CommandProcessor.parse("add project Thesis due 2027-03-30 important", now)
        assertEqual(CommandIntent.CREATE_PROJECT, projectCmd.intent, "project intent")
        assertEqual("Thesis", projectCmd.title, "project title")
        assertEqual(4, projectCmd.importance, "project importance")
        assertEqual(TimeUtil.dateOnly(local(2027, 3, 30)), TimeUtil.dateOnly(projectCmd.dueAt), "project deadline")
        val projectAdded = CommandProcessor.execute(state, projectCmd, now, "test")
        assertTrue(projectAdded.success && state.projects.size == 1, "project added")
        val duplicate = runCommand(state, "add project Thesis tomorrow", now)
        assertTrue(!duplicate.success, "duplicate project rejected")

        val goalAdded = runCommand(state, "add goal Finish degree by 2027-06-30", now)
        assertTrue(goalAdded.success && state.goals.size == 1, "goal added")
        assertEqual(TimeUtil.dateOnly(local(2027, 6, 30)), TimeUtil.dateOnly(state.goals[0].targetDate), "goal target date")

        val eventAdded = runCommand(state, "add event Dentist tomorrow 3pm to 4pm", now)
        assertTrue(eventAdded.success && state.events.size == 1, "event added")
        val appointment = state.events[0]
        assertEqual("Dentist", appointment.title, "event title")
        assertEqual(local(2027, 1, 1, 15, 0), appointment.startAt, "event start")
        assertEqual(local(2027, 1, 1, 16, 0), appointment.endAt, "event end")
        assertTrue(!appointment.allDay && appointment.busy, "timed event is busy")

        val allDay = runCommand(state, "add event Conference on 2027-02-01", now)
        assertTrue(allDay.success, "all-day event added")
        val conference = state.events.last()
        assertTrue(conference.allDay && !conference.busy, "all-day event not busy")
        assertEqual(local(2027, 2, 1, 0, 0), conference.startAt, "all-day start")
        assertEqual(local(2027, 2, 2, 0, 0), conference.endAt, "all-day end")

        val withDuration = runCommand(state, "add event Lab meeting tomorrow for 90 minutes", now)
        assertTrue(withDuration.success, "event with duration added")
        val meeting = state.events.last()
        assertEqual(local(2027, 1, 1, 9, 0), meeting.startAt, "timed-by-duration start")
        assertEqual(local(2027, 1, 1, 10, 30), meeting.endAt, "timed-by-duration end")

        val completeProject = runCommand(state, "complete project Thesis", now)
        assertTrue(completeProject.needsConfirmation, "complete project asks confirmation")
        val confirmed = CommandProcessor.confirm(state, completeProject.pending, true, now, "test")
        assertTrue(confirmed.success && state.projects[0].status == "done", "project completed")

        runCommand(state, "add task Draft chapter", now)
        val link = runCommand(state, "add task Run experiment tomorrow in project Thesis", now)
        assertTrue(link.success, "task in existing/inactive project still links")
        val linked = state.tasks.last()
        assertEqual(state.projects[0].id, linked.projectId, "existing project linked")

        val newProject = runCommand(state, "add task Literature search in project NewProject", now)
        assertTrue(newProject.success && state.projects.any { it.title == "NewProject" && it.isActive }, "project auto-created from task command")
    }

    @Test
    fun memoryFlow() {
        val now = testNow()
        val state = newState()
        val parsed = CommandProcessor.parse("remember that I prefer deep work in the morning", now)
        assertEqual(CommandIntent.REMEMBER, parsed.intent, "remember intent")
        assertEqual("preference", parsed.memoryCategory, "memory category")
        assertEqual(4, parsed.importance, "memory importance")
        assertTrue(parsed.title.startsWith("Prefer deep work"), "memory title derived: " + parsed.title)
        val added = CommandProcessor.execute(state, parsed, now, "test")
        assertTrue(added.success && state.memories.size == 1, "memory added")
        val duplicate = runCommand(state, "remember that I prefer deep work in the morning", now)
        assertTrue(duplicate.success && state.memories.size == 1, "duplicate memory not repeated")

        runCommand(state, "remember that my supervisor prefers written updates", now)
        assertEqual(2, state.memories.size, "second memory added")
        val recall = runCommand(state, "what do you remember about deep work?", now)
        assertTrue(recall.success && recall.message.contains("deep work in the morning") && !recall.message.contains("supervisor"), "recall filters by query")
        val recallAll = runCommand(state, "what are my memories", now)
        assertTrue(recallAll.message.contains("deep work") && recallAll.message.contains("supervisor"), "recall all")
        val recallNone = runCommand(state, "what do you remember about scuba diving?", now)
        assertTrue(recallNone.message.contains("don't have"), "recall miss")

        val forget = runCommand(state, "forget deep work", now)
        assertTrue(forget.needsConfirmation && forget.pending!!.targetType == "memory", "forget memory asks confirmation")
        val forgotten = CommandProcessor.confirm(state, forget.pending, true, now, "test")
        assertTrue(forgotten.success && state.memories.first { it.title.startsWith("Prefer") }.deleted, "memory tombstoned")
        val recallAfter = runCommand(state, "what do you remember about deep work?", now)
        assertTrue(recallAfter.message.contains("don't have"), "forgotten memory not recalled")

        val forgetMissing = runCommand(state, "forget nonexistent thing", now)
        assertTrue(!forgetMissing.success && !forgetMissing.needsConfirmation, "forget missing fails cleanly")
    }

    @Test
    fun markdownImport() {
        val now = testNow()
        val markdown = "# Machine Learning Roadmap\n\n" +
            "Intro text that is not a task.\n\n" +
            "## Week 1: Foundations\n" +
            "- [ ] Linear algebra review (90 min) due 2027-01-10\n" +
            "- [x] Install Python environment (20m)\n" +
            "- [ ] Watch lecture 1 - 45 minutes due Friday !high\n" +
            "1. Read chapter 1 (high priority) by 2027-01-05\n" +
            "2. [ ] Nested checkbox bullet (30 min)\n\n" +
            "## Phase 2: Modelling\n" +
            "### Week 2: Training\n" +
            "* Train baseline model [2h] due tomorrow\n"
        val result = ImportParser.parse(markdown, now)
        assertEqual("Machine Learning Roadmap", result.projectTitle, "import project title")
        assertEqual(6, result.tasks.size, "import task count")
        val first = result.tasks[0]
        assertEqual("Linear algebra review", first.title, "import first title")
        assertEqual(90, first.estimateMinutes, "import first estimate")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 10)), TimeUtil.dateOnly(first.dueAt), "import first due")
        assertTrue(first.notes.contains("Week 1: Foundations"), "import section note")
        assertTrue(result.tasks[1].completed, "checked item marked completed")
        assertEqual(20, result.tasks[1].estimateMinutes, "checked item estimate")
        assertEqual("Watch lecture 1", result.tasks[2].title, "dash duration stripped")
        assertEqual(45, result.tasks[2].estimateMinutes, "dash duration value")
        assertEqual(4, result.tasks[2].importance, "bang priority parsed")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 1)), TimeUtil.dateOnly(result.tasks[2].dueAt), "due Friday in title stripped")
        assertEqual("Read chapter 1", result.tasks[3].title, "numbered item title")
        assertEqual(4, result.tasks[3].importance, "paren priority parsed")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 5)), TimeUtil.dateOnly(result.tasks[3].dueAt), "by date parsed")
        assertEqual("Nested checkbox bullet", result.tasks[4].title, "numbered checkbox item parsed")
        assertEqual(30, result.tasks[4].estimateMinutes, "numbered checkbox estimate parsed")
        assertTrue(result.tasks[4].notes.contains("Week 1: Foundations"), "numbered checkbox keeps section note")
        assertEqual("Train baseline model", result.tasks[5].title, "second section title")
        assertEqual(120, result.tasks[5].estimateMinutes, "bracket hours parsed")
        assertEqual(TimeUtil.dateOnly(local(2027, 1, 1)), TimeUtil.dateOnly(result.tasks[5].dueAt), "due tomorrow parsed")
        assertTrue(result.tasks[5].notes.contains("Week 2: Training"), "latest section note")

        val state = newState()
        val applied = ImportParser.apply(state, result, now, "import")
        assertTrue(applied.createdProject && applied.tasksAdded == 6 && applied.completedTasks == 1, "import applied")
        assertEqual(1, state.projects.size, "import creates one project")
        assertEqual(6, state.tasks.count { it.projectId == applied.projectId }, "import tasks linked")
        assertEqual(1, state.tasks.count { it.isCompleted }, "import completed task status count")
        val second = ImportParser.apply(state, ImportParser.parse(markdown, now), now, "import")
        assertEqual(6, second.skippedDuplicates, "re-import skips duplicates")
        assertTrue(!second.createdProject, "re-import reuses project")

        val empty = ImportParser.parse("Just some prose\nwith no lists.", now)
        assertEqual(0, empty.tasks.size, "prose yields no tasks")
        assertTrue(empty.warnings.isNotEmpty(), "empty import warning")
    }

    @Test
    fun councilDecisions() {
        val now = testNow()
        val overloaded = newState()
        overloaded.tasks.add(TaskItem().also {
            it.title = "Big deadline"; it.status = "open"; it.dueAt = now + 4 * 3600000L
            it.estimateMinutes = 600; it.importance = 5; it.createdAt = now - 3 * DAY; it.updatedAt = now
        })
        val record = CouncilEngine.decide(overloaded, "Should I join another project or focus on my thesis?", now, null, false)
        assertEqual(6, record.perspectives.size, "six council voices")
        assertTrue(record.verdict.startsWith(CouncilEngine.REDUCE) || record.verdict.startsWith(CouncilEngine.DECLINE), "overloaded council recommends reduce/decline: " + record.verdict)
        assertTrue(record.context.contains("Capacity next 7 days"), "council context includes capacity")
        assertEqual(1, overloaded.decisions.size, "decision stored")
        val formatted = CouncilEngine.formatDecision(record)
        assertTrue(formatted.contains("Council verdict") && formatted.contains("Contrarian") && formatted.contains("Chairman"), "council formatted output")

        val light = newState()
        val easy = CouncilEngine.decide(light, "Should I try a one session workshop?", now, null, false)
        assertTrue(easy.verdict.startsWith(CouncilEngine.PROCEED), "light reversible trial proceeds: " + easy.verdict)
    }

    @Test
    fun briefings() {
        val now = testNow()
        val state = newState()
        state.settings.userName = "Sam"
        runCommand(state, "add event Lab meeting tomorrow 10am to 11am", now)
        runCommand(state, "add task Submit report tomorrow at 5pm", now)
        runCommand(state, "add task Overdue essay yesterday", now)
        runCommand(state, "worked on Submit report for 30 minutes", now)

        val morning = BriefingEngine.generate(state, now, BriefingKind.MORNING)
        assertTrue(morning.title == "Morning briefing" && morning.text.contains("Sam") && morning.text.contains("Submit report"), "morning briefing content")
        assertTrue(morning.spoken.length > 50 && !morning.spoken.contains("\u2022"), "morning briefing speech cleans bullets")
        val evening = BriefingEngine.generate(state, now + 11L * 3600000L, BriefingKind.EVENING)
        assertTrue(evening.title == "Evening review" && evening.text.contains("evening review") && evening.text.contains("Submit report"), "evening briefing content")
        val weekly = BriefingEngine.generate(state, now, BriefingKind.WEEKLY)
        assertTrue(weekly.text.contains("Weekly review") && weekly.text.contains("Next 7 days"), "weekly briefing content")
        assertTrue(BriefingEngine.generate(state, now, BriefingKind.MORNING).text.contains("overdue"), "morning briefing mentions overdue")

        val device = DeviceSettings()
        assertTrue(BriefingEngine.dueScheduledBriefing(state, device, now) == null, "no scheduled briefing by default")
        state.settings.morningBriefingEnabled = true
        state.settings.morningBriefingMinute = 8 * 60
        val due = BriefingEngine.dueScheduledBriefing(state, device, now)
        assertTrue(due == BriefingKind.MORNING, "morning briefing due after scheduled time")
        BriefingEngine.markDelivered(device, BriefingKind.MORNING, now)
        assertTrue(BriefingEngine.dueScheduledBriefing(state, device, now) == null, "delivered briefing not repeated same day")
        assertTrue(BriefingEngine.dueScheduledBriefing(state, device, now + 86400000L - 3L * 3600000L) == null, "next day delivered? should be due only at time")
        val nextDay = BriefingEngine.dueScheduledBriefing(state, device, now + 86400000L)
        assertTrue(nextDay == BriefingKind.MORNING, "briefing due again next day")
    }
}
