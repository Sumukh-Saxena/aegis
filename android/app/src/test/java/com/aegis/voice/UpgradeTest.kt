package com.aegis.voice

import org.junit.Assert.*
import org.junit.Test
import java.time.LocalDateTime

class UpgradeTest {
    private val now = TimeUtil.dateTimeToMillis(LocalDateTime.of(2026, 12, 31, 10, 0, 0))
    private val day = 86400000L

    private fun freshState(): AegisState = AegisState().apply {
        settings.dailyCapacityMinutes = 240
        settings.weekendCapacityMinutes = 120
        settings.workdayStartMinute = 9 * 60
        settings.workdayEndMinute = 18 * 60
        settings.bufferMinutes = 0
        settings.workingDays = mutableListOf(1, 2, 3, 4, 5)
    }

    @Test
    fun untitledFocusResumesAfterBreakAndLogsWorkOnce() {
        val state = freshState()
        val device = DeviceSettings()
        FocusCoach.start(device, "", "", 5, now)
        FocusCoach.takeBreak(device, 2, now + 60000)
        assertEquals("break", FocusCoach.status(device, now + 180000).state)
        assertTrue(FocusCoach.autoResumeIfBreakEnded(device, now + 180000))
        assertEquals(60000L, FocusCoach.elapsedMs(device, now + 180000))
        assertNotNull(FocusCoach.overrunCheck(state, device, now + 480000))
        assertNull(FocusCoach.overrunCheck(state, device, now + 480000))
        FocusCoach.complete(state, device, now + 480000)
        FocusCoach.complete(state, device, now + 480000)
        assertEquals(6, state.workLogs.single().minutes)
    }

    @Test
    fun recurrenceMaterializesSevenIndependentOccurrencesWithoutDuplicates() {
        val state = freshState()
        val series = RecurringSeries().apply {
            title = "Daily practice"
            recurrence = "daily"
            interval = 1
            estimateMinutes = 30
            dueMinuteOfDay = 18 * 60
            startDate = TimeUtil.dateKey(now)
            missedPolicy = "skip"
        }
        state.recurringSeries.add(series)

        val addedFirst = RecurrenceEngine.materialize(state, now, 7)
        assertEquals(7, addedFirst)
        assertEquals(7, state.tasks.count { it.seriesId == series.id && it.isOpen })

        val addedSecond = RecurrenceEngine.materialize(state, now, 7)
        assertEquals(0, addedSecond)
        assertEquals(7, state.tasks.size)

        val plan = CapacityEngine.buildPlan(state, now, 7)
        val scheduledCount = plan.days.sumOf { d -> d.items.count { it.title == "Daily practice" } }
        assertEquals(7, scheduledCount)
    }

    @Test
    fun recurrenceMissedSkipPolicyCancelsOldWithoutBlockingToday() {
        val state = freshState()
        val yesterday = TimeUtil.millsToLocal(now).toLocalDate().minusDays(1)
        val series = RecurringSeries().apply {
            title = "Stretch"
            recurrence = "daily"
            startDate = TimeUtil.dateKey(yesterday)
            missedPolicy = "skip"
            estimateMinutes = 15
        }
        state.recurringSeries.add(series)
        val oldOcc = TaskItem().apply {
            id = RecurrenceEngine.occurrenceTaskId(series.id, TimeUtil.dateKey(yesterday))
            title = "Stretch"
            seriesId = series.id
            occurrenceKey = TimeUtil.dateKey(yesterday)
            dueAt = TimeUtil.dateTimeToMillis(yesterday.atTime(18, 0))
            status = "open"
        }
        state.tasks.add(oldOcc)

        RecurrenceEngine.materialize(state, now, 3)
        assertEquals("cancelled", oldOcc.status)
        assertEquals(3, state.tasks.count { it.seriesId == series.id && it.isOpen })
    }

    @Test
    fun remainingEffortAndBlockedDependenciesRespected() {
        val state = freshState()
        val prereq = TaskItem().apply {
            title = "Prereq"
            estimateMinutes = 60
            confirmedProgressMinutes = 20
            dueAt = now + day
            createdAt = now
        }
        val blocked = TaskItem().apply {
            title = "Blocked"
            estimateMinutes = 60
            dependsOn = mutableListOf(prereq.id)
            dueAt = now + day
            createdAt = now
        }
        state.tasks.add(prereq)
        state.tasks.add(blocked)

        assertEquals(40, StateQuery.remainingEstimate(state.settings, prereq))
        assertTrue(StateQuery.isBlocked(state, blocked))
        val plan = CapacityEngine.buildPlan(state, now, 2)
        assertEquals(40, plan.days[0].items.first { it.taskId == prereq.id }.minutes)
        assertTrue(plan.unscheduled.any { it.taskId == blocked.id && it.reason.contains("Blocked") })
    }

