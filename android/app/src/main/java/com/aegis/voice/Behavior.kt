package com.aegis.voice

class BehavioralInsight {
    var id: String = ""
    var category: String = ""
    var severity: Int = 0
    var title: String = ""
    var detail: String = ""
    var recommendation: String = ""
    val evidence: MutableList<String> = mutableListOf()
    var generatedAt: Long = 0L
}

/**
 * Generic behavioural analysis driven only by the user's own tasks, work logs, activity samples and settings.
 * Patterns are statistical and adaptive; they never rely on hardcoded courses, projects or timetables.
 */
object BehaviorEngine {
    private const val DAY_MS = 86400000L

    fun analyze(state: AegisState, now: Long): List<BehavioralInsight> {
        val insights = mutableListOf<BehavioralInsight>()
        addOvercommitment(state, now, insights)
        addNeglect(state, now, insights)
        addBacklog(state, now, insights)
        addConcentration(state, now, insights)
        addRescheduling(state, now, insights)
        addAvoidance(state, now, insights)
        addDistraction(state, now, insights)
        addLateNight(state, now, insights)
        addFocusStrength(state, now, insights)
        return insights.sortedWith(compareByDescending<BehavioralInsight> { it.severity }.thenBy { it.category })
    }

    private fun newInsight(id: String, category: String, severity: Int, title: String, detail: String, recommendation: String): BehavioralInsight {
        val insight = BehavioralInsight()
        insight.id = id
        insight.category = category
        insight.severity = Math.max(1, Math.min(3, severity))
        insight.title = title
        insight.detail = detail
        insight.recommendation = recommendation
        return insight
    }

    private fun addOvercommitment(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val warnings = CapacityEngine.detectOvercommitment(state, now, 7)
        if (warnings.isEmpty()) return
        val warning = warnings[0]
        val insight = newInsight(
            "overcommitment", "overcommit", warning.severity, warning.title, warning.detail,
            "Reduce, delegate, postpone or drop commitments until due work fits inside free capacity. Keep a buffer instead of planning every minute."
        )
        insight.evidence.add(warning.detail)
        insights.add(insight)
    }

    private fun addNeglect(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val warnings = RiskEngine.detectNeglect(state, now).filter { it.kind == "neglect" }
        if (warnings.isEmpty()) return
        val severity = warnings.maxOf { it.severity }
        val names = warnings.take(3).joinToString("; ") { it.detail }
        val insight = newInsight(
            "neglect", "neglect", severity,
            if (warnings.size == 1) "A project or goal is being neglected" else warnings.size.toString() + " projects or goals are being neglected",
            names + (if (warnings.size > 3) " And " + (warnings.size - 3) + " more." else ""),
            "Give each neglected item a small next step (15 to 30 minutes) this week, or deliberately pause or close it so your plan reflects reality."
        )
        insight.evidence.addAll(warnings.take(5).map { it.detail })
        insights.add(insight)
    }

    private fun addBacklog(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val from = now - 14L * DAY_MS
        val created = state.tasks.count { !it.deleted && it.createdAt >= from && it.createdAt <= now }
        val completed = state.tasks.count { !it.deleted && it.completedAt >= from && it.completedAt <= now }
        val open = StateQuery.openTasks(state).size
        if (created >= 5 && created - completed >= 5 && open >= 5) {
            val insight = newInsight(
                "backlog-growth", "backlog", if (created - completed >= 8) 3 else 2,
                "Open commitments are growing faster than you close them",
                "In the last 14 days you added " + created + " tasks and completed " + completed + ". You now have " + open + " open tasks.",
                "Pause new commitments until the open list fits your capacity, or renegotiate deadlines you cannot meet."
            )
            insight.evidence.add("created=" + created + ", completed=" + completed + ", open=" + open)
            insights.add(insight)
        }
    }

    fun loggedWorkMinutes(state: AegisState, from: Long, to: Long): Long =
        state.workLogs.filter { !it.deleted && effectiveLogTime(it) in from..to }
            .sumOf { it.minutes.coerceAtLeast(0).toLong() }

    fun workMinutesByProject(state: AegisState, from: Long, to: Long): Map<String, Int> {
        val byProject = LinkedHashMap<String, Int>()
        val tasksById = HashMap<String, TaskItem>()
        for (task in state.tasks) if (task.id.isNotEmpty()) tasksById[task.id] = task
        for (log in state.workLogs) {
            if (log.deleted) continue
            val at = effectiveLogTime(log)
            if (at < from || at > to) continue
            var projectId = ""
            if (log.entityType.equals("project", true)) projectId = log.entityId
            else if (log.entityType.equals("task", true)) projectId = tasksById[log.entityId]?.projectId ?: ""
            if (projectId.isEmpty()) continue
            byProject[projectId] = (byProject[projectId] ?: 0) + Math.max(0, log.minutes)
        }
        return byProject
    }

    private fun effectiveLogTime(log: WorkLog): Long = if (log.at > 0) log.at else log.createdAt

