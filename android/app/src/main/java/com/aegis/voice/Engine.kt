package com.aegis.voice

import java.time.LocalDate
import java.util.Locale

object StateQuery {
    fun openTasks(state: AegisState): List<TaskItem> = state.tasks.filter { it.isOpen }

    fun effectiveEstimate(settings: SharedSettings, task: TaskItem): Int {
        if (task.estimateMinutes > 0) return task.estimateMinutes
        return Math.max(5, settings.defaultTaskMinutes)
    }

    fun remainingEstimate(settings: SharedSettings, task: TaskItem?): Int {
        if (task == null || !task.isOpen) return 0
        if (task.remainingMinutes > 0) return task.remainingMinutes
        val est = effectiveEstimate(settings, task)
        val progress = Math.max(0, task.confirmedProgressMinutes)
        return if (progress <= 0) est else Math.max(5, est - progress)
    }

    fun isBlocked(state: AegisState, task: TaskItem?): Boolean {
        if (task == null || task.dependsOn.isEmpty()) return false
        return task.dependsOn.any { depId ->
            depId.isNotEmpty() && state.tasks.any { !it.deleted && it.id == depId && it.isOpen }
        }
    }

    fun pruneOldActivities(state: AegisState, now: Long): Int {
        val days = Math.max(7, state.settings.activityRetentionDays)
        val cutoff = now - days * 86400000L
        val before = state.activities.size
        state.activities.removeAll { !it.deleted && it.startedAt > 0 && it.startedAt < cutoff }
        return before - state.activities.size
    }

    fun projectTitle(state: AegisState, projectId: String): String = state.findProject(projectId)?.title ?: ""

    fun clampImportance(value: Int): Int = Math.max(1, Math.min(5, value))
}

class PriorityBreakdown {
    var score: Double = 0.0
    var label: String = "Low"
    val reasons: MutableList<String> = mutableListOf()
}

object PriorityEngine {
    fun score(state: AegisState, task: TaskItem, now: Long): Double = explain(state, task, now).score

    fun explain(state: AegisState, task: TaskItem?, now: Long): PriorityBreakdown {
        val result = PriorityBreakdown()
        if (task == null || !task.isOpen) {
            result.label = "Done"
            result.reasons.add("Task is closed")
            return result
        }
        val settings = state.settings
        var score = StateQuery.clampImportance(task.importance) * 12.0
        result.reasons.add("importance " + StateQuery.clampImportance(task.importance) + "/5")

        if (task.dueAt > 0) {
            if (task.dueAt <= now) {
                val overdueDays = TimeUtil.daysBetween(task.dueAt, now)
                score += 45.0 + Math.min(20.0, overdueDays * 4.0)
                result.reasons.add(if (overdueDays >= 1.0) "overdue by " + overdueDays.toInt() + " day(s)" else "due now")
            } else {
                val hours = (task.dueAt - now) / 3600000.0
                val days = hours / 24.0
                if (hours <= 24.0) { score += 35.0; result.reasons.add("due within 24 hours") }
                else if (hours <= 72.0) { score += 25.0; result.reasons.add("due within 3 days") }
                else if (days <= 7.0) { score += 15.0; result.reasons.add("due within 7 days") }
                else if (days <= 14.0) { score += 6.0; result.reasons.add("due within 14 days") }
            }
        }

        val project = state.findProject(task.projectId)
        if (project != null) {
            val projectImportance = StateQuery.clampImportance(project.importance)
            score += projectImportance * 3.0
            result.reasons.add("project '" + project.title + "' importance " + projectImportance + "/5")
            if (project.deadline > 0 && project.deadline <= now + 7L * 86400000L) {
                score += 4.0
                result.reasons.add("project deadline is near")
            }
        }
        var goal = state.findGoal(task.goalId)
        if (goal == null && project != null) goal = state.findGoal(project.goalId)
        if (goal != null) {
            val goalImportance = StateQuery.clampImportance(goal.importance)
            score += goalImportance * 2.0
            result.reasons.add("goal '" + goal.title + "' importance " + goalImportance + "/5")
        }

        val estimate = StateQuery.effectiveEstimate(settings, task)
        if (task.estimateMinutes > 0 && estimate <= 15) {
            score += 2.0
            result.reasons.add("quick win ($estimate min)")
        }

        val lastTouch = if (task.lastWorkedAt > 0) task.lastWorkedAt else task.createdAt
        if (lastTouch > 0) {
            val idleDays = TimeUtil.daysBetween(lastTouch, now)
            if (idleDays >= 3.0) {
                val boost = Math.min(10.0, idleDays)
                score += boost
                result.reasons.add("untouched for " + idleDays.toInt() + " day(s)")
            }
        }

        if (task.tags.any { it.equals("urgent", true) }) {
            score += 10.0
            result.reasons.add("tagged urgent")
        }

        result.score = Math.round(score * 100.0) / 100.0
        result.label = when {
            score >= 85.0 -> "Critical"
            score >= 60.0 -> "High"
            score >= 36.0 -> "Medium"
            else -> "Low"
        }
        return result
    }
}

