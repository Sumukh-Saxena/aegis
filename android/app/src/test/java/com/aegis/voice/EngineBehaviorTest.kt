package com.aegis.voice

import org.junit.Test
import com.aegis.voice.TestSupport.DAY
import com.aegis.voice.TestSupport.assertEqual
import com.aegis.voice.TestSupport.assertTrue
import com.aegis.voice.TestSupport.local
import com.aegis.voice.TestSupport.makeTask
import com.aegis.voice.TestSupport.newState
import com.aegis.voice.TestSupport.runCommand
import com.aegis.voice.TestSupport.testNow
import java.time.LocalDate

/** Mirrors RunEngineTests / RunBehaviorTests from windows/tests/EngineSyncTests.cs. */
class EngineBehaviorTest {

    @Test
    fun priorityEngine() {
        val now = testNow()
        val state = newState()
        val soon = makeTask("Report", 3, now + 12 * 3600000L, now, 0)
        state.tasks.add(soon)
        val breakdown = PriorityEngine.explain(state, soon, now)
        assertEqual(71.0, breakdown.score, "priority: importance 3 due within 24h")
        assertEqual("High", breakdown.label, "priority label high")
        assertTrue(breakdown.reasons.any { it.contains("due within 24 hours") }, "priority reason: due soon")
        assertTrue(breakdown.reasons.any { it.contains("importance 3/5") }, "priority reason: importance")

        val critical = makeTask("Critical", 5, now - 2 * DAY, now, 0)
        state.tasks.add(critical)
        val criticalBreakdown = PriorityEngine.explain(state, critical, now)
        assertEqual(113.0, criticalBreakdown.score, "priority: overdue importance 5 score")
        assertEqual("Critical", criticalBreakdown.label, "priority label critical")
        assertTrue(criticalBreakdown.reasons.any { it.contains("overdue by 2 day") }, "priority reason: overdue days")

        val done = makeTask("Finished", 5, 0, now, 0)
        done.status = "done"
        assertEqual("Done", PriorityEngine.explain(state, done, now).label, "closed task label")

        val linked = newState()
        val goal = GoalItem().also { it.title = "Graduate"; it.importance = 4 }
        linked.goals.add(goal)
        val project = ProjectItem().also {
            it.title = "Thesis"; it.importance = 5; it.deadline = now + 3 * DAY; it.goalId = goal.id
        }
        linked.projects.add(project)
        val small = makeTask("Quick errand", 1, 0, now, 10)
        small.projectId = project.id
        small.tags.add("urgent")
        linked.tasks.add(small)
        val linkedBreakdown = PriorityEngine.explain(linked, small, now)
        // 12 (importance 1) + 15 (project 5) + 4 (deadline near) + 8 (goal 4) + 2 (quick win) + 10 (urgent tag)
        assertEqual(51.0, linkedBreakdown.score, "priority: project, goal, quick win and urgent modifiers")
        assertEqual("Medium", linkedBreakdown.label, "priority label medium")
        assertTrue(linkedBreakdown.reasons.any { it.contains("project 'Thesis'") }, "priority reason: project")
        assertTrue(linkedBreakdown.reasons.any { it.contains("goal 'Graduate'") }, "priority reason: goal")
        assertTrue(linkedBreakdown.reasons.any { it.contains("quick win") }, "priority reason: quick win")
        assertTrue(linkedBreakdown.reasons.any { it.contains("urgent") }, "priority reason: urgent tag")
        assertEqual(51.0, PriorityEngine.score(linked, small, now), "priority Score shortcut")
    }

