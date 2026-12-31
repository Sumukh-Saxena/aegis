package com.aegis.voice

import java.time.LocalDate

enum class BriefingKind { MORNING, EVENING, WEEKLY }

class Briefing {
    var kind: BriefingKind = BriefingKind.MORNING
    var title: String = ""
    var text: String = ""
    var spoken: String = ""
    var generatedAt: Long = 0L
}

object BriefingEngine {
    fun generate(state: AegisState, now: Long, kind: BriefingKind): Briefing = when (kind) {
        BriefingKind.EVENING -> generateEvening(state, now)
        BriefingKind.WEEKLY -> generateWeekly(state, now)
        else -> generateMorning(state, now)
    }

    /** Which briefing fits the time of day for an unscheduled ("brief me") request. */
    fun resolveAny(state: AegisState, now: Long): BriefingKind {
        val hour = TimeUtil.millsToLocal(now).hour
        return if (hour < 16) BriefingKind.MORNING else BriefingKind.EVENING
    }

    private fun greeting(state: AegisState, fallback: String): String {
        val name = state.settings.userName.trim()
        return if (name.isNotEmpty()) "$fallback, $name" else fallback
    }

    private fun dueText(dueAt: Long): String {
        if (dueAt <= 0) return "no deadline"
        return "due " + TimeUtil.formatDateTime(dueAt)
    }

    private fun appendSection(lines: MutableList<String>, speech: MutableList<String>, heading: String, items: List<String>) {
        val list = items.filter { it.isNotBlank() }
        if (list.isEmpty()) return
        lines.add("")
        lines.add(heading)
        for (item in list) {
            lines.add("• $item")
            speech.add(cleanForSpeech(item))
        }
    }

    private fun cleanForSpeech(text: String): String = (text).replace("•", "").trim()

    private fun generateMorning(state: AegisState, now: Long): Briefing {
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val briefing = Briefing()
        briefing.kind = BriefingKind.MORNING
        briefing.title = "Morning briefing"
        briefing.generatedAt = now

        val lines = mutableListOf<String>()
        val speech = mutableListOf<String>()
        val greetingText = greeting(state, "Good morning") + ". Today is " + TimeUtil.formatDayLong(today) + "."
        lines.add(greetingText)
        speech.add(greetingText)

        val plan = CapacityEngine.buildPlan(state, now, 3)
        val todayPlan = plan.days[0]
        val events = todayPlan.eventSummaries
        appendSection(lines, speech, "Today's schedule", if (events.isNotEmpty()) events else listOf("No events are scheduled today."))

        val planItems = todayPlan.items.take(5).map { item ->
            TimeUtil.formatMinuteOfDay(item.startMinute) + "–" + TimeUtil.formatMinuteOfDay(item.endMinute) + "  " + item.title +
                " (" + item.minutes + " min, " + item.priorityLabel + ")"
        }
        val planHeading = StringBuilder()
        planHeading.append("Today's plan: ").append(todayPlan.availableMinutes).append(" min available, ")
            .append(todayPlan.plannedMinutes).append(" min allocated")
        if (todayPlan.availableMinutes > 0)
            planHeading.append(" (").append(Math.round(todayPlan.loadRatio * 100)).append("% of capacity)")
        planHeading.append(".")
        lines.add("")
        lines.add(planHeading.toString())
        speech.add(planHeading.toString())
        if (planItems.isEmpty()) {
            lines.add("• Nothing is scheduled yet.")
            speech.add("Nothing is scheduled yet.")
        } else {
            for (item in planItems) {
                lines.add("• $item")
                speech.add(cleanForSpeech(item))
            }
        }

        val open = StateQuery.openTasks(state)
        val priorities = open
            .map { it to PriorityEngine.explain(state, it, now) }
            .sortedWith(compareByDescending<Pair<TaskItem, PriorityBreakdown>> { it.second.score }
                .thenBy { if (it.first.dueAt > 0) it.first.dueAt else Long.MAX_VALUE })
            .take(3)
            .map { it.first.title + " — " + it.second.label + " priority (" + it.second.reasons.take(2).joinToString(", ") + ")" }
        if (priorities.isNotEmpty()) appendSection(lines, speech, "Top priorities", priorities)

        val risks = RiskEngine.detectAll(state, now, 7)
        val warnings = mutableListOf<String>()
        val overdueCount = open.count { it.dueAt > 0 && it.dueAt < now }
        if (overdueCount > 0) warnings.add(overdueCount.toString() + " overdue task(s) need a realistic new date or a small first step.")
        for (warning in risks.filter { it.kind == "overcommit" || it.kind == "neglect" }.take(2)) warnings.add(warning.detail)
        if (warnings.isNotEmpty()) appendSection(lines, speech, "Watch out", warnings)

        val suggestion = FocusEngine.suggest(state, now)
        lines.add("")
        lines.add(suggestion.message)
        speech.add(suggestion.message)

        briefing.text = lines.joinToString("\n").trim()
        briefing.spoken = speech.joinToString(" ")
        return briefing
    }