class MinuteRange(var start: Int, var end: Int)

class DayAvailability {
    var date: LocalDate = LocalDate.of(1970, 1, 1)
    var workingDay: Boolean = false
    var capacityMinutes: Int = 0
    var eventMinutes: Int = 0
    var availableMinutes: Int = 0
    var windowStartMinute: Int = 0
    var windowEndMinute: Int = 0
    val freeIntervals: MutableList<MinuteRange> = mutableListOf()
    val eventSummaries: MutableList<String> = mutableListOf()
}

class PlanItem {
    var taskId: String = ""
    var title: String = ""
    var dateKey: String = ""
    var dayOffset: Int = 0
    var startMinute: Int = 0
    var endMinute: Int = 0
    var minutes: Int = 0
    var projectId: String = ""
    var priorityScore: Double = 0.0
    var priorityLabel: String = ""
}

class DayPlan {
    var date: LocalDate = LocalDate.of(1970, 1, 1)
    var dateKey: String = ""
    var capacityMinutes: Int = 0
    var eventMinutes: Int = 0
    var availableMinutes: Int = 0
    var plannedMinutes: Int = 0
    var loadRatio: Double = 0.0
    val items: MutableList<PlanItem> = mutableListOf()
    val eventSummaries: MutableList<String> = mutableListOf()
}

class UnscheduledTask {
    var taskId: String = ""
    var title: String = ""
    var remainingMinutes: Int = 0
    var dueAt: Long = 0L
    var reason: String = ""
    var deadlineAtRisk: Boolean = false
}

class PlanResult {
    val days: MutableList<DayPlan> = mutableListOf()
    val unscheduled: MutableList<UnscheduledTask> = mutableListOf()
    val protectedViolations: MutableList<String> = mutableListOf()
    var totalAvailableMinutes: Int = 0
    var totalPlannedMinutes: Int = 0
    var totalDueMinutes: Int = 0
}

class RiskWarning {
    var kind: String = ""
    var severity: Int = 0
    var targetId: String = ""
    var title: String = ""
    var detail: String = ""
}

/**
 * Deterministic capacity estimation, scheduling and overcommitment analysis. All values come from
 * the user's own tasks, events and capacity settings; nothing about a particular timetable is hardcoded.
 */
