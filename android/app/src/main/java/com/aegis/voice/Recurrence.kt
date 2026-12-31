package com.aegis.voice

import java.security.MessageDigest
import java.time.LocalDate
import java.time.temporal.ChronoUnit

/**
 * Materializes independent recurring occurrences from [RecurringSeries] definitions.
 * Occurrences have deterministic IDs derived from (seriesId, occurrenceKey) so sync,
 * restarts, and repeated planning never create duplicates.
 */
object RecurrenceEngine {
    private const val MAX_BACKLOG_CARRY = 2

    fun occurrenceTaskId(seriesId: String, occurrenceKey: String): String {
        val digest = MessageDigest.getInstance("SHA-256")
            .digest("aegis-occ:$seriesId:$occurrenceKey".toByteArray(Charsets.UTF_8))
        val sb = StringBuilder(32)
        for (i in 0 until 16) sb.append(String.format("%02x", digest[i]))
        return sb.toString()
    }

    fun migrateLegacyTasks(state: AegisState, now: Long): Int {
        var migrated = 0
        val legacy = state.tasks.filter { !it.deleted && it.recurrence.isNotEmpty() && it.seriesId.isEmpty() }.toList()
        for (task in legacy) {
            val rule = RecurrenceRules.normalize(task.recurrence)
            if (rule.isEmpty()) continue
            val series = RecurringSeries().apply {
                title = task.title
                notes = task.notes
                projectId = task.projectId
                goalId = task.goalId
                importance = task.importance
                estimateMinutes = task.estimateMinutes
                recurrence = rule
                interval = 1
                dueMinuteOfDay = if (task.dueAt > 0) TimeUtil.minuteOfDay(task.dueAt) else 18 * 60
                startDate = if (task.dueAt > 0) TimeUtil.dateKey(task.dueAt) else TimeUtil.dateKey(now)
                energy = task.energy
                fixed = task.fixed
                tags = task.tags.toMutableList()
                missedPolicy = "skip"
                createdAt = if (task.createdAt > 0) task.createdAt else now
                updatedAt = now
            }
            state.recurringSeries.add(series)
            task.seriesId = series.id
            task.occurrenceKey = if (task.dueAt > 0) TimeUtil.dateKey(task.dueAt) else TimeUtil.dateKey(now)
            task.updatedAt = now
            migrated++
        }
        return migrated
    }

    fun materialize(state: AegisState, now: Long, horizonDaysIn: Int): Int {
        val horizonDays = horizonDaysIn.coerceIn(1, 60)
        var changed = migrateLegacyTasks(state, now)
        val today = TimeUtil.millsToLocal(now).toLocalDate()

        val existingByKey = HashMap<String, TaskItem>()
        for (t in state.tasks) {
            if (t.seriesId.isNotEmpty() && t.occurrenceKey.isNotEmpty()) {
                existingByKey.putIfAbsent("${t.seriesId}|${t.occurrenceKey}", t)
            }
        }

        for (series in state.recurringSeries.filter { !it.deleted }) {
            if (series.paused) {
                if (series.pausedUntil > 0 && series.pausedUntil <= now) {
                    series.paused = false
                    series.pausedUntil = 0L
                    series.updatedAt = now
                } else continue
            }

            changed += applyMissedPolicy(state, series, today, now)

            val startDate = parseDateOr(series.startDate, today)
            val endDate = if (series.endDate.isBlank()) LocalDate.MAX else parseDateOr(series.endDate, LocalDate.MAX)
            val rule = RecurrenceRules.normalize(series.recurrence)
            if (rule.isEmpty()) continue

            for (offset in 0 until horizonDays) {
                val date = today.plusDays(offset.toLong())
                if (date < startDate || date > endDate) continue
                if (!matchesDate(rule, series.interval, startDate, date)) continue

                val occKey = TimeUtil.dateKey(date)
                if (series.exceptions.contains(occKey)) continue
                if (existingByKey.containsKey("${series.id}|$occKey")) continue

                val detId = occurrenceTaskId(series.id, occKey)
                if (state.tasks.any { it.id == detId }) continue

                val occ = TaskItem().apply {
                    id = detId
                    title = series.title
                    notes = series.notes
                    projectId = series.projectId
                    goalId = series.goalId
                    importance = StateQuery.clampImportance(series.importance)
                    estimateMinutes = Math.max(0, series.estimateMinutes)
                    dueAt = TimeUtil.dateTimeToMillis(date.atStartOfDay().plusMinutes(series.dueMinuteOfDay.coerceIn(0, 1439).toLong()))
                    recurrence = rule
                    seriesId = series.id
                    occurrenceKey = occKey
                    energy = series.energy.ifBlank { "any" }
                    fixed = series.fixed
                    tags = series.tags.toMutableList()
                    status = "open"
                    source = "recurrence"
                    createdAt = now
                    updatedAt = now
                }
                state.tasks.add(occ)
                existingByKey["${series.id}|$occKey"] = occ
                changed++
            }
        }
        return changed
    }

