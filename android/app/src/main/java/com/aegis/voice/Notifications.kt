package com.aegis.voice

import android.app.AlarmManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import android.os.Handler
import android.os.Looper
import java.util.concurrent.atomic.AtomicBoolean

object NotificationHelper {
    private const val QUICK_CHANNEL = "aegis_quick_voice"
    private const val REMINDER_CHANNEL = "aegis_reminders"
    private const val ALERTS_CHANNEL = "aegis_alerts"
    private const val QUICK_NOTIFICATION_ID = 6101
    private const val BRIEFING_NOTIFICATION_ID = 6102
    private const val DISTRACTION_NOTIFICATION_ID = 6104
    private const val PROACTIVE_NOTIFICATION_ID = 6105

    fun showQuickVoice(context: Context) {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.createNotificationChannel(
            NotificationChannel(QUICK_CHANNEL, "Aegis quick voice", NotificationManager.IMPORTANCE_LOW).apply {
                setSound(null, null)
                setShowBadge(false)
            },
        )
        val launch = Intent(context, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP)
            .putExtra(MainActivity.EXTRA_START_VOICE, true)
        val pending = PendingIntent.getActivity(
            context,
            611,
            launch,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val action = Notification.Action.Builder(android.R.drawable.ic_btn_speak_now, "Speak", pending).build()
        val notification = Notification.Builder(context, QUICK_CHANNEL)
            .setSmallIcon(android.R.drawable.ic_btn_speak_now)
            .setContentTitle("Aegis")
            .setContentText("Tap Speak for a one-time push-to-talk command.")
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .addAction(action)
            .build()
        manager.notify(QUICK_NOTIFICATION_ID, notification)
    }

    fun cancelQuickVoice(context: Context) {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.cancel(QUICK_NOTIFICATION_ID)
    }

    fun showReminder(context: Context, task: TaskItem) {
        val dueText = if (task.dueAt > 0) "Due ${TimeUtil.formatDateTime(task.dueAt)}" else ""
        showMessage(context, REMINDER_CHANNEL, "Aegis reminders", "Aegis reminder", task.title, dueText, task.id.hashCode())
    }

    fun showBriefing(context: Context, briefing: Briefing) {
        val preview = briefing.text.lineSequence().firstOrNull { it.isNotBlank() } ?: briefing.title
        showMessage(context, REMINDER_CHANNEL, "Aegis reminders", "Aegis ${briefing.title}", preview, briefing.text, BRIEFING_NOTIFICATION_ID)
    }

    fun showDistractionAlert(context: Context, message: String) {
        showMessage(context, ALERTS_CHANNEL, "Aegis alerts", "Aegis distraction check", message, message, DISTRACTION_NOTIFICATION_ID)
    }

    fun showProactiveAlert(context: Context, title: String, message: String) {
        showMessage(context, ALERTS_CHANNEL, "Aegis alerts", title, message, message, PROACTIVE_NOTIFICATION_ID)
    }

    private fun showMessage(
        context: Context,
        channelId: String,
        channelName: String,
        title: String,
        shortText: String,
        bigText: String,
        id: Int,
    ) {
        val manager = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        manager.createNotificationChannel(
            NotificationChannel(channelId, channelName, NotificationManager.IMPORTANCE_DEFAULT).apply {
                setSound(null, null)
                enableVibration(false)
            },
        )
        val open = PendingIntent.getActivity(
            context,
            id,
            Intent(context, MainActivity::class.java),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val builder = Notification.Builder(context, channelId)
            .setSmallIcon(android.R.drawable.ic_dialog_info)
            .setContentTitle(title)
            .setContentText(shortText)
            .setContentIntent(open)
            .setAutoCancel(true)
        if (bigText.isNotBlank()) {
            builder.style = Notification.BigTextStyle().bigText(bigText)
        }
        manager.notify(id, builder.build())
    }
}

object ReminderScheduler {
    internal const val EXTRA_TASK_ID = "taskId"

    fun rescheduleAll(context: Context) {
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val (tasks, leadMinutes) = app.withState { store ->
            val lead = Math.max(0, store.state.settings.reminderLeadMinutes)
            val list = store.state.tasks.filter { it.isOpen && it.dueAt > 0 && it.reminderSentAt == 0L }.map { copy ->
                TaskItem().also { it.copyFrom(copy) }
            }
            list to lead
        }
        for (task in tasks) {
            schedule(context, task, leadMinutes, now)
        }
    }

    fun schedule(context: Context, task: TaskItem, leadMinutes: Int, now: Long = TimeUtil.now()) {
        if (!task.isOpen || task.dueAt <= 0L || task.reminderSentAt > 0L) return
        // Skip tasks that are more than 24 hours overdue to avoid firing storms on restore.
        if (task.dueAt < now - 86400000L) return
        val desired = task.dueAt - leadMinutes * 60000L
        val triggerAt = if (desired > now + 5000L) desired else if (task.dueAt > now + 5000L) now + 5000L else return
        val intent = Intent(context, ReminderReceiver::class.java).putExtra(EXTRA_TASK_ID, task.id)
        val pending = PendingIntent.getBroadcast(
            context,
            task.id.hashCode(),
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val alarms = context.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        } else {
            alarms.set(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        }
    }
}

object BriefingScheduler {
    private const val REQUEST_MORNING = 6103
    private const val REQUEST_EVENING = 6104
    private const val REQUEST_WEEKLY = 6105
    internal const val EXTRA_KIND = "briefingKind"

    fun schedule(context: Context) {
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val local = TimeUtil.millsToLocal(now)
        val todayDate = local.toLocalDate()
        val todayKey = TimeUtil.dateKey(todayDate)
        val (settings, device) = app.withState { store ->
            StateJson.settingsFromJson(StateJson.settingsToJson(store.state.settings)) to store.device.copy()
        }
        val alarms = context.getSystemService(Context.ALARM_SERVICE) as AlarmManager

        scheduleSlot(
            context, alarms, REQUEST_MORNING, BriefingKind.MORNING, settings.morningBriefingEnabled,
            settings.morningBriefingMinute, device.lastMorningBriefingDate == todayKey, local,
        )
        scheduleSlot(
            context, alarms, REQUEST_EVENING, BriefingKind.EVENING, settings.eveningBriefingEnabled,
            settings.eveningBriefingMinute, device.lastEveningBriefingDate == todayKey, local,
        )
        scheduleWeekly(
            context, alarms, REQUEST_WEEKLY, settings.weeklyBriefingEnabled,
            settings.weeklyBriefingDay, settings.weeklyBriefingMinute,
            device.lastWeeklyBriefingDate == todayKey, local,
        )
    }

    private fun scheduleSlot(
        context: Context,
        alarms: AlarmManager,
        requestCode: Int,
        kind: BriefingKind,
        enabled: Boolean,
        minuteOfDay: Int,
        deliveredToday: Boolean,
        nowLocal: java.time.LocalDateTime,
    ) {
        val intent = Intent(context, BriefingReceiver::class.java).putExtra(EXTRA_KIND, kind.name)
        val pending = PendingIntent.getBroadcast(
            context,
            requestCode,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        if (!enabled) {
            alarms.cancel(pending)
            return
        }
        val m = minuteOfDay.coerceIn(0, 1439)
        var next = nowLocal.toLocalDate().atTime(m / 60, m % 60)
        if (!next.isAfter(nowLocal) || deliveredToday) next = next.plusDays(1)
        val triggerAt = TimeUtil.dateTimeToMillis(next)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        } else {
            alarms.set(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        }
    }

    private fun scheduleWeekly(
        context: Context,
        alarms: AlarmManager,
        requestCode: Int,
        enabled: Boolean,
        isoWeekday: Int,
        minuteOfDay: Int,
        deliveredToday: Boolean,
        nowLocal: java.time.LocalDateTime,
    ) {
        val intent = Intent(context, BriefingReceiver::class.java).putExtra(EXTRA_KIND, BriefingKind.WEEKLY.name)
        val pending = PendingIntent.getBroadcast(
            context,
            requestCode,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        if (!enabled) {
            alarms.cancel(pending)
            return
        }
        val targetDay = isoWeekday.coerceIn(1, 7)
        val m = minuteOfDay.coerceIn(0, 1439)
        var date = nowLocal.toLocalDate()
        for (offset in 0..7) {
            val candidate = date.plusDays(offset.toLong())
            if (TimeUtil.isoWeekday(candidate) != targetDay) continue
            val at = candidate.atTime(m / 60, m % 60)
            if (at.isAfter(nowLocal) && !(offset == 0 && deliveredToday)) {
                val triggerAt = TimeUtil.dateTimeToMillis(at)
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
                    alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerAt, pending)
                } else {
                    alarms.set(AlarmManager.RTC_WAKEUP, triggerAt, pending)
                }
                return
            }
        }
    }
}

object ActivityCheckScheduler {
    private const val REQUEST_CODE = 6106
    private const val INTERVAL_MS = 15L * 60L * 1000L

    fun schedule(context: Context) {
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val triggerAt = app.withState { store ->
            val device = store.device
            val periodic = device.activityEnabled || store.state.settings.proactiveReminders
            val interval = if (device.activityEnabled && device.distractionInterventionsEnabled)
                minOf(INTERVAL_MS, device.distractionStage1Minutes * 60000L) else INTERVAL_MS
            val focusDeadline = when {
                device.focusState == "break" -> device.breakUntil
                device.focusState == "active" && device.focusOverrunAlertMinutes == 0 ->
                    now + (FocusCoach.clampFocusMinutes(device.focusPlannedMinutes) * 60000L -
                        FocusCoach.elapsedMs(device, now)).coerceAtLeast(0L) + 1L
                else -> 0L
            }
            when {
                focusDeadline > 0L && periodic -> minOf(now + interval, focusDeadline)
                focusDeadline > 0L -> focusDeadline
                periodic -> now + interval
                else -> 0L
            }
        }
        val intent = Intent(context, ActivityCheckReceiver::class.java)
        val pending = PendingIntent.getBroadcast(
            context,
            REQUEST_CODE,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val alarms = context.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        if (triggerAt == 0L) {
            alarms.cancel(pending)
            return
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        } else {
            alarms.set(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        }
    }
}

class ReminderReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        val taskId = intent.getStringExtra(ReminderScheduler.EXTRA_TASK_ID)
        if (taskId.isNullOrBlank()) {
            pending.finish()
            return
        }
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val (copy, device) = app.withState { store ->
            val task = store.state.tasks.firstOrNull { it.id == taskId && it.isOpen }
            val dev = store.device.copy()
            if (task == null || task.reminderSentAt > 0L) {
                null to dev
            } else {
                task.reminderSentAt = now
                task.updatedAt = now
                store.saveState()
                TaskItem().also { it.copyFrom(task) } to dev
            }
        }
        if (copy == null) {
            pending.finish()
            return
        }
        NotificationHelper.showReminder(context, copy)
        if (!device.speakReminders || AegisApp.isQuietHours(now, device) || device.speechMuted || device.volume == 0) {
            pending.finish()
            return
        }
        speakInBackground(context, device, "Reminder: ${copy.title}", pending::finish)
    }
}

class BriefingReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        val kindName = intent.getStringExtra(BriefingScheduler.EXTRA_KIND) ?: BriefingKind.MORNING.name
        val kind = try { BriefingKind.valueOf(kindName) } catch (exception: Exception) { BriefingKind.MORNING }
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val today = TimeUtil.dateKey(now)
        val (briefing, device) = app.withState { store ->
            val dev = store.device.copy()
            val alreadyDelivered = when (kind) {
                BriefingKind.MORNING -> store.device.lastMorningBriefingDate == today
                BriefingKind.EVENING -> store.device.lastEveningBriefingDate == today
                BriefingKind.WEEKLY -> store.device.lastWeeklyBriefingDate == today
            }
            val enabled = when (kind) {
                BriefingKind.MORNING -> store.state.settings.morningBriefingEnabled
                BriefingKind.EVENING -> store.state.settings.eveningBriefingEnabled
                BriefingKind.WEEKLY -> store.state.settings.weeklyBriefingEnabled
            }
            if (!enabled || alreadyDelivered) {
                null to dev
            } else {
                val generated = BriefingEngine.generate(store.state, now, kind)
                BriefingEngine.markDelivered(store.device, kind, now)
                store.saveDevice()
                generated to dev
            }
        }
        BriefingScheduler.schedule(context)
        if (briefing == null) {
            pending.finish()
            return
        }
        NotificationHelper.showBriefing(context, briefing)
        speakInBackground(context, device, briefing.spoken, pending::finish)
    }
}

class ActivityCheckReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        val app = AegisApp.get(context)
        val now = TimeUtil.now()
        val hourStart = TimeUtil.dateTimeToMillis(TimeUtil.millsToLocal(now).withMinute(0).withSecond(0).withNano(0))
        var distractionAlert: String? = null
        var restoreHome = false
        var speakDistraction = false
        var proactiveAlert: Pair<String, String>? = null
        var focusAlert: String? = null
        val device: DeviceSettings = app.withState { store ->
            var deviceDirty = false
            if (RecurrenceEngine.materialize(store.state, now, 7) > 0) store.saveState()
            if (StateQuery.pruneOldActivities(store.state, now) > 0) store.saveState()
            if (FocusCoach.autoResumeIfBreakEnded(store.device, now)) deviceDirty = true
            val overrun = FocusCoach.overrunCheck(store.state, store.device, now)
            if (overrun != null) {
                focusAlert = overrun.detail
                deviceDirty = true
            }
            if (store.device.activityEnabled) {
                val created = ActivityAndroid.sample(context, store, now)
                if (created >= 0) {
                    store.saveState()
                    store.saveDevice()
                    val foreground = ActivityAndroid.currentForegroundApp(context, now)
                    if (foreground.isNotBlank()) {
                        val baseCategory = ActivityClassifier.classify(foreground, store.state.settings.activityRules)
                        val minutes = ActivityAndroid.currentHourDistractionMinutesForApp(store, now, foreground)
                        val intervention = DistractionPolicy.evaluate(
                            store.state, store.device, now, foreground, "", baseCategory, minutes,
                        )
                        if (intervention.shouldAlert) {
                            distractionAlert = intervention.message
                            restoreHome = intervention.applyRestriction
                            speakDistraction = intervention.stage >= 3
                            deviceDirty = true
                        } else if (store.device.distractionStage != 0 && ActivityAndroid.currentHourDistractionMinutesForApp(store, now, store.device.lastDistractionApp) == 0) {
                            store.device.distractionStage = 0
                            deviceDirty = true
                        }
                    }
                }
            }
            if (store.state.settings.proactiveReminders) {
                val today = TimeUtil.dateKey(now)
                if (app.lastProactiveDate != today) {
                    val topRisk = RiskEngine.detectAll(store.state, now, 7).firstOrNull()
                    if (topRisk != null) {
                        app.lastProactiveDate = today
                        proactiveAlert = "Aegis heads-up" to topRisk.detail
                    }
                }
            }
            if (deviceDirty) {
                store.device.normalize()
                store.saveDevice()
            }
            store.device.copy()
        }
        ActivityCheckScheduler.schedule(context)
        if (restoreHome) {
            try {
                val home = Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME)
                    .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                context.startActivity(home)
            } catch (exception: Exception) { }
        }
        val spokenAlerts = mutableListOf<String>()
        if (distractionAlert != null) {
            NotificationHelper.showDistractionAlert(context, distractionAlert!!)
            if (speakDistraction) spokenAlerts.add(distractionAlert!!)
        }
        if (focusAlert != null) {
            NotificationHelper.showProactiveAlert(context, "Focus overrun", focusAlert!!)
            spokenAlerts.add(focusAlert!!)
        }
        if (proactiveAlert != null) {
            NotificationHelper.showProactiveAlert(context, proactiveAlert!!.first, proactiveAlert!!.second)
        }
        val secretarySignals = app.withState { store -> SecretaryEngine.scan(store.state, now, null) }
        app.dispatchSecretaryNotifications(secretarySignals, now)
        if (spokenAlerts.isNotEmpty() && device.speakReminders) {
            speakInBackground(context, device, spokenAlerts.joinToString(" "), pending::finish)
        } else {
            pending.finish()
        }
    }
}