object CapacityEngine {
    fun getDayAvailability(state: AegisState, date: LocalDate, now: Long): DayAvailability {
        val settings = state.settings
        val nowLocal = TimeUtil.millsToLocal(now)
        val availability = DayAvailability()
        availability.date = date
        availability.workingDay = settings.workingDays.contains(TimeUtil.isoWeekday(date))
        availability.capacityMinutes = if (availability.workingDay) settings.dailyCapacityMinutes else settings.weekendCapacityMinutes
        availability.windowStartMinute = Math.max(0, Math.min(1440, settings.workdayStartMinute))
        availability.windowEndMinute = Math.max(availability.windowStartMinute, Math.min(1440, settings.workdayEndMinute))

        if (date < nowLocal.toLocalDate()) {
            availability.availableMinutes = 0
            return availability
        }
        if (date == nowLocal.toLocalDate()) {
            val currentMinute = nowLocal.hour * 60 + nowLocal.minute
            val roundedUp = ((currentMinute + 4) / 5) * 5
            availability.windowStartMinute = Math.max(availability.windowStartMinute, roundedUp)
        }

        val busy = mutableListOf<MinuteRange>()
        val dayStartMs = TimeUtil.dayStart(date)
        for (item in state.events) {
            if (item.deleted || !item.busy || item.allDay || item.endAt <= item.startAt) continue
            if (item.endAt <= dayStartMs + availability.windowStartMinute * 60000L || item.startAt >= dayStartMs + availability.windowEndMinute * 60000L) continue
            var startMinute = Math.floor((item.startAt - dayStartMs) / 60000.0).toInt()
            var endMinute = Math.ceil((item.endAt - dayStartMs) / 60000.0).toInt()
            startMinute = Math.max(availability.windowStartMinute, Math.min(availability.windowEndMinute, startMinute))
            endMinute = Math.max(availability.windowStartMinute, Math.min(availability.windowEndMinute, endMinute))
            if (endMinute > startMinute) busy.add(MinuteRange(startMinute, endMinute))
        }

        availability.eventSummaries.addAll(summarizeEvents(state, date))
        availability.eventMinutes = mergeAndClip(busy, availability.windowStartMinute, availability.windowEndMinute, mutableListOf(), false)

        val windowStart = availability.windowStartMinute
        val windowEnd = availability.windowEndMinute
        if (windowEnd > windowStart) {
            val merged = mutableListOf<MinuteRange>()
            mergeAndClip(busy, windowStart, windowEnd, merged, true)
            var cursor = windowStart
            for (range in merged.sortedBy { it.start }) {
                if (range.start > cursor) availability.freeIntervals.add(MinuteRange(cursor, range.start))
                cursor = Math.max(cursor, range.end)
            }
            if (cursor < windowEnd) availability.freeIntervals.add(MinuteRange(cursor, windowEnd))
        }

        val freeTotal = availability.freeIntervals.sumOf { it.end - it.start }
        var usable = Math.min(Math.max(0, availability.capacityMinutes), freeTotal)
        usable = Math.max(0, usable - Math.max(0, settings.bufferMinutes))
        availability.availableMinutes = usable
        return availability
    }

    private fun mergeAndClip(busy: List<MinuteRange>, windowStart: Int, windowEnd: Int, mergedOutput: MutableList<MinuteRange>, fillMerged: Boolean): Int {
        var eventMinutes = 0
        if (busy.isEmpty()) return 0
        val sorted = busy.sortedWith(compareBy<MinuteRange> { it.start }.thenBy { it.end })
        var currentStart = sorted[0].start
        var currentEnd = sorted[0].end
        for (i in 1 until sorted.size) {
            val next = sorted[i]
            if (next.start <= currentEnd) {
                if (next.end > currentEnd) currentEnd = next.end
            } else {
                addMerged(fillMerged, mergedOutput, currentStart, currentEnd)
                eventMinutes += Math.max(0, Math.min(windowEnd, currentEnd) - Math.max(windowStart, currentStart))
                currentStart = next.start
                currentEnd = next.end
            }
        }
        addMerged(fillMerged, mergedOutput, currentStart, currentEnd)
        eventMinutes += Math.max(0, Math.min(windowEnd, currentEnd) - Math.max(windowStart, currentStart))
        return eventMinutes
    }