    private fun generateEvening(state: AegisState, now: Long): Briefing {
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val dayStart = TimeUtil.dayStart(today)
        val dayEnd = dayStart + 86400000L - 1
        val briefing = Briefing()
        briefing.kind = BriefingKind.EVENING
        briefing.title = "Evening review"
        briefing.generatedAt = now

        val lines = mutableListOf<String>()
        val speech = mutableListOf<String>()
        val greetingText = greeting(state, "Good evening") + ". Here is your evening review for " + TimeUtil.formatDayLong(today) + "."
        lines.add(greetingText)
        speech.add(greetingText)

        val completedToday = state.tasks.filter { !it.deleted && it.completedAt >= dayStart && it.completedAt <= dayEnd }
        appendSection(lines, speech, "Completed today",
            if (completedToday.isNotEmpty()) completedToday.take(6).map { it.title } else listOf("No tasks were marked complete today."))

        val logsToday = state.workLogs.filter { !it.deleted && effectiveLogTime(it) >= dayStart && effectiveLogTime(it) <= dayEnd }
        val minutesToday = logsToday.sumOf { Math.max(0, it.minutes) }
        val progress = mutableListOf<String>()
        if (minutesToday > 0) {
            progress.add(minutesToday.toString() + " minutes logged across " + logsToday.size + " entr" + (if (logsToday.size == 1) "y" else "ies") + ".")
            progress.addAll(logsToday.sortedByDescending { it.minutes }.take(3).map {
                it.title + ": " + it.minutes + " min" + (if (it.note.isBlank()) "" else " (" + it.note + ")")
            })
        } else progress.add("No progress was logged today.")
        appendSection(lines, speech, "Progress", progress)

        val stillDue = StateQuery.openTasks(state)
            .filter { it.dueAt > 0 && it.dueAt <= dayEnd }
            .sortedBy { it.dueAt }
        val dueItems = if (stillDue.isEmpty()) mutableListOf("Nothing is due today or overdue.")
        else stillDue.take(4).map { task ->
            task.title + " (" + (if (task.dueAt < now) "overdue since " + TimeUtil.formatDateTime(task.dueAt) else "due " + TimeUtil.formatDateTime(task.dueAt)) + ")"
        }.toMutableList()
        if (stillDue.size > 4) dueItems.add("And " + (stillDue.size - 4) + " more.")
        appendSection(lines, speech, "Still open from today", dueItems)

        val tomorrow = today.plusDays(1)
        val plan = CapacityEngine.buildPlan(state, now, 2)
        val tomorrowPlan = if (plan.days.size > 1) plan.days[1] else plan.days[0]
        val tomorrowItems = mutableListOf<String>()
        if (tomorrowPlan.eventSummaries.isNotEmpty()) tomorrowItems.add("Events: " + tomorrowPlan.eventSummaries.take(3).joinToString("; "))
        if (tomorrowPlan.items.isNotEmpty()) {
            tomorrowItems.addAll(tomorrowPlan.items.take(3).map { item ->
                TimeUtil.formatMinuteOfDay(item.startMinute) + "–" + TimeUtil.formatMinuteOfDay(item.endMinute) + "  " + item.title
            })
        } else tomorrowItems.add("Nothing is planned yet.")
        tomorrowItems.add(tomorrowPlan.availableMinutes.toString() + " minutes of free capacity.")
        appendSection(lines, speech, "Tomorrow (" + TimeUtil.formatDate(tomorrow) + ")", tomorrowItems)

        val reflection = "Before you stop: log what you worked on, and move anything you will not finish to a realistic day."
        lines.add("")
        lines.add(reflection)
        speech.add(reflection)

        briefing.text = lines.joinToString("\n").trim()
        briefing.spoken = speech.joinToString(" ")
        return briefing
    }