    private fun addConcentration(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val settings = state.settings
        val from = now - 14L * DAY_MS
        val byProject = workMinutesByProject(state, from, now)
        val total = byProject.values.sum()
        if (total < 120) return
        val top = byProject.entries.sortedByDescending { it.value }.first()
        val share = top.value.toDouble() / total
        if (share < settings.concentrationThreshold) return

        val active = state.projects.filter { it.isActive }
        if (active.size < 2) return
        val topProject = active.firstOrNull { it.id == top.key }
        val others = active.filter { it.id != top.key }
        val openTasks = StateQuery.openTasks(state)
        val pressured = others.filter { project -> openTasks.any { it.projectId == project.id } }.map { it.title }
        val neglected = RiskEngine.detectNeglect(state, now).filter { it.kind == "neglect" && it.targetId != top.key }
        if (pressured.isEmpty() && neglected.isEmpty()) return

        val topTitle = topProject?.title ?: "one project"
        val severity = if (share >= 0.75 || neglected.size >= 2) 3 else 2
        val percent = Math.round(share * 100).toInt().toString() + "%"
        var detail = "'" + topTitle + "' received " + percent + " of your logged project work in the last 14 days (" +
            top.value + " of " + total + " minutes)."
        if (pressured.isNotEmpty())
            detail += " " + pressured.size + " other active project(s) still have open tasks: " + pressured.take(3).joinToString(", ") + "."
        if (neglected.isNotEmpty())
            detail += " " + neglected.size + " other project(s) or goal(s) are neglected."
        val insight = newInsight(
            "project-concentration", "concentration", severity,
            "Work time is concentrated in one project", detail,
            "Before giving more time to '" + topTitle + "', protect blocks this week for the other active commitments, or explicitly pause them."
        )
        for (pair in byProject.entries.sortedByDescending { it.value }.take(5)) {
            val project = state.projects.firstOrNull { it.id == pair.key }
            insight.evidence.add((project?.title ?: pair.key) + ": " + pair.value + " min")
        }
        insights.add(insight)
    }

    private fun addRescheduling(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val settings = state.settings
        val threshold = Math.max(1, settings.rescheduleAlertCount)
        val tasks = state.tasks.filter { !it.deleted && it.rescheduleCount > 0 }
        val repeated = tasks.filter { it.rescheduleCount >= threshold }.sortedByDescending { it.rescheduleCount }
        val totalReschedules = tasks.sumOf { it.rescheduleCount }
        if (repeated.isEmpty() && totalReschedules < 3) return

        val severity = if (repeated.size >= 3 || totalReschedules >= 6) 3 else 2
        val detail = if (repeated.isEmpty())
            "Open and recent tasks have been rescheduled " + totalReschedules + " times in total."
        else
            repeated.size.toString() + " task(s) have each been rescheduled at least " + threshold + " times (" + totalReschedules + " reschedules in total): " +
                repeated.take(3).joinToString(", ") { "'" + it.title + "' (" + it.rescheduleCount + ")" } + "."
        val insight = newInsight(
            "repeated-rescheduling", "rescheduling", severity,
            "Tasks keep getting pushed back", detail,
            "A task moved more than once is usually too big, unclear, or not actually important. Define a 15-minute first step, schedule it, or drop it deliberately."
        )
        for (task in repeated.take(5))
            insight.evidence.add(task.title + ": rescheduled " + task.rescheduleCount + " time(s), status " + task.status)
        insights.add(insight)
    }

    private fun addAvoidance(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val important = StateQuery.openTasks(state)
            .filter { it.importance >= 4 && (it.lastWorkedAt == 0L || now - it.lastWorkedAt >= 7L * DAY_MS) && it.createdAt > 0 && now - it.createdAt >= 5L * DAY_MS }
            .sortedByDescending { it.importance }
        if (important.isEmpty()) return

        val from = now - 7L * DAY_MS
        val tasksById = state.tasks.associateBy { it.id }
        val lowPriorityMinutes = state.workLogs
            .filter { !it.deleted && effectiveLogTime(it) >= from && effectiveLogTime(it) <= now && it.entityType.equals("task", true) }
            .filter { log -> val task = tasksById[log.entityId]; task != null && task.importance <= 2 }
            .sumOf { Math.max(0, it.minutes) }
        if (lowPriorityMinutes < 60) return

        val first = important[0]
        val ageDays = TimeUtil.daysBetween(first.createdAt, now).toInt()
        val severity = if (important.size >= 2 || ageDays >= 10) 3 else 2
        val detail = "'" + first.title + "'" + (if (important.size > 1) " and " + (important.size - 1) + " other important task(s)" else "") +
            " have waited " + ageDays + " day(s) without logged progress, while low-priority tasks received " + lowPriorityMinutes + " minutes in the last 7 days."
        val insight = newInsight(
            "important-work-avoidance", "avoidance", severity,
            "Important work is waiting while low-priority work gets time", detail,
            "Give the most important task a fixed block when your energy is highest, and shrink it to a first step you cannot avoid."
        )
        for (task in important.take(4))
            insight.evidence.add(task.title + ": importance " + task.importance + ", created " + TimeUtil.formatDate(task.createdAt) +
                ", last worked " + (if (task.lastWorkedAt > 0) TimeUtil.formatDate(task.lastWorkedAt) else "never"))
        insights.add(insight)
    }