/**
 * Independent scheduler for background LAN synchronization and Google Calendar synchronization.
 * Completely decoupled from [ActivityCheckScheduler] so disabling activity monitoring and proactive
 * reminders never stops automatic synchronization.
 */
object BackgroundSyncScheduler {
    private const val REQUEST_CODE = 6107
    private const val INTERVAL_MS = 15L * 60L * 1000L

    fun shouldRun(device: DeviceSettings): Boolean =
        device.autoSyncEnabled || (device.autoGoogleSyncEnabled && device.googleConnected)

    fun schedule(context: Context) {
        val app = AegisApp.get(context)
        val enabled = app.withState { shouldRun(it.device) }
        val intent = Intent(context, BackgroundSyncReceiver::class.java)
        val pending = PendingIntent.getBroadcast(
            context,
            REQUEST_CODE,
            intent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
        val alarms = context.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        if (!enabled) {
            alarms.cancel(pending)
            return
        }
        val triggerAt = System.currentTimeMillis() + INTERVAL_MS
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.M) {
            alarms.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        } else {
            alarms.set(AlarmManager.RTC_WAKEUP, triggerAt, pending)
        }
    }
}

class BackgroundSyncReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val pending = goAsync()
        val app = AegisApp.get(context)
        BackgroundSyncScheduler.schedule(context)
        val remaining = java.util.concurrent.atomic.AtomicInteger(2)
        val finished = { if (remaining.decrementAndGet() == 0) pending.finish() }
        app.runAutoSyncIfDue(finished)
        app.runAutoGoogleSyncIfDue(finished)
    }
}