    @Test
    fun capacityAvailability() {
        val now = testNow()
        val state = newState()
        val thursday = CapacityEngine.getDayAvailability(state, LocalDate.of(2026, 12, 31), now)
        assertTrue(thursday.workingDay, "availability: Thursday is a working day")
        assertEqual(240, thursday.capacityMinutes, "availability: daily capacity")
        assertEqual(240, thursday.availableMinutes, "availability: capacity caps free time")
        assertEqual(1, thursday.freeIntervals.size, "availability: one free interval")
        assertEqual(600, thursday.freeIntervals[0].start, "availability: today starts at current time rounded up")
        assertEqual(1020, thursday.freeIntervals[0].end, "availability: window ends at 17:00")

        state.settings.dailyCapacityMinutes = 600
        val lecture = CalendarEvent().also {
            it.title = "Lecture"; it.startAt = local(2026, 12, 31, 11, 0); it.endAt = local(2026, 12, 31, 12, 0); it.busy = true
        }
        state.events.add(lecture)
        val allDay = CalendarEvent().also {
            it.title = "Conference"; it.allDay = true; it.busy = false
            it.startAt = local(2026, 12, 31, 0, 0); it.endAt = local(2027, 1, 1, 0, 0)
        }
        state.events.add(allDay)
        val withEvent = CapacityEngine.getDayAvailability(state, LocalDate.of(2026, 12, 31), now)
        assertEqual(360, withEvent.availableMinutes, "availability: busy event reduces free time")
        assertEqual(60, withEvent.eventMinutes, "availability: event minutes")
        assertEqual(2, withEvent.freeIntervals.size, "availability: event splits free time")
        assertEqual(660, withEvent.freeIntervals[0].end, "availability: first free interval ends at event start")
        assertEqual(720, withEvent.freeIntervals[1].start, "availability: second free interval starts at event end")
        assertEqual(2, withEvent.eventSummaries.size, "availability: all-day event summarized")
        assertTrue(withEvent.eventSummaries.any { it.contains("Conference (all day)") }, "availability: all-day summary text")

        state.settings.bufferMinutes = 10
        val withBuffer = CapacityEngine.getDayAvailability(state, LocalDate.of(2026, 12, 31), now)
        assertEqual(350, withBuffer.availableMinutes, "availability: buffer minutes reserved")

        val saturday = CapacityEngine.getDayAvailability(state, LocalDate.of(2027, 1, 2), now)
        assertTrue(!saturday.workingDay, "availability: Saturday is a non-working day")
        assertEqual(60, saturday.capacityMinutes, "availability: weekend capacity")
        assertEqual(50, saturday.availableMinutes, "availability: weekend capacity minus buffer")
        assertEqual(540, saturday.freeIntervals[0].start, "availability: future day uses full window start")

        val yesterday = CapacityEngine.getDayAvailability(state, LocalDate.of(2026, 12, 30), now)
        assertEqual(0, yesterday.availableMinutes, "availability: past day has no capacity")
        assertEqual(0, yesterday.freeIntervals.size, "availability: past day has no free intervals")
    }

