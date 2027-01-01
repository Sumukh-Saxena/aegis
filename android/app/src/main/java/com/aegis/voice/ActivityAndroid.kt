package com.aegis.voice

import android.app.AppOpsManager
import android.app.usage.UsageEvents
import android.app.usage.UsageStatsManager
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.Process

/**
 * Opt-in Android usage sampler. Uses UsageStatsManager.queryEvents inside the current hour bucket
 * so foreground minutes are accurate and never double-counted across daily intervals. Only the
 * application label and its focus/neutral/distraction category are stored. Window titles, notification
 * text and message contents are never read or stored. Aegis itself is skipped, and nothing is sampled
 * while tracking is disabled.
 */
object ActivityAndroid {
    private const val EVENT_RESUMED = UsageEvents.Event.MOVE_TO_FOREGROUND
    private const val EVENT_PAUSED = UsageEvents.Event.MOVE_TO_BACKGROUND
    private const val EVENT_SCREEN_NON_INTERACTIVE = 16 // UsageEvents.Event.SCREEN_NON_INTERACTIVE (API 29+)
    private const val EVENT_KEYGUARD_SHOWN = 17 // UsageEvents.Event.KEYGUARD_SHOWN (API 29+)

    /** True when the user granted the special "usage access" permission in system settings. */
    fun hasUsageAccess(context: Context): Boolean {
        return try {
            val appOps = context.getSystemService(Context.APP_OPS_SERVICE) as AppOpsManager
            val mode = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                appOps.unsafeCheckOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
            } else {
                @Suppress("DEPRECATION")
                appOps.checkOpNoThrow(AppOpsManager.OPSTR_GET_USAGE_STATS, Process.myUid(), context.packageName)
            }
            mode == AppOpsManager.MODE_ALLOWED
        } catch (exception: Exception) {
            false
        }
    }

    /**
     * Samples foreground app time in the current hour bucket and upserts one ActivityRecord per
     * (device, hour, app). Must be called while holding the state lock.
     * Returns the number of new records, 0 when tracking is disabled or idle, or -1 when usage access is missing.
     */
    fun sample(context: Context, store: LocalStore, now: Long): Int {
        if (!store.device.activityEnabled) return 0
        if (!hasUsageAccess(context)) return -1
        val local = TimeUtil.millsToLocal(now)
        val hourStart = TimeUtil.dateTimeToMillis(local.withMinute(0).withSecond(0).withNano(0))
        val manager = try {
            context.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
        } catch (exception: Exception) {
            return 0
        }

        val totals = queryForegroundMillisByPackage(manager, context.packageName, hourStart, now)
        val packageManager = context.packageManager
        val byLabel = LinkedHashMap<String, Long>()
        for ((pkg, millis) in totals) {
            if (millis <= 0L) continue
            val label = appLabel(packageManager, pkg)
            byLabel[label] = (byLabel[label] ?: 0L) + millis
        }

        val elapsedMinutes = Math.max(1, ((now - hourStart) / 60000L).toInt())
        val rules = store.state.settings.activityRules
        var createdCount = 0
        for ((label, totalMillis) in byLabel) {
            val minutes = Math.min(elapsedMinutes, Math.max(1, Math.round(totalMillis / 60000.0).toInt()))
            if (minutes <= 0) continue
            val category = ActivityClassifier.classify(label, rules)
            val existing = store.state.activities.firstOrNull {
                !it.deleted && it.deviceId == store.device.deviceId && it.startedAt == hourStart && it.appName == label
            }
            if (existing != null) {
                val updatedMinutes = Math.max(existing.minutes, minutes)
                if (existing.minutes != updatedMinutes || existing.category != category) {
                    existing.minutes = updatedMinutes
                    existing.category = category
                    existing.updatedAt = now
                }
            } else {
                val record = ActivityRecord()
                record.deviceId = store.device.deviceId
                record.deviceName = store.device.deviceName
                record.appName = label
                record.category = category
                record.startedAt = hourStart
                record.minutes = minutes
                record.createdAt = now
                record.updatedAt = now
                store.state.activities.add(record)
                createdCount++
            }
        }
        store.device.lastActivitySampleAt = now
        return createdCount
    }

    private fun queryForegroundMillisByPackage(
        manager: UsageStatsManager,
        selfPackage: String,
        hourStart: Long,
        now: Long,
    ): Map<String, Long> {
        val totals = LinkedHashMap<String, Long>()
        val openSince = HashMap<String, Long>()
        val seenAny = HashSet<String>()
        val events = try {
            manager.queryEvents(hourStart, now)
        } catch (exception: Exception) {
            return totals
        } ?: return totals

        val event = UsageEvents.Event()
        while (events.hasNextEvent()) {
            events.getNextEvent(event)
            val type = event.eventType
            val pkg = event.packageName ?: continue
            val ts = event.timeStamp.coerceIn(hourStart, now)

            if (type == EVENT_SCREEN_NON_INTERACTIVE || type == EVENT_KEYGUARD_SHOWN) {
                for ((activePkg, start) in openSince) {
                    if (ts > start) totals[activePkg] = (totals[activePkg] ?: 0L) + (ts - start)
                }
                openSince.clear()
                continue
            }
            if (pkg == selfPackage || pkg == "com.android.systemui") continue

            when (type) {
                EVENT_RESUMED -> {
                    seenAny.add(pkg)
                    if (!openSince.containsKey(pkg)) openSince[pkg] = ts
                }
                EVENT_PAUSED -> {
                    val start = openSince.remove(pkg) ?: if (!seenAny.contains(pkg)) hourStart else null
                    seenAny.add(pkg)
                    if (start != null && ts > start) {
                        totals[pkg] = (totals[pkg] ?: 0L) + (ts - start)
                    }
                }
            }
        }
        for ((activePkg, start) in openSince) {
            if (now > start) totals[activePkg] = (totals[activePkg] ?: 0L) + (now - start)
        }
        return totals
    }

    /** Returns the foreground application label right now, using only recent usage events. Never persisted. */
    fun currentForegroundApp(context: Context, now: Long): String {
        if (!hasUsageAccess(context)) return ""
        val power = context.getSystemService(Context.POWER_SERVICE) as? android.os.PowerManager
        val keyguard = context.getSystemService(Context.KEYGUARD_SERVICE) as? android.app.KeyguardManager
        if (power?.isInteractive != true || keyguard?.isKeyguardLocked == true) return ""
        val manager = try {
            context.getSystemService(Context.USAGE_STATS_SERVICE) as UsageStatsManager
        } catch (exception: Exception) {
            return ""
        }
        val events = try {
            manager.queryEvents(now - 15L * 60L * 1000L, now)
        } catch (exception: Exception) {
            return ""
        } ?: return ""
        var lastPackage = ""
        var lastStamp = 0L
        val event = UsageEvents.Event()
        while (events.hasNextEvent()) {
            events.getNextEvent(event)
            if (event.timeStamp < lastStamp) continue
            if (event.eventType == UsageEvents.Event.MOVE_TO_FOREGROUND) {
                lastStamp = event.timeStamp
                lastPackage = event.packageName ?: ""
            } else if (event.eventType == UsageEvents.Event.MOVE_TO_BACKGROUND && event.packageName == lastPackage) {
                lastStamp = event.timeStamp
                lastPackage = ""
            }
        }
        if (lastPackage.isEmpty() || lastPackage == context.packageName || lastPackage == "com.android.systemui") return ""
        return appLabel(context.packageManager, lastPackage)
    }

    /** Returns distraction-classified minutes for one app label on this device in the current clock hour. */
    fun currentHourDistractionMinutesForApp(store: LocalStore, now: Long, appName: String): Int {
        if (appName.isBlank()) return 0
        val local = TimeUtil.millsToLocal(now)
        val hourStart = TimeUtil.dateTimeToMillis(local.withMinute(0).withSecond(0).withNano(0))
        return store.state.activities
            .filter {
                !it.deleted &&
                    it.deviceId == store.device.deviceId &&
                    it.startedAt == hourStart &&
                    it.category.equals("distraction", true) &&
                    it.appName.equals(appName, true)
            }
            .sumOf { Math.max(0, it.minutes) }
    }

    /** Returns distraction-classified minutes on this device in the current clock hour. */
    fun currentHourDistractionMinutes(store: LocalStore, now: Long): Int {
        val local = TimeUtil.millsToLocal(now)
        val hourStart = TimeUtil.dateTimeToMillis(local.withMinute(0).withSecond(0).withNano(0))
        return store.state.activities
            .filter {
                !it.deleted &&
                    it.deviceId == store.device.deviceId &&
                    it.startedAt == hourStart &&
                    it.category.equals("distraction", true)
            }
            .sumOf { Math.max(0, it.minutes) }
    }

    /** Top distraction app name in the current hour, or null. */
    fun topHourDistractionApp(store: LocalStore, now: Long): String? {
        val local = TimeUtil.millsToLocal(now)
        val hourStart = TimeUtil.dateTimeToMillis(local.withMinute(0).withSecond(0).withNano(0))
        return store.state.activities
            .filter {
                !it.deleted &&
                    it.deviceId == store.device.deviceId &&
                    it.startedAt == hourStart &&
                    it.category.equals("distraction", true) &&
                    it.minutes > 0
            }
            .maxByOrNull { it.minutes }?.appName
    }

    private fun appLabel(packageManager: PackageManager, packageName: String): String {
        return try {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(packageName, 0)).toString()
        } catch (exception: Exception) {
            packageName
        }
    }
}