    private fun addMerged(fillMerged: Boolean, output: MutableList<MinuteRange>, start: Int, end: Int) {
        if (fillMerged && end > start) output.add(MinuteRange(start, end))
    }

    private fun summarizeEvents(state: AegisState, date: LocalDate): List<String> {
        val summaries = mutableListOf<String>()
        val dayStart = TimeUtil.dayStart(date)
        val dayEnd = dayStart + 86400000L - 1
        state.events.filter { !it.deleted && it.endAt >= dayStart && it.startAt <= dayEnd }
            .sortedBy { it.startAt }
            .forEach { item ->
                val time = if (item.allDay) "all day" else TimeUtil.formatTime(item.startAt) + "–" + TimeUtil.formatTime(item.endAt)
                summaries.add(item.title + " (" + time + ")")
            }
        return summaries
    }

    private class Candidate {
        lateinit var task: TaskItem
        var remaining: Int = 0
        var score: Double = 0.0
        var label: String = ""
        lateinit var deadlineDay: LocalDate
        var hasDeadline: Boolean = false
    }

    fun buildPlan(state: AegisState, now: Long, horizonDaysIn: Int): PlanResult {
        val horizonDays = Math.max(1, Math.min(60, horizonDaysIn))
        val settings = state.settings
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val horizonEnd = today.plusDays((horizonDays - 1).toLong())
        val result = PlanResult()

        val candidates = mutableListOf<Candidate>()
        for (task in StateQuery.openTasks(state)) {
            val breakdown = PriorityEngine.explain(state, task, now)
            val candidate = Candidate()
            candidate.task = task
            candidate.remaining = StateQuery.remainingEstimate(settings, task)
            candidate.score = breakdown.score
            candidate.label = breakdown.label
            candidate.hasDeadline = task.dueAt > 0
            // Overdue work is treated as due today for planning.
            candidate.deadlineDay = if (task.dueAt > 0) {
                val due = TimeUtil.dateOnly(task.dueAt)
                if (due < today) today else due
            } else today.plusDays((horizonDays + 1).toLong())
            candidates.add(candidate)
            if (candidate.hasDeadline && candidate.deadlineDay <= horizonEnd) result.totalDueMinutes += candidate.remaining
        }

        val loggedWeek = BehaviorEngine.workMinutesByProject(state, now - 7L * 86400000L, now)
        val remainingProtected = LinkedHashMap<String, Int>()
        for (p in state.projects.filter { it.isActive && it.minWeeklyMinutes > 0 }) {
            val need = Math.max(0, p.minWeeklyMinutes - (loggedWeek[p.id] ?: 0))
            if (need > 0) remainingProtected[p.id] = need
        }
        for (c in candidates) {
            if (c.task.projectId.isNotEmpty() && remainingProtected.containsKey(c.task.projectId)) c.score += 18.0
        }

        fun deadlineSort(c: Candidate): LocalDate = if (c.hasDeadline) c.deadlineDay else LocalDate.MAX
        candidates.sortWith(Comparator { a, b ->
            var c = deadlineSort(a).compareTo(deadlineSort(b))
            if (c != 0) return@Comparator c
            c = b.score.compareTo(a.score)
            if (c != 0) return@Comparator c
            c = (if (a.task.dueAt > 0) a.task.dueAt else Long.MAX_VALUE).compareTo(if (b.task.dueAt > 0) b.task.dueAt else Long.MAX_VALUE)
            if (c != 0) return@Comparator c
            a.task.title.compareTo(b.task.title, ignoreCase = true)
        })

        for (offset in 0 until horizonDays) {
            val date = today.plusDays(offset.toLong())
            val availability = getDayAvailability(state, date, now)
            val day = DayPlan()
            day.date = date
            day.dateKey = TimeUtil.dateKey(date)
            day.capacityMinutes = availability.capacityMinutes
            day.eventMinutes = availability.eventMinutes
            day.availableMinutes = availability.availableMinutes
            day.eventSummaries.addAll(availability.eventSummaries)

            val dayBudget = availability.availableMinutes
            var dayAllocated = 0
            for (interval in availability.freeIntervals) {
                var cursor = interval.start
                while (cursor < interval.end && dayAllocated < dayBudget) {
                    var chosen: Candidate? = null
                    var chosenMaxEnd = cursor
                    for (candidate in candidates) {
                        if (candidate.remaining <= 0) continue
                        if (StateQuery.isBlocked(state, candidate.task)) continue
                        if (candidate.task.earliestStartAt > 0 && TimeUtil.dateOnly(candidate.task.earliestStartAt) > date) continue
                        var maxEnd = interval.end
                        if (candidate.hasDeadline) {
                            val dueDay = candidate.deadlineDay
                            if (dueDay < date) continue
                            if (dueDay == date && candidate.task.dueAt > now) {
                                val dueMinute = TimeUtil.minuteOfDay(candidate.task.dueAt)
                                if (dueMinute < maxEnd) maxEnd = dueMinute
                            }
                        }
                        if (maxEnd <= cursor) continue
                        val availSlot = Math.min(maxEnd - cursor, dayBudget - dayAllocated)
                        if (candidate.task.minSessionMinutes > 0 && availSlot < candidate.task.minSessionMinutes && candidate.remaining >= candidate.task.minSessionMinutes) continue
                        chosen = candidate
                        chosenMaxEnd = maxEnd
                        break
                    }
                    if (chosen == null) break

                    val capSession = if (chosen.task.maxSessionMinutes > 0) chosen.task.maxSessionMinutes else Int.MAX_VALUE
                    val slotMinutes = Math.min(chosen.remaining, Math.min(capSession, Math.min(chosenMaxEnd - cursor, dayBudget - dayAllocated)))
                    if (slotMinutes <= 0) break
                    val item = PlanItem()
                    item.taskId = chosen.task.id
                    item.title = chosen.task.title
                    item.dateKey = day.dateKey
                    item.dayOffset = offset
                    item.startMinute = cursor
                    item.endMinute = cursor + slotMinutes
                    item.minutes = slotMinutes
                    item.projectId = chosen.task.projectId
                    item.priorityScore = chosen.score
                    item.priorityLabel = chosen.label
                    day.items.add(item)
                    cursor += slotMinutes
                    dayAllocated += slotMinutes
                    chosen.remaining -= slotMinutes
                }
            }

            day.plannedMinutes = dayAllocated
            day.loadRatio = if (availability.availableMinutes > 0) dayAllocated.toDouble() / availability.availableMinutes else 0.0
            result.days.add(day)
            result.totalAvailableMinutes += availability.availableMinutes
            result.totalPlannedMinutes += dayAllocated
        }

        for (candidate in candidates.filter { it.remaining > 0 }) {
            val unscheduled = UnscheduledTask()
            unscheduled.taskId = candidate.task.id
            unscheduled.title = candidate.task.title
            unscheduled.remainingMinutes = candidate.remaining
            unscheduled.dueAt = candidate.task.dueAt
            if (StateQuery.isBlocked(state, candidate.task)) {
                unscheduled.reason = "Blocked by an incomplete prerequisite task."
                unscheduled.deadlineAtRisk = candidate.hasDeadline && candidate.deadlineDay <= horizonEnd
            } else if (candidate.hasDeadline && candidate.deadlineDay <= horizonEnd) {
                unscheduled.reason = "Not enough free capacity before its deadline (" + TimeUtil.formatDate(candidate.task.dueAt) + ")."
                unscheduled.deadlineAtRisk = true
            } else if (!candidate.hasDeadline) {
                unscheduled.reason = "More open work than fits into the next $horizonDays days."
                unscheduled.deadlineAtRisk = false
            } else {
                unscheduled.reason = "Due beyond the $horizonDays-day planning horizon; not scheduled yet."
                unscheduled.deadlineAtRisk = false
            }
            result.unscheduled.add(unscheduled)
        }
        val plannedByProject = HashMap<String, Int>()
        for (day in result.days) for (item in day.items) {
            if (item.projectId.isNotEmpty()) plannedByProject[item.projectId] = (plannedByProject[item.projectId] ?: 0) + item.minutes
        }
        for ((pid, need) in remainingProtected) {
            val planned = plannedByProject[pid] ?: 0
            if (planned < need) {
                val title = state.findProject(pid)?.title ?: pid
                result.protectedViolations.add("$title: planned $planned of $need remaining protected min this week (shortfall ${need - planned} min).")
            }
        }
        return result
    }