    private fun applyMissedPolicy(state: AegisState, series: RecurringSeries, today: LocalDate, now: Long): Int {
        val policy = series.missedPolicy.trim().lowercase()
        val missed = state.tasks
            .filter { it.isOpen && it.seriesId == series.id && it.dueAt > 0 && TimeUtil.dateOnly(it.dueAt) < today }
            .sortedByDescending { it.dueAt }
        if (missed.isEmpty()) return 0

        var changed = 0
        when (policy) {
            "skip" -> for (t in missed) {
                t.status = "cancelled"
                t.notes = appendNote(t.notes, "Skipped automatically (missed-occurrence policy: skip).")
                t.updatedAt = now
                changed++
            }
            "carry" -> {
                val latest = missed[0]
                val carriedMs = TimeUtil.dateTimeToMillis(today.atStartOfDay().plusMinutes(series.dueMinuteOfDay.coerceIn(0, 1439).toLong()))
                if (latest.dueAt != carriedMs) {
                    latest.dueAt = carriedMs
                    latest.reminderSentAt = 0L
                    latest.rescheduleCount++
                    latest.updatedAt = now
                    changed++
                }
                for (i in 1 until missed.size) {
                    missed[i].status = "cancelled"
                    missed[i].notes = appendNote(missed[i].notes, "Dropped older missed occurrence to avoid backlog.")
                    missed[i].updatedAt = now
                    changed++
                }
            }
            "accumulate" -> for (i in MAX_BACKLOG_CARRY until missed.size) {
                missed[i].status = "cancelled"
                missed[i].notes = appendNote(missed[i].notes, "Capped backlog (older missed occurrence archived).")
                missed[i].updatedAt = now
                changed++
            }
            "review" -> for (t in missed) {
                if (t.tags.none { it.equals("needs-review", true) }) {
                    t.tags.add("needs-review")
                    t.updatedAt = now
                    changed++
                }
            }
        }
        return changed
    }

    private fun matchesDate(rule: String, interval: Int, startDate: LocalDate, date: LocalDate): Boolean {
        val step = Math.max(1, interval)
        val daysSince = ChronoUnit.DAYS.between(startDate, date).toInt()
        if (daysSince < 0) return false
        return when {
            rule == "daily" -> daysSince % step == 0
            rule == "weekdays" -> TimeUtil.isoWeekday(date) in 1..5 && (daysSince / 7) % step == 0
            rule == "weekly" -> date.dayOfWeek == startDate.dayOfWeek && (daysSince / 7) % step == 0
            rule == "monthly" -> {
                val months = (date.year - startDate.year) * 12 + (date.monthValue - startDate.monthValue)
                if (months < 0 || months % step != 0) false
                else date.dayOfMonth == Math.min(startDate.dayOfMonth, date.lengthOfMonth())
            }
            rule.startsWith("weekly:") -> {
                val tokens = rule.substring("weekly:".length).split(",").map { it.trim().uppercase() }
                val dayToken = when (date.dayOfWeek.value) {
                    1 -> "MON"; 2 -> "TUE"; 3 -> "WED"; 4 -> "THU"; 5 -> "FRI"; 6 -> "SAT"; else -> "SUN"
                }
                tokens.contains(dayToken) && (daysSince / 7) % step == 0
            }
            else -> false
        }
    }

    fun skipOccurrence(state: AegisState, seriesId: String, occurrenceKey: String, now: Long): Boolean {
        val series = state.recurringSeries.firstOrNull { !it.deleted && it.id == seriesId } ?: return false
        if (occurrenceKey.isBlank()) return false
        if (!series.exceptions.contains(occurrenceKey)) {
            series.exceptions.add(occurrenceKey)
            series.updatedAt = now
        }
        val existing = state.tasks.firstOrNull { it.seriesId == seriesId && it.occurrenceKey == occurrenceKey && !it.deleted }
        if (existing != null && existing.isOpen) {
            existing.status = "cancelled"
            existing.updatedAt = now
        }
        return true
    }

    private fun parseDateOr(key: String, fallback: LocalDate): LocalDate =
        if (key.isBlank()) fallback else try { LocalDate.parse(key.trim()) } catch (e: Exception) { fallback }

    private fun appendNote(existing: String, line: String): String = when {
        existing.isEmpty() -> line
        existing.contains(line, true) -> existing
        else -> "$existing\n$line"
    }
}
