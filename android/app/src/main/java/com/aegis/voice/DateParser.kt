package com.aegis.voice

import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.time.format.DateTimeFormatterBuilder
import java.time.format.DateTimeParseException
import java.util.Locale

/**
 * Natural-language date, time and duration parsing. Supports relative dates (today, tomorrow, next week,
 * weekdays), ISO dates, English month names and explicit times such as 3pm or 15:30.
 */
object DateParser {
    private val WEEKDAYS = listOf("sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday")
    private val TIME_REGEX = Regex("^(?<h>\\d{1,2})(?::(?<m>\\d{2}))?\\s*(?<ampm>am|pm|a\\.m\\.|p\\.m\\.)?$", RegexOption.IGNORE_CASE)
    private val DURATION_REGEX = Regex("(?<n>\\d+(?:\\.\\d+)?)\\s*(?<u>hours?|hrs?|hr|h|minutes?|mins?|min|m)\\b", RegexOption.IGNORE_CASE)
    private val RELATIVE_REGEX = Regex("^(?<base>today|tomorrow|tonight|yesterday)(?:\\s+(?:at\\s+)?(?<time>.+))?$", RegexOption.IGNORE_CASE)
    private val NEXT_WEEK_REGEX = Regex("^(?<base>next\\s+week)(?:\\s+(?:at\\s+)?(?<time>.+))?$", RegexOption.IGNORE_CASE)
    private val ISO_REGEX = Regex("^(?<base>(?:on\\s+)?\\d{4}-\\d{1,2}-\\d{1,2})(?:\\s+(?:at\\s+)?(?<time>.+))?$", RegexOption.IGNORE_CASE)
    private val WEEKDAY_REGEX = Regex("^(?<base>(?:on\\s+)?(?:this\\s+coming\\s+|next\\s+|this\\s+)?(?:sunday|monday|tuesday|wednesday|thursday|friday|saturday))(?:\\s+(?:at\\s+)?(?<time>.+))?$", RegexOption.IGNORE_CASE)
    private val MONTH_NAME_REGEX = Regex("^(?<base>[A-Za-z]{3,9}\\s+\\d{1,2}(?:,?\\s+\\d{4})?|\\d{1,2}\\s+[A-Za-z]{3,9}(?:,?\\s+\\d{4})?|\\d{1,2}/\\d{1,2}(?:/\\d{2,4})?)(?:\\s+(?:at\\s+)?(?<time>.+))?$", RegexOption.IGNORE_CASE)

    private val MONTH_FORMATS: List<DateTimeFormatter> = buildList {
        fun add(pattern: String) {
            add(DateTimeFormatterBuilder().parseCaseInsensitive().appendPattern(pattern).toFormatter(Locale.ENGLISH))
        }
        add("MMMM d, yyyy"); add("MMMM d yyyy"); add("MMM d, yyyy"); add("MMM d yyyy")
        add("MMMM d"); add("MMM d")
        add("d MMMM yyyy"); add("d MMM yyyy"); add("d MMMM"); add("d MMM")
        add("M/d/yyyy"); add("M/d/yy"); add("M/d")
    }

    fun tryParseTime(value: String): Int? {
        var text = normalize(value)
        if (text.startsWith("at ")) text = text.substring(3).trim()
        if (text == "noon") return 12 * 60
        if (text == "midnight") return 0
        val match = TIME_REGEX.matchEntire(text) ?: return null
        var hour = match.groups["h"]!!.value.toInt()
        val minuteGroup = match.groups["m"]
        val hasMinute = minuteGroup != null
        val minute = if (hasMinute) minuteGroup!!.value.toInt() else 0
        val ampm = match.groups["ampm"]?.value.orEmpty().replace(".", "").lowercase(Locale.ROOT)
        if (minute > 59) return null
        if (ampm.isNotEmpty()) {
            if (hour < 1 || hour > 12) return null
            if (ampm == "pm" && hour != 12) hour += 12
            if (ampm == "am" && hour == 12) hour = 0
        } else {
            if (!hasMinute || hour < 0 || hour > 23) return null
        }
        return hour * 60 + minute
    }

    class DateTimeParseResult(val millis: Long, val hasExplicitTime: Boolean)