    /**
     * Compares cumulative work due by each day against cumulative free capacity. Threshold comes from
     * SharedSettings.OvercommitThreshold.
     */
    fun detectOvercommitment(state: AegisState, now: Long, horizonDaysIn: Int): List<RiskWarning> {
        val horizonDays = if (horizonDaysIn < 1) 7 else horizonDaysIn
        val settings = state.settings
        val today = TimeUtil.millsToLocal(now).toLocalDate()
        val openDue = StateQuery.openTasks(state).filter { it.dueAt > 0 }
        var cumulativeAvailable = 0
        var overloadedDays = 0
        var worstRatio = 0.0
        var worstDate = today
        var worstDemand = 0
        var worstAvailable = 0
        var overloadedDemandGap = 0

        for (offset in 0 until horizonDays) {
            val date = today.plusDays(offset.toLong())
            val availability = getDayAvailability(state, date, now)
            cumulativeAvailable += availability.availableMinutes
            val cumulativeDemand = openDue.filter { TimeUtil.dateOnly(it.dueAt) <= date }.sumOf { StateQuery.effectiveEstimate(settings, it) }
            if (cumulativeDemand <= 0) continue
            val ratio = if (cumulativeAvailable > 0) cumulativeDemand.toDouble() / cumulativeAvailable else 999.0
            if (ratio > settings.overcommitThreshold) {
                overloadedDays++
                if (cumulativeDemand - cumulativeAvailable > overloadedDemandGap) overloadedDemandGap = cumulativeDemand - cumulativeAvailable
            }
            if (ratio > worstRatio) {
                worstRatio = ratio
                worstDate = date
                worstDemand = cumulativeDemand
                worstAvailable = cumulativeAvailable
            }
        }

        val warnings = mutableListOf<RiskWarning>()
        if (worstRatio > settings.overcommitThreshold && worstDemand > 0) {
            val severity = if (worstRatio >= 2.0) 3 else if (worstRatio >= 1.4) 2 else 1
            val warning = RiskWarning()
            warning.kind = "overcommit"
            warning.severity = severity
            warning.title = "Overcommitment risk"
            warning.detail = if (worstAvailable <= 0) {
                "By " + TimeUtil.formatDate(worstDate) + ", " + worstDemand + " minutes of work is due but no free capacity remains in the plan."
            } else {
                val percent = worstRatio * 100.0
                "By " + TimeUtil.formatDate(worstDate) + ", " + worstDemand + " minutes of work is due but only " + worstAvailable +
                    " minutes of free capacity remains (" + Math.round(percent) + "% of capacity)."
            }
            if (overloadedDays > 1) warning.detail += " " + overloadedDays + " of the next " + horizonDays + " days are over capacity."
            warnings.add(warning)
        }
        return warnings
    }
}