    private fun addDistraction(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val settings = state.settings
        val from = now - 7L * DAY_MS
        val activities = state.activities.filter { !it.deleted && it.startedAt >= from && it.startedAt <= now }
        val total = activities.sumOf { Math.max(0, it.minutes) }
        if (total < 60) return
        val distractions = activities.filter { it.category.equals("distraction", true) }
        val distractionMinutes = distractions.sumOf { Math.max(0, it.minutes) }
        val ratio = distractionMinutes.toDouble() / total
        if (distractionMinutes < settings.distractionAlertMinutes && ratio < settings.distractionRatioThreshold) return
        if (ratio < settings.distractionRatioThreshold && distractionMinutes < settings.distractionAlertMinutes * 2) return

        val severity = if (ratio >= 0.5) 3 else if (ratio >= 0.3) 2 else 1
        val topApps = distractions.groupBy { it.appName }
            .map { entry -> entry.key to entry.value.sumOf { it.minutes } }
            .sortedByDescending { it.second }
            .take(3)
            .map { it.first + " " + it.second + " min" }
        var detail = "Distraction-classified activity was " + Math.round(ratio * 100).toInt() + "% of tracked time in the last 7 days (" +
            distractionMinutes + " of " + total + " minutes)."
        if (topApps.isNotEmpty()) detail += " Top: " + topApps.joinToString(", ") + "."
        val insight = newInsight(
            "distraction-share", "distraction", severity,
            "Distracting apps take a large share of tracked time", detail,
            "Put distracting apps out of reach during scheduled task blocks (close them, sign out, or use the phone's app limits). Review your top distraction after each block."
        )
        insight.evidence.addAll(topApps)
        insights.add(insight)
    }

    private fun addLateNight(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val from = now - 7L * DAY_MS
        val timestamps = mutableListOf<Long>()
        for (log in state.workLogs) {
            if (log.deleted) continue
            val at = effectiveLogTime(log)
            if (at >= from && at <= now) timestamps.add(at)
        }
        for (activity in state.activities) {
            if (!activity.deleted && activity.startedAt >= from && activity.startedAt <= now && activity.minutes > 0) timestamps.add(activity.startedAt)
        }
        var lateMinutes = 0
        val nights = HashSet<String>()
        for (timestamp in timestamps) {
            val local = TimeUtil.millsToLocal(timestamp)
            if (local.hour >= 23 || local.hour < 5) {
                nights.add(if (local.hour < 5) TimeUtil.dateKey(local.toLocalDate()) else TimeUtil.dateKey(local.toLocalDate().plusDays(1)))
                val log = state.workLogs.firstOrNull { !it.deleted && effectiveLogTime(it) == timestamp }
                if (log != null) lateMinutes += Math.max(0, log.minutes)
                else {
                    val activity = state.activities.firstOrNull { !it.deleted && it.startedAt == timestamp }
                    if (activity != null) lateMinutes += Math.max(0, Math.min(60, activity.minutes))
                }
            }
        }
        if (nights.size < 2 || lateMinutes < 60) return
        val severity = if (nights.size >= 4 || lateMinutes >= 300) 3 else 2
        val insight = newInsight(
            "late-night-load", "late-night", severity,
            "Late-night work pattern",
            nights.size.toString() + " nights in the last 7 days included work or tracked activity between 23:00 and 05:00 (" + lateMinutes + " late minutes in total).",
            "Protect sleep: move late work into an earlier planned block, and plan lighter loads for the day after a short night."
        )
        insight.evidence.add("nights=" + nights.size + ", lateMinutes=" + lateMinutes)
        insights.add(insight)
    }

    private fun addFocusStrength(state: AegisState, now: Long, insights: MutableList<BehavioralInsight>) {
        val from = now - 7L * DAY_MS
        val activities = state.activities.filter { !it.deleted && it.startedAt >= from && it.startedAt <= now }
        val total = activities.sumOf { Math.max(0, it.minutes) }
        if (total < 120) return
        val focus = activities.filter { it.category.equals("focus", true) }.sumOf { Math.max(0, it.minutes) }
        val ratio = focus.toDouble() / total
        if (ratio < 0.6) return
        val insight = newInsight(
            "focus-strength", "positive", 1,
            "Strong focus time",
            Math.round(ratio * 100).toInt().toString() + "% of tracked time in the last 7 days was classified as focus (" + focus + " of " + total + " minutes).",
            "Keep protecting the conditions that made this focus possible, and schedule demanding tasks inside these periods."
        )
        insight.evidence.add("focus=" + focus + " min, total=" + total + " min")
        insights.add(insight)
    }
}