    @Test
    fun capacityPlanning() {
        val now = testNow()
        val planState = newState()
        val bigTask = makeTask("A", 5, local(2027, 1, 1, 17, 0), now, 300)
        val laterTask = makeTask("C", 3, local(2027, 1, 2, 12, 0), now, 200)
        val noDeadline = makeTask("B", 3, 0, now, 100)
        planState.tasks.add(noDeadline)
        planState.tasks.add(laterTask)
        planState.tasks.add(bigTask)

        val twoDays = CapacityEngine.buildPlan(planState, now, 2)
        assertEqual(2, twoDays.days.size, "plan: two days")
        assertEqual(480, twoDays.totalAvailableMinutes, "plan: total available")
        assertEqual(300, twoDays.totalDueMinutes, "plan: total work due inside horizon")
        val firstDay = twoDays.days[0]
        assertEqual("2026-12-31", firstDay.dateKey, "plan: first day key")
        assertEqual(240, firstDay.plannedMinutes, "plan: first day fully allocated")
        assertEqual(1.0, firstDay.loadRatio, "plan: first day load ratio")
        assertEqual(1, firstDay.items.size, "plan: first day single block")
        assertEqual(bigTask.id, firstDay.items[0].taskId, "plan: earliest deadline first")
        assertEqual(600, firstDay.items[0].startMinute, "plan: first block starts now")
        assertEqual(840, firstDay.items[0].endMinute, "plan: first block ends after 240 minutes")
        assertEqual(240, firstDay.items[0].minutes, "plan: first block minutes")
        assertEqual("Critical", firstDay.items[0].priorityLabel, "plan: block carries priority label")

        val secondDay = twoDays.days[1]
        assertEqual(240, secondDay.plannedMinutes, "plan: second day fully allocated")
        assertEqual(2, secondDay.items.size, "plan: second day two blocks")
        assertEqual(bigTask.id, secondDay.items[0].taskId, "plan: task split across days (rest first)")
        assertEqual(60, secondDay.items[0].minutes, "plan: remaining minutes of split task")
        assertEqual(540, secondDay.items[0].startMinute, "plan: second day starts at window start")
        assertEqual(laterTask.id, secondDay.items[1].taskId, "plan: next deadline after earlier deadline")
        assertEqual(180, secondDay.items[1].minutes, "plan: next task partially scheduled")
        assertEqual(600, secondDay.items[1].startMinute, "plan: next block is contiguous")

        assertEqual(2, twoDays.unscheduled.size, "plan: two unscheduled tasks")
        val unscheduledLater = twoDays.unscheduled.first { it.taskId == laterTask.id }
        assertEqual(20, unscheduledLater.remainingMinutes, "plan: unscheduled remaining minutes")
        assertTrue(!unscheduledLater.deadlineAtRisk, "plan: beyond horizon is not flagged at risk")
        assertTrue(unscheduledLater.reason.contains("beyond the 2-day planning horizon"), "plan: beyond-horizon reason")
        val unscheduledNone = twoDays.unscheduled.first { it.taskId == noDeadline.id }
        assertTrue(unscheduledNone.reason.contains("More open work than fits"), "plan: no-deadline unscheduled reason")
        assertTrue(!unscheduledNone.deadlineAtRisk, "plan: no-deadline task not flagged at risk")

        val threeDays = CapacityEngine.buildPlan(planState, now, 3)
        assertEqual(540, threeDays.totalAvailableMinutes, "plan: three days includes weekend capacity")
        val thirdDay = threeDays.days[2]
        assertEqual(60, thirdDay.availableMinutes, "plan: Saturday capacity")
        assertEqual(60, thirdDay.plannedMinutes, "plan: Saturday fully planned")
        assertEqual(laterTask.id, thirdDay.items[0].taskId, "plan: Saturday schedules remaining deadline work")
        assertEqual(20, thirdDay.items[0].minutes, "plan: Saturday finishes task C")
        assertEqual(noDeadline.id, thirdDay.items[1].taskId, "plan: Saturday schedules flexible work with leftover")
        assertEqual(40, thirdDay.items[1].minutes, "plan: Saturday gives leftover capacity")
        assertEqual(560, thirdDay.items[1].startMinute, "plan: flexible block follows deadline block")
        assertEqual(1, threeDays.unscheduled.size, "plan: one task remains unscheduled")
        assertEqual(60, threeDays.unscheduled[0].remainingMinutes, "plan: remaining flexible minutes unscheduled")

        val cappedState = newState()
        val midday = makeTask("Midday", 4, local(2026, 12, 31, 11, 0), now, 120)
        cappedState.tasks.add(midday)
        val capped = CapacityEngine.buildPlan(cappedState, now, 1)
        assertEqual(60, capped.days[0].plannedMinutes, "plan: deadline time caps same-day scheduling")
        assertEqual(660, capped.days[0].items[0].endMinute, "plan: block ends at deadline minute")
        assertEqual(1, capped.unscheduled.size, "plan: work beyond deadline time is unscheduled")
        assertEqual(60, capped.unscheduled[0].remainingMinutes, "plan: capped remaining minutes")
        assertTrue(capped.unscheduled[0].deadlineAtRisk, "plan: deadline-at-risk flag")
        assertTrue(capped.unscheduled[0].reason.contains("Not enough free capacity before its deadline"), "plan: deadline-at-risk reason")
    }