object RiskEngine {
    fun detectAll(state: AegisState, now: Long, horizonDays: Int): List<RiskWarning> {
        val warnings = mutableListOf<RiskWarning>()
        warnings.addAll(CapacityEngine.detectOvercommitment(state, now, horizonDays))
        warnings.addAll(detectOverdue(state, now))
        warnings.addAll(detectNeglect(state, now))
        return warnings.sortedByDescending { it.severity }
    }

    fun detectOverdue(state: AegisState, now: Long): List<RiskWarning> {
        val warnings = mutableListOf<RiskWarning>()
        for (task in StateQuery.openTasks(state).filter { it.dueAt > 0 && it.dueAt < now }.sortedBy { it.dueAt }) {
            val days = TimeUtil.daysBetween(task.dueAt, now)
            val warning = RiskWarning()
            warning.kind = "overdue"
            warning.targetId = task.id
            warning.severity = if (days >= 3.0 || task.importance >= 4) 3 else 2
            warning.title = "Overdue task"
            warning.detail = "'" + task.title + "' was due " + TimeUtil.formatDateTime(task.dueAt) + " (" +
                (if (days >= 1.0) days.toInt().toString() + " day(s) ago" else "earlier today") + ")."
            warnings.add(warning)
        }
        return warnings
    }