    @Test
    fun protectedWeeklyMinimumViolationIsReported() {
        val state = freshState()
        val proj = ProjectItem().apply {
            title = "Core learning"
            minWeeklyMinutes = 200
            status = "active"
            createdAt = now
        }
        state.projects.add(proj)
        state.tasks.add(TaskItem().apply {
            title = "Small step"
            projectId = proj.id
            estimateMinutes = 40
            createdAt = now
        })
        val plan = CapacityEngine.buildPlan(state, now, 7)
        assertTrue(plan.protectedViolations.any { it.contains("Core learning") && it.contains("shortfall 160") })
    }

    @Test
    fun adaptiveEngineRequiresMinimumSamplesAndBoundsMultiplier() {
        val state = freshState()
        val small = AdaptiveEngine.compute(state, now)
        assertEquals("insufficient", small.confidence)
        assertEquals(1.0, small.estimateMultiplier, 0.001)

        repeat(6) { idx ->
            state.tasks.add(TaskItem().apply {
                title = "Task $idx"
                status = "done"
                estimateMinutes = 60
                actualMinutes = 90
                completedAt = now - (idx + 1) * day
            })
        }
        val learned = AdaptiveEngine.compute(state, now)
        assertEquals("low", learned.confidence)
        assertTrue(learned.estimationRatio >= 1.49)
        assertTrue(learned.estimateMultiplier > 1.0 && learned.estimateMultiplier <= 1.6)
        assertTrue(learned.suggestedDailyCapacityMinutes <= state.settings.dailyCapacityMinutes)
    }

    @Test
    fun simulationAndSixRoleCouncilUseLiveWorkload() {
        val state = freshState()
        val project = ProjectItem().apply { title = "Thesis"; status = "active"; importance = 5 }
        state.projects.add(project)
        state.tasks.add(TaskItem().apply {
            title = "Draft"
            projectId = project.id
            estimateMinutes = 600
            dueAt = now + 2 * day
            createdAt = now
        })

        val scenario = SimulationScenario().apply {
            kind = "add_project"
            title = "Extra event"
            addedMinutes = 500
            dueAt = now + 3 * day
        }
        val sim = SimulationEngine.evaluate(state, scenario, now)
        assertFalse(sim.feasible)
        assertTrue(sim.remainingCapacityDelta < 0)
        assertEquals(1, state.projects.size) // original state untouched

        val decision = CouncilEngine.decideLocal(state, "Should I accept another project?", now)
        assertEquals(6, decision.perspectives.size)
        val roles = decision.perspectives.map { it.role }
        assertTrue(roles.contains("Contrarian"))
        assertTrue(roles.contains("First Principles Thinker"))
        assertTrue(roles.contains("Expansionist"))
        assertTrue(roles.contains("Outsider"))
        assertTrue(roles.contains("Executor"))
        assertTrue(roles.contains("Chairman"))
    }

    @Test
    fun secretaryDetectsConflictAndFreedBlock() {
        val state = freshState()
        val ev1 = CalendarEvent().apply {
            title = "Meeting A"; startAt = now + 3600000L; endAt = now + 7200000L; busy = true
        }
        val ev2 = CalendarEvent().apply {
            title = "Meeting B"; startAt = now + 5400000L; endAt = now + 9000000L; busy = true
        }
        val cancelled = CalendarEvent().apply {
            title = "Cancelled sync"; startAt = now + 10800000L; endAt = now + 16200000L; busy = true
        }
        state.events.add(ev1)
        state.events.add(ev2)

        val signals = SecretaryEngine.scan(state, now, listOf(ev1, ev2, cancelled))
        assertTrue(signals.any { it.kind == "calendar_conflict" })
        assertTrue(signals.any { it.kind == "freed_block" && it.detail.contains("Cancelled sync") })
    }

    @Test
    fun syncMergerLogsConflictOnSimultaneousDeleteAndEdit() {
        val local = freshState()
        val remote = freshState()
        val taskA = TaskItem().apply { id = "shared-1"; title = "Draft"; updatedAt = now; deleted = false }
        val taskB = TaskItem().apply { id = "shared-1"; title = "Draft"; updatedAt = now + 60000L; deleted = true }
        local.tasks.add(taskA)
        remote.tasks.add(taskB)

        StateMerger.merge(local, remote)
        assertTrue(local.tasks.first().deleted)
        assertEquals(1, local.syncConflicts.size)
    }

    @Test
    fun pkceChallengeIsDeterministicS256Base64Url() {
        val verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"
        val challenge = GoogleCalendarClient.computeCodeChallengeS256(verifier)
        assertEquals("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", challenge)
    }

    @Test
    fun backgroundSyncRunsIndependentlyOfActivityAndProactiveSettings() {
        val dev = DeviceSettings()
        dev.activityEnabled = false
        dev.autoSyncEnabled = false
        dev.autoGoogleSyncEnabled = false
        dev.googleConnected = false
        assertFalse(BackgroundSyncScheduler.shouldRun(dev))

        dev.autoSyncEnabled = true
        assertTrue(BackgroundSyncScheduler.shouldRun(dev))

        dev.autoSyncEnabled = false
        dev.autoGoogleSyncEnabled = true
        dev.googleConnected = false
        assertFalse(BackgroundSyncScheduler.shouldRun(dev))

        dev.googleConnected = true
        assertTrue(BackgroundSyncScheduler.shouldRun(dev))
    }
}