    @Test
    fun overdueTasksArePlannedAsDueToday() {
        val now = testNow()
        val state = newState()
        val overdue = makeTask("Overdue essay", 4, now - 2 * DAY, now - 4 * DAY, 90)
        state.tasks.add(overdue)
        val plan = CapacityEngine.buildPlan(state, now, 1)
        assertEqual(90, plan.days[0].plannedMinutes, "overdue task is planned today")
        assertEqual(1, plan.days[0].items.size, "overdue task produces a plan block")
        assertEqual(overdue.id, plan.days[0].items[0].taskId, "overdue task scheduled")
        assertEqual(0, plan.unscheduled.size, "overdue task is not left unscheduled")
        assertEqual(90, plan.totalDueMinutes, "overdue work counts as due inside the horizon")
    }

    @Test
    fun overcommitmentAndRisk() {
        val now = testNow()
        val fridayFive = local(2027, 1, 1, 17, 0)

        val overState = newState()
        overState.tasks.add(makeTask("X", 5, fridayFive, now, 700))
        overState.tasks.add(makeTask("Y", 3, fridayFive, now, 200))
        val overWarnings = CapacityEngine.detectOvercommitment(overState, now, 7)
        assertEqual(1, overWarnings.size, "overcommit: one warning")
        assertEqual("overcommit", overWarnings[0].kind, "overcommit: kind")
        assertEqual(2, overWarnings[0].severity, "overcommit: severity from worst ratio")
        assertTrue(overWarnings[0].detail.contains("900 minutes"), "overcommit: detail demand")
        assertTrue(overWarnings[0].detail.contains("480 minutes"), "overcommit: detail capacity")
        assertTrue(overWarnings[0].detail.contains("188%"), "overcommit: detail ratio percent")
        assertTrue(overWarnings[0].detail.contains("4 of the next 7 days are over capacity"), "overcommit: overloaded day count")

        val lightState = newState()
        lightState.tasks.add(makeTask("Small", 3, fridayFive, now, 60))
        assertEqual(0, CapacityEngine.detectOvercommitment(lightState, now, 7).size, "overcommit: light load has no warning")

        // ---------- Risk detection ----------
        val riskState = newState()
        val overdueTwo = makeTask("Overdue two days", 3, now - 2 * DAY, now - 4 * DAY, 30)
        val overdueHigh = makeTask("Urgent overdue", 4, now - 3600000L, now - 4 * DAY, 30)
        riskState.tasks.add(overdueTwo)
        riskState.tasks.add(overdueHigh)
        val overdueWarnings = RiskEngine.detectOverdue(riskState, now)
        assertEqual(2, overdueWarnings.size, "risk: two overdue warnings")
        assertEqual(2, overdueWarnings.first { it.targetId == overdueTwo.id }.severity, "risk: overdue severity 2")
        assertEqual(3, overdueWarnings.first { it.targetId == overdueHigh.id }.severity, "risk: overdue importance 4 severity 3")
        assertTrue(overdueWarnings.first { it.targetId == overdueTwo.id }.detail.contains("2 day(s) ago"), "risk: overdue detail days")
        assertTrue(overdueWarnings.first { it.targetId == overdueHigh.id }.detail.contains("earlier today"), "risk: overdue earlier today")

        val neglectState = newState()
        val neglected = ProjectItem().also {
            it.title = "Side project"; it.importance = 3; it.createdAt = now - 10 * DAY; it.updatedAt = now - 10 * DAY
        }
        neglectState.projects.add(neglected)
        val neglectedGoal = GoalItem().also {
            it.title = "Learn piano"; it.importance = 3; it.createdAt = now - 20 * DAY; it.updatedAt = now - 20 * DAY
        }
        neglectState.goals.add(neglectedGoal)
        val stale = makeTask("Someday task", 3, 0, now - 15 * DAY, 0)
        neglectState.tasks.add(stale)
        val neglectWarnings = RiskEngine.detectNeglect(neglectState, now)
        assertEqual(3, neglectWarnings.size, "risk: neglect warnings for project, goal and stale task")
        val projectWarning = neglectWarnings.first { it.targetId == neglected.id }
        assertEqual("neglect", projectWarning.kind, "risk: project neglect kind")
        assertEqual(2, projectWarning.severity, "risk: project neglect severity 2")
        assertTrue(projectWarning.detail.contains("Side project") && projectWarning.detail.contains("10 days"), "risk: project neglect detail")
        val goalWarning = neglectWarnings.first { it.targetId == neglectedGoal.id }
        assertEqual("neglect", goalWarning.kind, "risk: goal neglect kind")
        assertEqual(2, goalWarning.severity, "risk: goal neglect severity")
        val staleWarning = neglectWarnings.first { it.targetId == stale.id }
        assertEqual("stale", staleWarning.kind, "risk: stale task kind")
        assertEqual(1, staleWarning.severity, "risk: stale task severity 1")

        val fresh = WorkLog().also {
            it.entityType = "project"; it.entityId = neglected.id; it.minutes = 30; it.at = now - DAY; it.createdAt = now - DAY
        }
        neglectState.workLogs.add(fresh)
        assertTrue(RiskEngine.detectNeglect(neglectState, now).none { it.targetId == neglected.id }, "risk: recent work log clears project neglect")

        // A work log on a task linked to the project also clears neglect.
        val taskLogState = newState()
        val linkedProject = ProjectItem().also {
            it.title = "Linked"; it.importance = 3; it.createdAt = now - 12 * DAY; it.updatedAt = now - 12 * DAY
        }
        taskLogState.projects.add(linkedProject)
        val linkedTask = makeTask("Linked task", 3, 0, now - 12 * DAY, 30)
        linkedTask.projectId = linkedProject.id
        linkedTask.lastWorkedAt = now - 2 * DAY
        taskLogState.tasks.add(linkedTask)
        assertTrue(RiskEngine.detectNeglect(taskLogState, now).none { it.kind == "neglect" }, "risk: task activity clears project neglect")

        val allState = newState()
        allState.tasks.add(makeTask("Stale low", 3, 0, now - 15 * DAY, 0))
        allState.tasks.add(makeTask("Overdue low", 3, now - DAY, now - 4 * DAY, 30))
        allState.tasks.add(makeTask("Overdue high", 5, now - DAY, now - 4 * DAY, 30))
        val all = RiskEngine.detectAll(allState, now, 7)
        assertEqual(3, all.size, "risk: DetectAll combines sources")
        for (i in 1 until all.size) assertTrue(all[i - 1].severity >= all[i].severity, "risk: DetectAll sorted by severity")
    }