    fun latestProjectActivity(state: AegisState, project: ProjectItem): Long {
        var last = if (project.createdAt > 0) project.createdAt else project.updatedAt
        val projectTaskIds = state.tasks.filter { it.projectId == project.id }.map { it.id }.toSet()
        for (log in state.workLogs) {
            if (log.deleted) continue
            val matches = (log.entityType.equals("project", true) && log.entityId == project.id) ||
                (log.entityType.equals("task", true) && projectTaskIds.contains(log.entityId))
            if (matches) {
                val at = if (log.at > 0) log.at else log.createdAt
                if (at > last) last = at
            }
        }
        for (task in state.tasks) {
            if (task.projectId != project.id) continue
            if (task.lastWorkedAt > last) last = task.lastWorkedAt
            if (task.completedAt > last) last = task.completedAt
        }
        return last
    }

    fun latestGoalActivity(state: AegisState, goal: GoalItem): Long {
        var last = if (goal.createdAt > 0) goal.createdAt else goal.updatedAt
        val projects = state.projects.filter { !it.deleted && it.goalId == goal.id }
        for (project in projects) {
            val projectActivity = latestProjectActivity(state, project)
            if (projectActivity > last) last = projectActivity
        }
        val projectIds = projects.map { it.id }.toSet()
        val taskIds = state.tasks.filter { it.goalId == goal.id || projectIds.contains(it.projectId) }.map { it.id }.toSet()
        for (log in state.workLogs) {
            if (log.deleted) continue
            val matches = (log.entityType.equals("goal", true) && log.entityId == goal.id) ||
                (log.entityType.equals("task", true) && taskIds.contains(log.entityId))
            if (matches) {
                val at = if (log.at > 0) log.at else log.createdAt
                if (at > last) last = at
            }
        }
        for (task in state.tasks) {
            if (task.deleted) continue
            if (task.goalId != goal.id && !projectIds.contains(task.projectId)) continue
            if (task.lastWorkedAt > last) last = task.lastWorkedAt
            if (task.completedAt > last) last = task.completedAt
        }
        return last
    }