private fun speakInBackground(
    context: Context,
    device: DeviceSettings,
    message: String,
    onFinished: () -> Unit,
) {
    if (message.isBlank() || AegisApp.isQuietHours(TimeUtil.now(), device) || device.speechMuted || device.volume == 0) {
        onFinished()
        return
    }
    val handler = Handler(Looper.getMainLooper())
    val completed = AtomicBoolean(false)
    var service: AndroidSpeechService? = null
    val finish = {
        if (completed.compareAndSet(false, true)) {
            handler.removeCallbacksAndMessages(null)
            service?.shutdown()
            onFinished()
        }
    }
    handler.postDelayed({ finish() }, 25000)
    // Give TTS a short moment to bind asynchronously before speaking.
    service = AndroidSpeechService(context.applicationContext)
    val secrets = AegisApp.get(context).withState { store ->
        LocalSecrets().apply {
            llmApiKey = store.secrets.llmApiKey
            transcriptionApiKey = store.secrets.transcriptionApiKey
        }
    }
    handler.postDelayed({
        if (!completed.get()) {
            service?.speak(message, device, userInitiated = false, onDone = finish, secrets = secrets)
        }
    }, 1200)
}

class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val action = intent.action
        if (action != Intent.ACTION_BOOT_COMPLETED && action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        val app = AegisApp.get(context)
        app.rescheduleAll()
        if (app.quickVoiceEnabled) {
            try { NotificationHelper.showQuickVoice(context) } catch (exception: Exception) { }
        }
    }
}