    @Test
    fun focusSuggestion() {
        val now = testNow()
        val emptyFocus = newState()
        val none = FocusEngine.suggest(emptyFocus, now)
        assertTrue(!none.hasSuggestion, "focus: no suggestion on empty state")
        assertTrue(none.message.contains("Nothing urgent"), "focus: empty message")

        val focusState = newState()
        runCommand(focusState, "add task Big report yesterday high priority", now)
        runCommand(focusState, "add task Small admin tomorrow", now)
        val suggestion = FocusEngine.suggest(focusState, now)
        assertTrue(suggestion.hasSuggestion, "focus: suggestion available")
        assertEqual("Big report", suggestion.task!!.title, "focus: overdue high priority task chosen")
        assertTrue(suggestion.message.contains("Start with 'Big report'"), "focus: message names task")
        assertTrue(!suggestion.message.contains("Project"), "focus: message omits empty project")
        assertTrue(suggestion.alternatives.size == 1 && suggestion.alternatives[0].title == "Small admin", "focus: alternatives listed")
        assertTrue(suggestion.shortMessage.contains("Big report"), "focus: short message")
    }

    @Test
    fun behaviouralInsights() {
        val now = testNow()
        assertEqual(0, BehaviorEngine.analyze(newState(), now).size, "behavior: empty state has no insights")

        // ---------- Concentration ----------
        val concentration = newState()
        val thesis = ProjectItem().also { it.title = "Thesis"; it.status = "active"; it.importance = 3; it.createdAt = now - 20 * DAY; it.updatedAt = now - 20 * DAY }
        val course = ProjectItem().also { it.title = "Course"; it.status = "active"; it.importance = 3; it.createdAt = now - 20 * DAY; it.updatedAt = now - 20 * DAY }
        concentration.projects.add(thesis)
        concentration.projects.add(course)
        val courseTask = makeTask("Course chapter", 3, 0, now - 2 * DAY, 30)
        courseTask.projectId = course.id
        concentration.tasks.add(courseTask)
        concentration.workLogs.add(WorkLog().also { it.entityType = "project"; it.entityId = thesis.id; it.minutes = 200; it.at = now - DAY; it.createdAt = now - DAY })
        concentration.workLogs.add(WorkLog().also { it.entityType = "project"; it.entityId = course.id; it.minutes = 40; it.at = now - DAY; it.createdAt = now - DAY })
        val byProject = BehaviorEngine.workMinutesByProject(concentration, now - 14 * DAY, now)
        assertEqual(200, byProject[thesis.id], "behavior: work minutes by project top")
        assertEqual(40, byProject[course.id], "behavior: work minutes by project other")
        val concentrationInsights = BehaviorEngine.analyze(concentration, now)
        val concentrated = concentrationInsights.firstOrNull { it.id == "project-concentration" }
        assertTrue(concentrated != null, "behavior: concentration insight present")
        assertEqual("concentration", concentrated!!.category, "behavior: concentration category")
        assertEqual(3, concentrated.severity, "behavior: concentration severity")
        assertTrue(concentrated.detail.contains("83%") && concentrated.detail.contains("200 of 240 minutes"), "behavior: concentration detail")
        assertTrue(concentrated.detail.contains("Course"), "behavior: concentration names pressured project")
        assertTrue(concentrationInsights.none { it.id == "neglect" }, "behavior: recent logs prevent neglect insight")

        // ---------- Repeated rescheduling ----------
        val rescheduling = newState()
        val essay = makeTask("Essay", 3, 0, now - 3 * DAY, 60)
        essay.rescheduleCount = 2
        rescheduling.tasks.add(essay)
        val rescheduleInsight = BehaviorEngine.analyze(rescheduling, now).firstOrNull { it.id == "repeated-rescheduling" }
        assertTrue(rescheduleInsight != null, "behavior: rescheduling insight present")
        assertEqual(2, rescheduleInsight!!.severity, "behavior: rescheduling severity")
        assertTrue(rescheduleInsight.detail.contains("'Essay' (2)"), "behavior: rescheduling detail")
        assertTrue(rescheduleInsight.recommendation.contains("15-minute first step"), "behavior: rescheduling recommendation")

        // ---------- Avoidance ----------
        val avoidance = newState()
        val importantTask = makeTask("Thesis draft", 5, 0, now - 8 * DAY, 120)
        val lowTask = makeTask("Tidy desk", 1, 0, now - 2 * DAY, 30)
        avoidance.tasks.add(importantTask)
        avoidance.tasks.add(lowTask)
        avoidance.workLogs.add(WorkLog().also { it.entityType = "task"; it.entityId = lowTask.id; it.minutes = 90; it.at = now - DAY; it.createdAt = now - DAY })
        val avoidanceInsight = BehaviorEngine.analyze(avoidance, now).firstOrNull { it.id == "important-work-avoidance" }
        assertTrue(avoidanceInsight != null, "behavior: avoidance insight present")
        assertEqual(2, avoidanceInsight!!.severity, "behavior: avoidance severity")
        assertTrue(avoidanceInsight.detail.contains("Thesis draft") && avoidanceInsight.detail.contains("8 day(s)") && avoidanceInsight.detail.contains("90 minutes"), "behavior: avoidance detail")

        // ---------- Distraction ----------
        val distraction = newState()
        distraction.activities.add(ActivityRecord().also { it.appName = "YouTube"; it.category = "distraction"; it.minutes = 60; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deviceName = "Laptop" })
        distraction.activities.add(ActivityRecord().also { it.appName = "YouTube"; it.category = "distraction"; it.minutes = 40; it.startedAt = now - 2 * DAY; it.updatedAt = now - 2 * DAY; it.deviceName = "Phone" })
        distraction.activities.add(ActivityRecord().also { it.appName = "VS Code"; it.category = "focus"; it.minutes = 100; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deviceName = "Laptop" })
        val distractionInsights = BehaviorEngine.analyze(distraction, now)
        val distractionInsight = distractionInsights.firstOrNull { it.id == "distraction-share" }
        assertTrue(distractionInsight != null, "behavior: distraction insight present")
        assertEqual(3, distractionInsight!!.severity, "behavior: distraction severity")
        assertTrue(distractionInsight.detail.contains("50%") && distractionInsight.detail.contains("100 of 200 minutes"), "behavior: distraction detail")
        assertTrue(distractionInsight.detail.contains("YouTube 100 min"), "behavior: distraction top app")
        assertTrue(distractionInsights.none { it.id == "focus-strength" }, "behavior: no focus strength insight at 50%")

        // ---------- Late-night work ----------
        val lateNight = newState()
        val late1 = local(2026, 12, 28, 23, 0)
        val late2 = local(2026, 12, 30, 0, 30)
        lateNight.workLogs.add(WorkLog().also { it.entityType = "general"; it.minutes = 60; it.at = late1; it.createdAt = late1 })
        lateNight.workLogs.add(WorkLog().also { it.entityType = "general"; it.minutes = 70; it.at = late2; it.createdAt = late2 })
        val lateInsight = BehaviorEngine.analyze(lateNight, now).firstOrNull { it.id == "late-night-load" }
        assertTrue(lateInsight != null, "behavior: late-night insight present")
        assertEqual(2, lateInsight!!.severity, "behavior: late-night severity")
        assertTrue(lateInsight.detail.contains("2 nights") && lateInsight.detail.contains("130 late minutes"), "behavior: late-night detail")

        // ---------- Focus strength ----------
        val focusStrength = newState()
        focusStrength.activities.add(ActivityRecord().also { it.appName = "VS Code"; it.category = "focus"; it.minutes = 140; it.startedAt = now - DAY; it.updatedAt = now - DAY })
        focusStrength.activities.add(ActivityRecord().also { it.appName = "Zoom"; it.category = "neutral"; it.minutes = 40; it.startedAt = now - DAY; it.updatedAt = now - DAY })
        val focusInsight = BehaviorEngine.analyze(focusStrength, now).firstOrNull { it.id == "focus-strength" }
        assertTrue(focusInsight != null, "behavior: focus strength insight present")
        assertEqual("positive", focusInsight!!.category, "behavior: focus strength category")
        assertTrue(focusInsight.detail.contains("78%"), "behavior: focus strength detail")

        // ---------- Backlog growth ----------
        val backlog = newState()
        for (i in 0 until 6) backlog.tasks.add(makeTask("Backlog $i", 3, 0, now - DAY, 30))
        val backlogInsight = BehaviorEngine.analyze(backlog, now).firstOrNull { it.id == "backlog-growth" }
        assertTrue(backlogInsight != null, "behavior: backlog insight present")
        assertEqual(2, backlogInsight!!.severity, "behavior: backlog severity")
        assertTrue(backlogInsight.detail.contains("added 6 tasks and completed 0"), "behavior: backlog detail")

        // ---------- Overcommit and neglect insights ----------
        val over = newState()
        val fridayFive = local(2027, 1, 1, 17, 0)
        over.tasks.add(makeTask("X", 5, fridayFive, now, 700))
        over.tasks.add(makeTask("Y", 3, fridayFive, now, 200))
        val overInsight = BehaviorEngine.analyze(over, now).firstOrNull { it.id == "overcommitment" }
        assertTrue(overInsight != null, "behavior: overcommit insight present")
        assertEqual("overcommit", overInsight!!.category, "behavior: overcommit category")
        assertEqual(2, overInsight.severity, "behavior: overcommit severity")

        val neglectedState = newState()
        neglectedState.projects.add(ProjectItem().also { it.title = "Side project"; it.status = "active"; it.importance = 4; it.createdAt = now - 10 * DAY; it.updatedAt = now - 10 * DAY })
        val neglectInsight = BehaviorEngine.analyze(neglectedState, now).firstOrNull { it.id == "neglect" }
        assertTrue(neglectInsight != null, "behavior: neglect insight present")
        assertTrue(neglectInsight!!.detail.contains("Side project"), "behavior: neglect detail")
    }