    fun detectNeglect(state: AegisState, now: Long): List<RiskWarning> {
        val warnings = mutableListOf<RiskWarning>()
        val settings = state.settings
        val neglectDays = Math.max(1, settings.neglectDays)

        for (project in state.projects.filter { it.isActive }) {
            val last = latestProjectActivity(state, project)
            val idleDays = if (last > 0) TimeUtil.daysBetween(last, now) else 0.0
            if (last > 0 && idleDays >= neglectDays) {
                val warning = RiskWarning()
                warning.kind = "neglect"
                warning.targetId = project.id
                warning.severity = if (idleDays >= neglectDays * 2.0 || project.importance >= 5) 3 else 2
                warning.title = "Neglected project"
                warning.detail = "Project '" + project.title + "' has had no logged work or completed tasks for " + idleDays.toInt() + " days."
                warnings.add(warning)
            }
        }

        for (goal in state.goals.filter { it.isActive }) {
            val last = latestGoalActivity(state, goal)
            val idleDays = if (last > 0) TimeUtil.daysBetween(last, now) else 0.0
            val limit = neglectDays * 2.0
            if (last > 0 && idleDays >= limit) {
                val warning = RiskWarning()
                warning.kind = "neglect"
                warning.targetId = goal.id
                warning.severity = if (idleDays >= limit * 1.5 || goal.importance >= 5) 3 else 2
                warning.title = "Neglected goal"
                warning.detail = "Goal '" + goal.title + "' has had no related activity for " + idleDays.toInt() + " days."
                warnings.add(warning)
            }
        }

        for (task in StateQuery.openTasks(state).filter { it.dueAt == 0L }) {
            val last = Math.max(task.lastWorkedAt, task.createdAt)
            val idleDays = if (last > 0) TimeUtil.daysBetween(last, now) else 0.0
            if (last > 0 && idleDays >= neglectDays * 2.0) {
                val warning = RiskWarning()
                warning.kind = "stale"
                warning.targetId = task.id
                warning.severity = if (idleDays >= neglectDays * 4.0) 2 else 1
                warning.title = "Stale task"
                warning.detail = "Task '" + task.title + "' has been open without a deadline for " + idleDays.toInt() + " days."
                warnings.add(warning)
            }
        }
        return warnings
    }
}

class FocusSuggestion {
    var hasSuggestion: Boolean = false
    var task: TaskItem? = null
    var priority: PriorityBreakdown? = null
    val alternatives: MutableList<TaskItem> = mutableListOf()
    var warnings: List<RiskWarning> = emptyList()
    var message: String = ""
    var shortMessage: String = ""
}

object FocusEngine {
    fun suggest(state: AegisState, now: Long): FocusSuggestion {
        val suggestion = FocusSuggestion()
        val open = StateQuery.openTasks(state)
        suggestion.warnings = RiskEngine.detectAll(state, now, 7).take(2)
        if (open.isEmpty()) {
            suggestion.hasSuggestion = false
            suggestion.shortMessage = "Nothing urgent is waiting."
            suggestion.message = "Nothing urgent is waiting. Add a task or use push-to-talk."
            return suggestion
        }

        val ranked = open
            .map { it to PriorityEngine.explain(state, it, now) }
            .sortedWith(Comparator { a, b ->
                var c = b.second.score.compareTo(a.second.score)
                if (c != 0) return@Comparator c
                c = (if (a.first.dueAt > 0) a.first.dueAt else Long.MAX_VALUE).compareTo(if (b.first.dueAt > 0) b.first.dueAt else Long.MAX_VALUE)
                if (c != 0) return@Comparator c
                a.first.title.compareTo(b.first.title, ignoreCase = true)
            })
            .map { it.first }

        val top = ranked[0]
        val breakdown = PriorityEngine.explain(state, top, now)
        suggestion.hasSuggestion = true
        suggestion.task = top
        suggestion.priority = breakdown
        suggestion.alternatives.addAll(ranked.drop(1).take(3))
        val reason = breakdown.reasons.take(2).joinToString("; ")
        suggestion.shortMessage = "Suggested next: " + top.title
        var message = "Start with '" + top.title + "' (" + breakdown.label + " priority: " + reason + ")."
        val projectTitle = StateQuery.projectTitle(state, top.projectId)
        if (projectTitle.isNotEmpty()) message += " Project: " + projectTitle + "."
        if (breakdown.reasons.any { it.startsWith("overdue", true) })
            message += " It is overdue; do a small first step or reschedule it realistically."
        if (suggestion.warnings.isNotEmpty()) message += " Note: " + suggestion.warnings[0].detail
        suggestion.message = message
        return suggestion
    }
}