    private fun effectiveLogTime(log: WorkLog): Long = if (log.at > 0) log.at else log.createdAt

    private fun generateWeekly(state: AegisState, now: Long): Briefing {
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val from = now - 7L * 86400000L
        val briefing = Briefing()
        briefing.kind = BriefingKind.WEEKLY
        briefing.title = "Weekly review"
        briefing.generatedAt = now

        val lines = mutableListOf<String>()
        val speech = mutableListOf<String>()
        val greetingText = greeting(state, "Weekly review") + " for the week ending " + TimeUtil.formatDayLong(today) + "."
        lines.add(greetingText)
        speech.add(greetingText)

        val completed = state.tasks.count { !it.deleted && it.completedAt >= from && it.completedAt <= now }
        val created = state.tasks.count { !it.deleted && it.createdAt >= from && it.createdAt <= now }
        val logs = state.workLogs.filter { !it.deleted && effectiveLogTime(it) >= from && effectiveLogTime(it) <= now }
        val loggedMinutes = logs.sumOf { Math.max(0, it.minutes) }
        val activities = state.activities.filter { !it.deleted && it.startedAt >= from && it.startedAt <= now }
        val trackedMinutes = activities.sumOf { Math.max(0, it.minutes) }
        val distractionMinutes = activities.filter { it.category.equals("distraction", true) }.sumOf { Math.max(0, it.minutes) }
        val summary = mutableListOf<String>()
        summary.add("Tasks: " + completed + " completed, " + created + " added, " + StateQuery.openTasks(state).size + " open.")
        summary.add("Work logged: " + loggedMinutes + " minutes.")
        if (trackedMinutes > 0)
            summary.add("Device activity tracked: " + trackedMinutes + " minutes, of which " + distractionMinutes + " minutes were distraction-classified.")
        appendSection(lines, speech, "Past 7 days", summary)

        val byProject = BehaviorEngine.workMinutesByProject(state, from, now)
        val projectLines = mutableListOf<String>()
        for (pair in byProject.entries.sortedByDescending { it.value }.take(5)) {
            val project = state.projects.firstOrNull { it.id == pair.key }
            val share = if (loggedMinutes > 0) pair.value.toDouble() / loggedMinutes else 0.0
            projectLines.add((project?.title ?: "Unknown project") + ": " + pair.value + " min (" + Math.round(share * 100) + "% of logged work)")
        }
        if (projectLines.isEmpty()) projectLines.add("No project work was logged this week.")
        appendSection(lines, speech, "Where the work went", projectLines)

        val insights = BehaviorEngine.analyze(state, now)
        val insightLines = insights.take(4).map { it.title + ": " + it.detail }.toMutableList()
        if (insightLines.isEmpty()) insightLines.add("Not enough data for behavioural insights yet. Keep adding tasks, logging progress and enabling activity tracking.")
        appendSection(lines, speech, "Patterns and insights", insightLines)

        val plan = CapacityEngine.buildPlan(state, now, 7)
        val eventsCount = state.events.count { !it.deleted && it.endAt >= now && it.startAt <= now + 7L * 86400000L }
        val nextWeek = mutableListOf<String>()
        nextWeek.add(plan.totalAvailableMinutes.toString() + " minutes of free capacity; " + plan.totalDueMinutes + " minutes of work due within 7 days.")
        if (plan.totalAvailableMinutes > 0 && plan.totalDueMinutes > 0)
            nextWeek.add("Due load is " + Math.round(plan.totalDueMinutes.toDouble() / plan.totalAvailableMinutes * 100) + "% of free capacity.")
        nextWeek.add(eventsCount.toString() + " calendar event(s) in the next 7 days.")
        val top = StateQuery.openTasks(state)
            .map { it to PriorityEngine.explain(state, it, now) }
            .sortedWith(compareByDescending<Pair<TaskItem, PriorityBreakdown>> { it.second.score }
                .thenBy { if (it.first.dueAt > 0) it.first.dueAt else Long.MAX_VALUE })
            .take(3).map { it.first }
        if (top.isNotEmpty())
            nextWeek.add("Top priorities: " + top.joinToString("; ") { it.title + " (" + dueText(it.dueAt) + ")" } + ".")
        val atRisk = plan.unscheduled.filter { it.deadlineAtRisk }.sumOf { it.remainingMinutes }
        if (atRisk > 0) nextWeek.add("At least " + atRisk + " minutes of due work does not fit before its deadline.")
        appendSection(lines, speech, "Next 7 days", nextWeek)

        val carry = mutableListOf<String>()
        val overdue = StateQuery.openTasks(state).count { it.dueAt > 0 && it.dueAt < now }
        if (overdue > 0) carry.add(overdue.toString() + " overdue task(s) to renegotiate, split, or complete first.")
        val neglected = RiskEngine.detectNeglect(state, now).count { it.kind == "neglect" }
        if (neglected > 0) carry.add(neglected.toString() + " neglected project(s) or goal(s) need a deliberate decision.")
        if (carry.isNotEmpty()) appendSection(lines, speech, "Decisions before the new week", carry)

        val intention: String
        if (plan.totalAvailableMinutes > 0 && plan.totalDueMinutes > plan.totalAvailableMinutes * state.settings.overcommitThreshold)
            intention = "Weekly intention: before adding anything new, reduce or move due work until it fits inside " + plan.totalAvailableMinutes + " minutes."
        else if (top.isNotEmpty())
            intention = "Weekly intention: protect your best focus block for '" + top[0].title + "' and log progress after every session."
        else
            intention = "Weekly intention: add your real commitments, then let Aegis build the plan."
        lines.add("")
        lines.add(intention)
        speech.add(intention)

        briefing.text = lines.joinToString("\n").trim()
        briefing.spoken = speech.joinToString(" ")
        return briefing
    }