    @Test
    fun activityClassifierAndAnalytics() {
        val now = testNow()
        val defaults = SharedSettings.defaultActivityRules()
        assertEqual("distraction", ActivityClassifier.classify("YouTube - Google Chrome", defaults), "activity: default distraction rule")
        assertEqual("focus", ActivityClassifier.classify("Visual Studio Code", defaults), "activity: default focus rule")
        assertEqual("neutral", ActivityClassifier.classify("Zoom Meeting", defaults), "activity: explicit neutral rule")
        assertEqual("neutral", ActivityClassifier.classify("Some Unknown App", defaults), "activity: unmatched app is neutral")
        assertEqual("neutral", ActivityClassifier.classify("", defaults), "activity: empty is neutral")
        val ordered = listOf(ActivityRule("chrome", "focus"), ActivityRule("youtube", "distraction"))
        assertEqual("focus", ActivityClassifier.classify("YouTube on Chrome", ordered), "activity: first matching rule wins")
        assertEqual("neutral", ActivityClassifier.normalizeCategory("whatever"), "activity: unknown category normalized")

        val parsedRules = ActivityClassifier.parseRules("# comment\r\nyoutube = distraction\nslack: focus\ninvalid line\n  code=focus  \nany=weird")
        assertEqual(4, parsedRules.size, "activity: parsed rule count (comments and invalid lines skipped)")
        assertEqual("youtube", parsedRules[0].pattern, "activity: parsed pattern normalized")
        assertEqual("focus", parsedRules[1].category, "activity: colon separator accepted")
        assertEqual("code", parsedRules[2].pattern, "activity: trimmed pattern")
        assertEqual("focus", parsedRules[2].category, "activity: equals separator accepted")
        assertEqual("neutral", parsedRules[3].category, "activity: invalid category normalized to neutral")
        val formattedRules = ActivityClassifier.formatRules(parsedRules)
        assertEqual(4, ActivityClassifier.parseRules(formattedRules).size, "activity: rules format roundtrip")
        assertTrue(defaults.any { it.pattern == "youtube" && it.category == "distraction" }, "activity: default rules include youtube distraction")
        assertTrue(defaults.any { it.pattern == "code" && it.category == "focus" }, "activity: default rules include code focus")

        val activityState = newState()
        activityState.activities.add(ActivityRecord().also { it.appName = "VS Code"; it.category = "focus"; it.minutes = 30; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deviceName = "Laptop" })
        activityState.activities.add(ActivityRecord().also { it.appName = "YouTube"; it.category = "distraction"; it.minutes = 45; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deviceName = "Phone" })
        activityState.activities.add(ActivityRecord().also { it.appName = "Zoom"; it.category = "neutral"; it.minutes = 15; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deviceName = "Laptop" })
        activityState.activities.add(ActivityRecord().also { it.appName = "Old"; it.category = "focus"; it.minutes = 90; it.startedAt = now - 10 * DAY; it.updatedAt = now - 10 * DAY; it.deviceName = "Laptop" })
        activityState.activities.add(ActivityRecord().also { it.appName = "Deleted"; it.category = "focus"; it.minutes = 90; it.startedAt = now - DAY; it.updatedAt = now - DAY; it.deleted = true })
        val summary = ActivityAnalytics.summarize(activityState, now - 2 * DAY, now)
        assertEqual(90, summary.totalMinutes, "activity: summary total in range")
        assertEqual(30, summary.focusMinutes, "activity: summary focus")
        assertEqual(45, summary.distractionMinutes, "activity: summary distraction")
        assertEqual(15, summary.neutralMinutes, "activity: summary neutral")
        assertEqual(0.5, summary.distractionRatio, "activity: summary distraction ratio")
        assertEqual(3, summary.apps.size, "activity: summary app count")
        assertEqual("YouTube", summary.apps[0].appName, "activity: top app first")
        assertEqual(45, summary.apps[0].minutes, "activity: top app minutes")
        assertEqual(45, summary.deviceMinutes["Laptop"], "activity: device minutes laptop")
        assertEqual(45, summary.deviceMinutes["Phone"], "activity: device minutes phone")
    }
}