    /** Parses a date (and optional time) expression. Returns epoch milliseconds in local time. */
    fun tryParseDateTime(value: String, now: Long, defaultMinuteOfDay: Int): DateTimeParseResult? {
        var text = normalize(value)
        text = Regex("^(?:due|by|on)\\s+(?=\\d{4}-)").replace(text, "")
        text = Regex("^(?:due|by)\\s+").replace(text, "")
        if (text.isEmpty()) return null
        val nowLocal = TimeUtil.millsToLocal(now)
        var date = nowLocal.toLocalDate()
        var timeText = ""
        var baseIsToday = false
        var baseIsTonight = false
        var hasYear = false

        var match = RELATIVE_REGEX.matchEntire(text)
        if (match != null) {
            val baseText = match.groups["base"]!!.value.lowercase(Locale.ROOT)
            timeText = match.groups["time"]?.value.orEmpty()
            when (baseText) {
                "today" -> { date = nowLocal.toLocalDate(); baseIsToday = true }
                "tonight" -> { date = nowLocal.toLocalDate(); baseIsTonight = true }
                "yesterday" -> date = nowLocal.toLocalDate().minusDays(1)
                else -> date = nowLocal.toLocalDate().plusDays(1)
            }
        } else {
            match = NEXT_WEEK_REGEX.matchEntire(text)
            if (match != null) {
                timeText = match.groups["time"]?.value.orEmpty()
                date = nowLocal.toLocalDate().plusDays(7)
            } else {
                match = ISO_REGEX.matchEntire(text)
                if (match != null) {
                    val baseText = match.groups["base"]!!.value
                    timeText = match.groups["time"]?.value.orEmpty()
                    val iso = if (baseText.startsWith("on ")) baseText.substring(3).trim() else baseText
                    val parsed = parseIsoDate(iso) ?: return null
                    date = parsed
                    hasYear = true
                } else {
                    match = WEEKDAY_REGEX.matchEntire(text)
                    if (match != null) {
                        val baseText = match.groups["base"]!!.value.lowercase(Locale.ROOT)
                        timeText = match.groups["time"]?.value.orEmpty()
                        val day = baseText.replace("on ", "").replace("this coming ", "").replace("next ", "").replace("this ", "").trim()
                        val target = WEEKDAYS.indexOf(day)
                        if (target < 0) return null
                        val currentSundayBased = nowLocal.dayOfWeek.value % 7
                        var offset = (target - currentSundayBased + 7) % 7
                        if (offset == 0 || baseText.startsWith("next ")) offset += 7
                        date = nowLocal.toLocalDate().plusDays(offset.toLong())
                    } else {
                        match = MONTH_NAME_REGEX.matchEntire(text)
                        if (match == null) return null
                        val baseText = match.groups["base"]!!.value
                        timeText = match.groups["time"]?.value.orEmpty()
                        hasYear = Regex("\\d{4}").containsMatchIn(baseText)
                        val parsed = parseNaturalDate(baseText) ?: return null
                        date = parsed
                        if (!hasYear && date < nowLocal.toLocalDate()) date = date.plusYears(1)
                    }
                }
            }
        }

        var minuteOfDay = defaultMinuteOfDay
        var hasExplicitTime = false
        if (timeText.isNotBlank()) {
            val parsedMinute = tryParseTime(timeText) ?: return null
            minuteOfDay = parsedMinute
            hasExplicitTime = true
        }
        if (!hasExplicitTime && baseIsTonight) minuteOfDay = Math.max(minuteOfDay, 20 * 60)

        var candidate = date.atStartOfDay().plusMinutes(minuteOfDay.toLong())
        if (!hasExplicitTime && (baseIsToday || baseIsTonight) && !candidate.isAfter(nowLocal)) {
            var adjusted = if (baseIsTonight) nowLocal.plusMinutes(60) else nowLocal.plusMinutes(120)
            val endOfDay = date.atTime(23, 59)
            if (adjusted.isAfter(endOfDay)) adjusted = endOfDay
            if (!adjusted.isAfter(nowLocal)) adjusted = endOfDay
            candidate = adjusted
        }
        return DateTimeParseResult(TimeUtil.dateTimeToMillis(candidate), hasExplicitTime)
    }

    private fun parseIsoDate(iso: String): LocalDate? {
        val parts = iso.split("-")
        if (parts.size != 3) return null
        val year = parts[0].toIntOrNull() ?: return null
        val month = parts[1].toIntOrNull() ?: return null
        val day = parts[2].toIntOrNull() ?: return null
        return try { LocalDate.of(year, month, day) } catch (exception: Exception) { null }
    }

    private fun parseNaturalDate(text: String): LocalDate? {
        val cleaned = text.trim().replace(Regex("\\s+"), " ")
        for (formatter in MONTH_FORMATS) {
            try {
                return LocalDate.parse(cleaned, formatter)
            } catch (exception: DateTimeParseException) { }
        }
        return null
    }

    class TrailingDateResult(val millis: Long, val remaining: String, val hasExplicitTime: Boolean)

    /**
     * Finds a date/time expression at the end of text (up to 6 trailing words) and returns the remaining title.
     */
    fun extractTrailingDate(text: String, now: Long, defaultMinuteOfDay: Int): TrailingDateResult? {
        val remaining = text.trim()
        if (remaining.isEmpty()) return null
        val tokens = remaining.split(Regex("\\s+")).filter { it.isNotEmpty() }
        val max = Math.min(6, tokens.size)
        for (k in max downTo 1) {
            val suffix = tokens.subList(tokens.size - k, tokens.size).joinToString(" ")
            val rest = tokens.subList(0, tokens.size - k).joinToString(" ").trim()
            if (rest.isEmpty()) continue
            val parsed = tryParseDateTime(suffix, now, defaultMinuteOfDay)
            if (parsed != null) return TrailingDateResult(parsed.millis, rest, parsed.hasExplicitTime)
        }
        return null
    }

    fun tryParseDuration(value: String): Int? {
        var text = normalize(value)
        if (text.startsWith("for ")) text = text.substring(4).trim()
        if (text.isEmpty()) return null
        if (text == "half an hour" || text == "half hour") return 30
        if (text == "an hour" || text == "one hour" || text == "a hour") return 60
        if (text == "a minute" || text == "one minute") return 1
        val matches = DURATION_REGEX.findAll(text).toList()
        if (matches.isEmpty()) return null
        var total = 0.0
        for (match in matches) {
            val number = match.groups["n"]!!.value.toDouble()
            val unit = match.groups["u"]!!.value.lowercase(Locale.ROOT)
            if (unit.startsWith("h")) total += number * 60.0 else total += number
        }
        val rounded = Math.round(total).toInt()
        if (rounded <= 0 || rounded > 24 * 60) return null
        val leftover = DURATION_REGEX.replace(text, "").replace("and", "").replace(",", "").trim()
        if (leftover.isNotEmpty()) return null
        return rounded
    }

    private fun normalize(value: String): String {
        return Regex("\\s+").replace(value.trim().lowercase(Locale.ROOT), " ").trimEnd('.', '!', '?', ',')
    }
}