    /** Returns which scheduled briefing (if any) is due now, based on the shared schedule and local delivery dates. */
    fun dueScheduledBriefing(state: AegisState, device: DeviceSettings, now: Long): BriefingKind? {
        val settings = state.settings
        val local = TimeUtil.millsToLocal(now)
        val today = TimeUtil.dateKey(local.toLocalDate())
        val minute = local.hour * 60 + local.minute
        if (settings.morningBriefingEnabled && minute >= settings.morningBriefingMinute && device.lastMorningBriefingDate != today)
            return BriefingKind.MORNING
        if (settings.eveningBriefingEnabled && minute >= settings.eveningBriefingMinute && device.lastEveningBriefingDate != today)
            return BriefingKind.EVENING
        if (settings.weeklyBriefingEnabled && TimeUtil.isoWeekday(local.toLocalDate()) == settings.weeklyBriefingDay &&
            minute >= settings.weeklyBriefingMinute && device.lastWeeklyBriefingDate != today)
            return BriefingKind.WEEKLY
        return null
    }

    fun markDelivered(device: DeviceSettings, kind: BriefingKind, now: Long) {
        val today = TimeUtil.dateKey(now)
        when (kind) {
            BriefingKind.MORNING -> device.lastMorningBriefingDate = today
            BriefingKind.EVENING -> device.lastEveningBriefingDate = today
            BriefingKind.WEEKLY -> device.lastWeeklyBriefingDate = today
        }
    }
}
