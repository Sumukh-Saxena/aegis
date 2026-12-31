package com.aegis.voice

import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

/** Epoch-millisecond helpers based on the device's local time zone. */
object TimeUtil {
    private val zone: ZoneId
        get() = ZoneId.systemDefault()

    private val DATE_FMT = DateTimeFormatter.ofPattern("EEE, d MMM yyyy", Locale.ENGLISH)
    private val TIME_FMT = DateTimeFormatter.ofPattern("HH:mm", Locale.ENGLISH)
    private val DATE_TIME_FMT = DateTimeFormatter.ofPattern("EEE, d MMM yyyy HH:mm", Locale.ENGLISH)
    private val DAY_LONG_FMT = DateTimeFormatter.ofPattern("EEEE, d MMMM yyyy", Locale.ENGLISH)
    private val DATE_KEY_FMT = DateTimeFormatter.ofPattern("yyyy-MM-dd", Locale.ENGLISH)

    fun now(): Long = System.currentTimeMillis()

    fun dateTimeToMillis(local: LocalDateTime): Long = local.atZone(zone).toInstant().toEpochMilli()

    fun millsToLocal(millis: Long): LocalDateTime = LocalDateTime.ofInstant(Instant.ofEpochMilli(millis), zone)

    fun dayStart(localDate: LocalDate): Long = dateTimeToMillis(localDate.atStartOfDay())

    fun startOfDay(millis: Long): Long = dayStart(millsToLocal(millis).toLocalDate())

    fun endOfDay(millis: Long): Long = dayStart(millsToLocal(millis).toLocalDate().plusDays(1)) - 1

    fun dateOnly(millis: Long): LocalDate = millsToLocal(millis).toLocalDate()

    fun isoWeekday(date: LocalDate): Int = date.dayOfWeek.value

    fun minuteOfDay(millis: Long): Int {
        val local = millsToLocal(millis)
        return local.hour * 60 + local.minute
    }

    fun dateKey(date: LocalDate): String = date.format(DATE_KEY_FMT)

    fun dateKey(millis: Long): String = dateKey(millsToLocal(millis).toLocalDate())

    fun formatDate(millis: Long): String {
        if (millis <= 0) return ""
        return millsToLocal(millis).toLocalDate().format(DATE_FMT)
    }

    fun formatDate(date: LocalDate): String = date.format(DATE_FMT)

    fun formatTime(millis: Long): String = millsToLocal(millis).format(TIME_FMT)

    fun formatDateTime(millis: Long): String {
        if (millis <= 0) return ""
        return millsToLocal(millis).format(DATE_TIME_FMT)
    }

    fun formatDayLong(date: LocalDate): String = date.format(DAY_LONG_FMT)

    fun formatMinuteOfDay(minute: Int): String {
        val m = Math.max(0, Math.min(1439, minute))
        return String.format(Locale.ENGLISH, "%02d:%02d", m / 60, m % 60)
    }

    fun daysBetween(fromMillis: Long, toMillis: Long): Double {
        if (toMillis <= fromMillis) return 0.0
        return (toMillis - fromMillis) / 86400000.0
    }

    /** Parses "HH:mm" into a minute of day, or null when invalid. */
    fun parseHhMm(value: String): Int? {
        val match = Regex("^\\s*(\\d{1,2}):(\\d{2})\\s*$").matchEntire(value) ?: return null
        val hour = match.groupValues[1].toIntOrNull() ?: return null
        val minute = match.groupValues[2].toIntOrNull() ?: return null
        if (hour !in 0..23 || minute !in 0..59) return null
        return hour * 60 + minute
    }
}
