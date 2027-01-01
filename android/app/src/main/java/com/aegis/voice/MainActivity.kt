package com.aegis.voice

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Typeface
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.speech.RecognitionListener
import android.speech.RecognizerIntent
import android.speech.SpeechRecognizer
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.view.inputmethod.EditorInfo
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.HorizontalScrollView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.TextView
import com.aegis.voice.UiStyle.dp
import java.io.ByteArrayOutputStream
import java.util.UUID
import java.util.concurrent.Executors

/**
 * Main Android screen for Aegis. Offline-first, zero mandatory cloud services, explicit push-to-talk only.
 * Mirrors all 8 Windows tabs: Now, Tasks, Projects & Goals, Calendar, Plan, Memory, Activity, Insights.
 */
class MainActivity : Activity() {
    private enum class Tab(val label: String) {
        NOW("Now"),
        TASKS("Tasks"),
        PROJECTS("Projects"),
        CALENDAR("Calendar"),
        PLAN("Plan"),
        MEMORY("Memory"),
        ACTIVITY("Activity"),
        INSIGHTS("Insights"),
    }

    private lateinit var app: AegisApp
    private lateinit var speech: AndroidSpeechService
    private val worker = Executors.newSingleThreadExecutor()
    private val dialogueWorker = Executors.newFixedThreadPool(2)
    private val transcript = mutableListOf<Triple<String, String, Int>>()
    private val conversation = ConversationSession()
    @Volatile private var conversationTurn = 0
    private val dialogueHistory = mutableListOf<DialogueMessage>()
    private var remoteSpeech: RemoteSpeech? = null
    private var followUpArmed = false
    private var voiceStarting = false
    private var voiceCapture = "Microphone off."
    private var voiceProvider = ""
    private var voiceMicrophone = "System default"
    private var voiceTranscript = ""
    private var voiceIntent = ""
    private var voiceTools = ""
    private var voiceError = ""
    private var transcriptionMs = 0L
    private var reasoningMs = 0L
    private var tone: android.media.ToneGenerator? = null
    private var lastSpokenReply = ""

    private lateinit var tabBar: LinearLayout
    private lateinit var contentContainer: LinearLayout
    private lateinit var statusView: TextView
    private var currentTab: Tab = Tab.NOW
    private var showCompletedTasks = false
    private var showTodayDetails = false
    private var showWeekDetails = false
    private var memoryQuery = ""
    private var recognizer: SpeechRecognizer? = null
    private var pendingPermissionAction: String? = null
    private var pendingBackupPassphrase: String? = null
    private var syncBusy = false
    private var googleBusy = false
    private var backupBusy = false
    private var pendingGoogleCalendarId: String = "primary"

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        app = AegisApp.get(this)
        speech = AndroidSpeechService(applicationContext)
        app.onSyncStatusChanged = { msg -> runOnUiThread { setStatus(msg) } }

        buildShell()
        addTranscript("Aegis", "Ready. Your data stays on this device unless you choose to sync. Microphone is off until you tap Push to talk.\n\nTry: add task revise notes tomorrow 5pm for 30 minutes; what should I work on now?; morning briefing; remember that I prefer deep work in the morning; help.", UiStyle.PRIMARY)
        if (app.withState { it.legacyMigrated }) {
            addTranscript("Aegis", "Migrated your previous Aegis tasks and voice settings into the shared offline store.", UiStyle.SUCCESS)
        }
        renderCurrentTab()
        if (app.quickVoiceEnabled && notificationsAllowed()) {
            NotificationHelper.showQuickVoice(this)
        }
        handleVoiceLaunchIntent()
        if (!app.withState { it.device.onboardingCompleted }) {
            window.decorView.post { showOnboarding() }
        }
    }

    private fun showOnboarding() {
        EntityDialogs.showOnboardingDialog(this, app, speech) {
            setStatus("Setup saved. You can change everything in Settings.")
            renderCurrentTab()
        }
    }

    override fun onNewIntent(intent: Intent?) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleVoiceLaunchIntent()
    }

    override fun onResume() {
        super.onResume()
        handleVoiceLaunchIntent()
        if (currentTab == Tab.ACTIVITY || currentTab == Tab.NOW) renderCurrentTab()
    }

    override fun onStop() {
        conversationTurn++
        followUpArmed = false
        stopRecognition()
        super.onStop()
    }

    override fun onDestroy() {
        app.onSyncStatusChanged = null
        stopRecognition()
        tone?.release()
        speech.shutdown()
        conversationTurn++
        dialogueWorker.shutdownNow()
        worker.shutdownNow()
        super.onDestroy()
    }

    private fun buildShell() {
        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setBackgroundColor(UiStyle.BG)
        }

        // Header bar
        val header = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
            setBackgroundColor(UiStyle.SURFACE)
            setPadding(dp(12), dp(10), dp(10), dp(8))
        }
        val titleCol = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL }
        titleCol.addView(TextView(this).apply {
            text = "Aegis"
            textSize = 20f
            setTextColor(UiStyle.TEXT)
            setTypeface(typeface, Typeface.BOLD)
        })
        titleCol.addView(UiStyle.muted(this, "Offline-first personal secretary", 11f))
        header.addView(titleCol, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        header.addView(UiStyle.primaryButton(this, "Speak") { requestVoiceInput() })
        header.addView(UiStyle.spacer(this, 6))
        header.addView(UiStyle.secondaryButton(this, "Quiet") {
            conversationTurn++
            followUpArmed = false
            stopRecognition()
            speech.stop()
            setStatus("Speech stopped.")
        })
        header.addView(UiStyle.spacer(this, 6))
        header.addView(UiStyle.secondaryButton(this, "Settings") { openSettings() })
        root.addView(header, UiStyle.matchWidth())

        // Tab bar
        tabBar = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            setBackgroundColor(UiStyle.SURFACE)
            setPadding(dp(8), dp(2), dp(8), dp(8))
        }
        val tabScroll = HorizontalScrollView(this).apply {
            isHorizontalScrollBarEnabled = false
            addView(tabBar)
        }
        root.addView(tabScroll, UiStyle.matchWidth())

        // Divider
        root.addView(View(this).apply {
            setBackgroundColor(UiStyle.BORDER)
            layoutParams = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1))
        })

        // Content area
        contentContainer = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(12), dp(10), dp(12), dp(16))
        }
        val scroll = ScrollView(this).apply { addView(contentContainer) }
        root.addView(scroll, LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1f))

        // Status footer
        statusView = TextView(this).apply {
            text = "Ready. Microphone is off."
            textSize = 11.5f
            setTextColor(UiStyle.MUTED)
            setBackgroundColor(UiStyle.SURFACE)
            maxLines = 2
            ellipsize = TextUtils.TruncateAt.END
            setPadding(dp(12), dp(6), dp(12), dp(8))
        }
        root.addView(View(this).apply {
            setBackgroundColor(UiStyle.BORDER)
            layoutParams = LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(1))
        })
        root.addView(statusView, UiStyle.matchWidth())
        setContentView(root)
        rebuildTabBar()
    }

    private fun rebuildTabBar() {
        tabBar.removeAllViews()
        for (tab in Tab.values()) {
            val selected = tab == currentTab
            val chip = TextView(this).apply {
                text = tab.label
                textSize = 13f
                setTypeface(typeface, if (selected) Typeface.BOLD else Typeface.NORMAL)
                setTextColor(if (selected) 0xFFFFFFFF.toInt() else UiStyle.TEXT)
                background = UiStyle.cardBg(
                    if (selected) UiStyle.PRIMARY else UiStyle.NEUTRAL_BG,
                    if (selected) UiStyle.PRIMARY else UiStyle.BORDER,
                    16f,
                    this@MainActivity,
                )
                setPadding(dp(12), dp(6), dp(12), dp(6))
                setOnClickListener {
                    currentTab = tab
                    rebuildTabBar()
                    renderCurrentTab()
                }
            }
            val lp = LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
                rightMargin = dp(6)
            }
            tabBar.addView(chip, lp)
        }
    }

    private fun renderCurrentTab() {
        contentContainer.removeAllViews()
        when (currentTab) {
            Tab.NOW -> renderNowTab()
            Tab.TASKS -> renderTasksTab()
            Tab.PROJECTS -> renderProjectsTab()
            Tab.CALENDAR -> renderCalendarTab()
            Tab.PLAN -> renderPlanTab()
            Tab.MEMORY -> renderMemoryTab()
            Tab.ACTIVITY -> renderActivityTab()
            Tab.INSIGHTS -> renderInsightsTab()
        }
    }

    // ------------------------------------------------------------------ Now tab

    private fun renderNowTab() {
        val now = TimeUtil.now()
        val snapshot = app.withState { store -> NowBriefing.build(store.state, store.device, now) }

        val focus = snapshot.focus
        val focusCard = UiStyle.card(this, UiStyle.PRIMARY_SOFT, UiStyle.BORDER)
        focusCard.addView(UiStyle.badge(this, "DO THIS NOW", UiStyle.PRIMARY, UiStyle.NEUTRAL_BG))
        focusCard.addView(UiStyle.spacer(this, 0, 6))
        focusCard.addView(UiStyle.heading(this, snapshot.doThisNow.title, 19f))
        fun minutesLeft(milliseconds: Long): Long = (milliseconds + 59999L) / 60000L
        fun focusTime(status: FocusStatus): String = when {
            status.state == "active" && status.isOverrun ->
                "Overrun • ${minutesLeft(status.elapsedMs - status.plannedMinutes * 60000L)} min past plan"
            status.state == "active" -> "${minutesLeft(status.remainingMs)} min left"
            status.state == "break" && status.breakRemainingMs == 0L -> "Break finished"
            status.state == "break" -> "Break • ${minutesLeft(status.breakRemainingMs)} min left"
            status.state == "paused" -> "Paused • ${minutesLeft(status.remainingMs)} min left"
            snapshot.doThisNow.minutes > 0 -> "About ${snapshot.doThisNow.minutes} min remaining"
            else -> ""
        }
        val timeLine = focusTime(focus)
        if (timeLine.isNotEmpty()) {
            focusCard.addView(UiStyle.spacer(this, 0, 3))
            val timerLabel = UiStyle.body(this, timeLine, if (focus.isOverrun) UiStyle.WARN else UiStyle.PRIMARY, 14f)
            focusCard.addView(timerLabel)
            if (focus.state == "active" || focus.state == "break") {
                timerLabel.postDelayed(object : Runnable {
                    override fun run() {
                        if (!timerLabel.isAttachedToWindow || timerLabel.windowVisibility != View.VISIBLE) return
                        val status = app.withState { FocusCoach.status(it.device, TimeUtil.now()) }
                        timerLabel.text = focusTime(status)
                        timerLabel.setTextColor(if (status.isOverrun) UiStyle.WARN else UiStyle.PRIMARY)
                        timerLabel.postDelayed(this, 10000L)
                    }
                }, 10000L)
            }
        }
        if (snapshot.doThisNow.detail.isNotBlank()) {
            focusCard.addView(UiStyle.spacer(this, 0, 3))
            focusCard.addView(UiStyle.body(this, snapshot.doThisNow.detail, UiStyle.TEXT, 12.5f))
        }
        focusCard.addView(UiStyle.spacer(this, 0, 8))
        val focusButtons = HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false }
        val focusRow = UiStyle.row(this)
        when (focus.state) {
            "active" -> {
                focusRow.addView(UiStyle.secondaryButton(this, "Pause") { focusAction("pause") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "Take 5-min break") { focusAction("break") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.primaryButton(this, "Complete focus") { focusAction("complete") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.dangerButton(this, "Cancel") { focusAction("cancel") })
            }
            "paused" -> {
                focusRow.addView(UiStyle.primaryButton(this, "Resume") { focusAction("resume") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "Take 5-min break") { focusAction("break") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "Complete focus") { focusAction("complete") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.dangerButton(this, "Cancel") { focusAction("cancel") })
            }
            "break" -> {
                focusRow.addView(UiStyle.primaryButton(this, "Resume now") { focusAction("resume") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "Complete session") { focusAction("complete") })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.dangerButton(this, "Cancel") { focusAction("cancel") })
            }
            else -> {
                val taskTitle = if (snapshot.doThisNow.kind == "task") snapshot.doThisNow.title else ""
                focusRow.addView(UiStyle.primaryButton(this, "Start focus (25 min)") { focusAction("start", taskTitle, 25) })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "15 min") { focusAction("start", taskTitle, 15) })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "45 min") { focusAction("start", taskTitle, 45) })
                focusRow.addView(UiStyle.spacer(this, 6))
                focusRow.addView(UiStyle.secondaryButton(this, "Take 5-min break") { focusAction("break") })
            }
        }
        focusButtons.addView(focusRow)
        focusCard.addView(focusButtons)
        contentContainer.addView(focusCard, UiStyle.matchWidth(10, this))

        // 2. NEXT COMMITMENT — what, when and preparation.
        val nextCard = UiStyle.card(this)
        nextCard.addView(UiStyle.badge(this, "NEXT COMMITMENT", UiStyle.MUTED, UiStyle.NEUTRAL_BG))
        nextCard.addView(UiStyle.spacer(this, 0, 5))
        nextCard.addView(UiStyle.heading(this, snapshot.nextCommitment.title, 15.5f))
        if (snapshot.nextCommitment.time.isNotBlank()) nextCard.addView(UiStyle.body(this, snapshot.nextCommitment.time, UiStyle.PRIMARY, 13f))
        nextCard.addView(UiStyle.muted(this, snapshot.nextCommitment.detail, 12.5f))
        contentContainer.addView(nextCard, UiStyle.matchWidth(8, this))

        // 3. PRESSING ISSUES — top warnings only.
        if (snapshot.pressingIssues.isNotEmpty()) {
            val issuesCard = UiStyle.card(this, UiStyle.WARN_BG, UiStyle.WARN)
            issuesCard.addView(UiStyle.badge(this, "PRESSING ISSUES", UiStyle.WARN, UiStyle.NEUTRAL_BG))
            for (issue in snapshot.pressingIssues.take(3)) {
                issuesCard.addView(UiStyle.spacer(this, 0, 5))
                issuesCard.addView(UiStyle.body(this, issue.title, UiStyle.WARN, 13.5f))
                issuesCard.addView(UiStyle.muted(this, issue.detail, 12f))
            }
            contentContainer.addView(issuesCard, UiStyle.matchWidth(8, this))
        }

        // 5. TODAY — expandable remaining schedule.
        val todayCard = UiStyle.card(this)
        val todayHead = UiStyle.row(this)
        todayHead.addView(UiStyle.heading(this, "Today (${snapshot.todayItems.size})", 15f), LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        todayHead.addView(UiStyle.secondaryButton(this, if (showTodayDetails) "Hide" else "Show") {
            showTodayDetails = !showTodayDetails
            renderCurrentTab()
        })
        todayCard.addView(todayHead)
        if (showTodayDetails) {
            if (snapshot.todayItems.isEmpty()) {
                todayCard.addView(UiStyle.muted(this, "Nothing else scheduled today."))
            } else {
                for (item in snapshot.todayItems) {
                    todayCard.addView(UiStyle.spacer(this, 0, 4))
                    todayCard.addView(UiStyle.body(this, item.title, UiStyle.TEXT, 13f))
                    todayCard.addView(UiStyle.muted(this, item.detail, 11.5f))
                }
            }
        } else if (snapshot.todayItems.isNotEmpty()) {
            todayCard.addView(UiStyle.muted(this, "Next: " + snapshot.todayItems.first().title + " — " + snapshot.todayItems.first().detail, 12f))
        }
        contentContainer.addView(todayCard, UiStyle.matchWidth(8, this))

        // 6. THIS WEEK — expandable workload and upcoming deadlines.
        val weekCard = UiStyle.card(this)
        val weekHead = UiStyle.row(this)
        weekHead.addView(UiStyle.heading(this, "This week", 15f), LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        weekHead.addView(UiStyle.secondaryButton(this, if (showWeekDetails) "Hide" else "Show") {
            showWeekDetails = !showWeekDetails
            renderCurrentTab()
        })
        weekCard.addView(weekHead)
        weekCard.addView(UiStyle.body(this, snapshot.weekly.message, UiStyle.TEXT, 13.5f))
        if (showWeekDetails) {
            for (item in snapshot.thisWeekItems) {
                weekCard.addView(UiStyle.spacer(this, 0, 4))
                weekCard.addView(UiStyle.body(this, item.title, UiStyle.TEXT, 13f))
                weekCard.addView(UiStyle.muted(this, item.detail, 11.5f))
            }
        } else if (snapshot.thisWeekItems.isNotEmpty()) {
            weekCard.addView(UiStyle.muted(this, snapshot.thisWeekItems.first().detail, 12f))
        }
        contentContainer.addView(weekCard, UiStyle.matchWidth(10, this))

        // Command input bar
        val inputCard = UiStyle.card(this)
        val input = UiStyle.textField(this, "Type a command or question…").apply {
            imeOptions = EditorInfo.IME_ACTION_SEND
        }
        input.setOnEditorActionListener { _, actionId, _ ->
            if (actionId == EditorInfo.IME_ACTION_SEND) {
                runCommand(input.text.toString(), fromVoice = false)
                input.text.clear()
                true
            } else false
        }
        inputCard.addView(input, UiStyle.matchWidth(6, this))
        val btnRow = UiStyle.row(this)
        btnRow.addView(UiStyle.primaryButton(this, "Run") {
            runCommand(input.text.toString(), fromVoice = false)
            input.text.clear()
        })
        btnRow.addView(UiStyle.spacer(this, 6))
        btnRow.addView(UiStyle.secondaryButton(this, "Push to talk") { requestVoiceInput() })
        btnRow.addView(UiStyle.spacer(this, 6))
        btnRow.addView(UiStyle.secondaryButton(this, "Ask AI") {
            val q = input.text.toString().trim()
            if (q.isEmpty()) {
                UiStyle.info(this, "Ask AI", "Type a question first. Optional AI must be enabled in Settings.")
            } else {
                input.text.clear()
                addTranscript("You", q, UiStyle.MUTED)
                askAi(q, speakReply = false)
            }
        })
        inputCard.addView(btnRow)
        contentContainer.addView(inputCard, UiStyle.matchWidth(10, this))

        // Quick actions strip
        val actionsScroll = HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false }
        val actionsRow = UiStyle.row(this)
        actionsRow.addView(UiStyle.secondaryButton(this, "Read reply") { speakConversation(lastSpokenReply) })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Voice diagnostics") { showVoiceDiagnostics() })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Edit transcript") {
            if (voiceTranscript.isNotBlank()) {
                stopRecognition()
                followUpArmed = false
                showVoiceConfirmDialog(listOf(voiceTranscript), null, voiceProvider)
            }
        })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Morning") { showBriefing(BriefingKind.MORNING) })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Evening") { showBriefing(BriefingKind.EVENING) })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Weekly") { showBriefing(BriefingKind.WEEKLY) })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Sync now") { syncNow() })
        actionsRow.addView(UiStyle.spacer(this, 6))
        actionsRow.addView(UiStyle.secondaryButton(this, "Import roadmap") { startImportRoadmap() })
        actionsScroll.addView(actionsRow)
        contentContainer.addView(actionsScroll, UiStyle.matchWidth(10, this))

        // Transcript
        contentContainer.addView(UiStyle.heading(this, "Conversation", 14.5f))
        for ((speaker, message, color) in transcript.asReversed().take(20)) {
            val card = UiStyle.card(this)
            card.addView(TextView(this).apply {
                text = speaker
                textSize = 11.5f
                setTextColor(color)
                setTypeface(typeface, Typeface.BOLD)
            })
            card.addView(UiStyle.spacer(this, 0, 2))
            card.addView(UiStyle.body(this, message, UiStyle.TEXT, 13f))
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    private fun focusAction(action: String, taskTitle: String = "", minutes: Int = 25) {
        val message = app.withState { store ->
            val now = TimeUtil.now()
            val msg = when (action) {
                "start" -> {
                    var title = taskTitle.trim()
                    var taskId = ""
                    if (title.isNotEmpty()) {
                        val match = StateQuery.openTasks(store.state).firstOrNull { it.title.equals(title, ignoreCase = true) }
                        if (match != null) { taskId = match.id; title = match.title }
                    }
                    FocusCoach.start(store.device, title, taskId, minutes, now)
                }
                "pause" -> FocusCoach.pause(store.device, now)
                "resume" -> FocusCoach.resume(store.device, now)
                "break" -> FocusCoach.takeBreak(store.device, 5, now)
                "complete" -> FocusCoach.complete(store.state, store.device, now)
                "cancel" -> FocusCoach.cancel(store.device)
                else -> "No focus action."
            }
            store.device.normalize()
            store.saveDevice()
            if (action == "complete") store.saveState()
            msg
        }
        addTranscript("Aegis", message, UiStyle.TEXT)
        setStatus(message)
        lastSpokenReply = conversationSpeech(message)
        speakConversation(lastSpokenReply)
        if (action == "complete") app.rescheduleAll()
        else ActivityCheckScheduler.schedule(this)
        renderCurrentTab()
    }

    // ------------------------------------------------------------------ Tasks tab

    private fun renderTasksTab() {
        val topRow = UiStyle.row(this)
        topRow.addView(UiStyle.primaryButton(this, "+ New task") {
            val snapshot = app.snapshotState()
            EntityDialogs.showTaskEditor(this, snapshot, null) { task, _ ->
                app.withState { store ->
                    store.state.tasks.add(task)
                    store.saveState()
                }
                app.rescheduleAll()
                setStatus("Added task '${task.title}'.")
                renderCurrentTab()
            }
        })
        topRow.addView(UiStyle.spacer(this, 6))
        topRow.addView(UiStyle.secondaryButton(this, "+ Series") {
            EntityDialogs.showSeriesEditor(this) { series ->
                app.withState { store ->
                    store.state.recurringSeries.add(series)
                    RecurrenceEngine.materialize(store.state, TimeUtil.now(), 7)
                    store.saveState()
                }
                app.rescheduleAll()
                setStatus("Created recurring series '${series.title}'.")
                renderCurrentTab()
            }
        })
        topRow.addView(UiStyle.spacer(this, 10))
        topRow.addView(CheckBox(this).apply {
            text = "Show completed"
            isChecked = showCompletedTasks
            setOnCheckedChangeListener { _, checked ->
                showCompletedTasks = checked
                renderCurrentTab()
            }
        })
        contentContainer.addView(topRow, UiStyle.matchWidth(10, this))

        val now = TimeUtil.now()
        val rows: List<Triple<TaskItem, PriorityBreakdown, String>> = app.withState { store ->
            store.state.tasks
                .filter { !it.deleted && (showCompletedTasks || it.isOpen) }
                .map { t ->
                    Triple(t, PriorityEngine.explain(store.state, t, now), StateQuery.projectTitle(store.state, t.projectId))
                }
                .sortedWith(compareByDescending<Triple<TaskItem, PriorityBreakdown, String>> { it.first.isOpen }
                    .thenByDescending { it.second.score }
                    .thenBy { if (it.first.dueAt > 0) it.first.dueAt else Long.MAX_VALUE })
        }

        if (rows.isEmpty()) {
            contentContainer.addView(UiStyle.muted(this, "No tasks yet. Tap + New task or use Speak."))
            return
        }
        for ((task, priority, projectTitle) in rows) {
            val card = UiStyle.card(this)
            val head = UiStyle.row(this)
            head.addView(TextView(this).apply {
                text = task.title
                textSize = 14.5f
                setTextColor(if (task.isOpen) UiStyle.TEXT else UiStyle.MUTED)
                setTypeface(typeface, Typeface.BOLD)
            }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            val (fg, bg) = when (priority.label) {
                "Critical" -> UiStyle.DANGER to UiStyle.DANGER_BG
                "High" -> UiStyle.WARN to UiStyle.WARN_BG
                "Done" -> UiStyle.SUCCESS to UiStyle.SUCCESS_BG
                else -> UiStyle.PRIMARY to UiStyle.PRIMARY_SOFT
            }
            head.addView(UiStyle.badge(this, if (task.isOpen) "${priority.label} (${Math.round(priority.score)})" else task.status, fg, bg))
            card.addView(head)

            val meta = mutableListOf<String>()
            if (task.dueAt > 0) meta.add("Due ${TimeUtil.formatDateTime(task.dueAt)}")
            if (projectTitle.isNotEmpty()) meta.add("Project: $projectTitle")
            if (task.estimateMinutes > 0) meta.add("${task.estimateMinutes} min")
            if (task.recurrence.isNotEmpty()) meta.add("Repeats ${RecurrenceRules.describe(task.recurrence)}")
            if (meta.isNotEmpty()) {
                card.addView(UiStyle.spacer(this, 0, 3))
                card.addView(UiStyle.muted(this, meta.joinToString(" • ")))
            }
            card.addView(UiStyle.spacer(this, 0, 6))
            val actions = UiStyle.row(this)
            if (task.isOpen) {
                actions.addView(UiStyle.secondaryButton(this, "Done") {
                    UiStyle.confirm(this, "Complete task", "Mark “${task.title}” complete?", "Done") {
                        app.withState { store ->
                            val target = store.state.tasks.firstOrNull { it.id == task.id } ?: return@withState
                            val tNow = TimeUtil.now()
                            target.status = "done"
                            target.completedAt = tNow
                            target.updatedAt = tNow
                            if (target.recurrence.isNotEmpty()) {
                                val nextDue = RecurrenceRules.nextDue(target.dueAt, target.recurrence)
                                if (nextDue > 0) {
                                    val clone = TaskItem().apply {
                                        title = target.title
                                        notes = target.notes
                                        projectId = target.projectId
                                        goalId = target.goalId
                                        importance = target.importance
                                        estimateMinutes = target.estimateMinutes
                                        dueAt = nextDue
                                        recurrence = target.recurrence
                                        energy = target.energy
                                        tags = target.tags.toMutableList()
                                        source = "recurrence"
                                        createdAt = tNow
                                        updatedAt = tNow
                                    }
                                    store.state.tasks.add(clone)
                                }
                            }
                            store.saveState()
                        }
                        app.rescheduleAll()
                        renderCurrentTab()
                    }
                })
                actions.addView(UiStyle.spacer(this, 6))
                actions.addView(UiStyle.secondaryButton(this, "Log work") {
                    EntityDialogs.showLogWorkDialog(this, task.title) { minutes, note ->
                        app.withState { store ->
                            CommandProcessor.logManualProgress(store.state, "task", task.id, minutes, note, TimeUtil.now(), "manual")
                            store.saveState()
                        }
                        setStatus("Logged $minutes min on '${task.title}'.")
                        renderCurrentTab()
                    }
                })
                actions.addView(UiStyle.spacer(this, 6))
            }
            actions.addView(UiStyle.secondaryButton(this, "Edit") {
                val snapshot = app.snapshotState()
                val editable = snapshot.tasks.firstOrNull { it.id == task.id } ?: return@secondaryButton
                EntityDialogs.showTaskEditor(this, snapshot, editable) { updated, deleted ->
                    app.withState { store ->
                        val target = store.state.tasks.firstOrNull { it.id == updated.id }
                        if (target != null) target.copyFrom(updated)
                        store.saveState()
                    }
                    app.rescheduleAll()
                    setStatus(if (deleted) "Deleted '${updated.title}'." else "Updated '${updated.title}'.")
                    renderCurrentTab()
                }
            })
            card.addView(actions)
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Projects & Goals tab

    private fun renderProjectsTab() {
        val topRow = UiStyle.row(this)
        topRow.addView(UiStyle.primaryButton(this, "+ Project") {
            val snapshot = app.snapshotState()
            EntityDialogs.showProjectEditor(this, snapshot, null) { project, _ ->
                app.withState { store ->
                    store.state.projects.add(project)
                    store.saveState()
                }
                renderCurrentTab()
            }
        })
        topRow.addView(UiStyle.spacer(this, 8))
        topRow.addView(UiStyle.secondaryButton(this, "+ Goal") {
            EntityDialogs.showGoalEditor(this, null) { goal, _ ->
                app.withState { store ->
                    store.state.goals.add(goal)
                    store.saveState()
                }
                renderCurrentTab()
            }
        })
        contentContainer.addView(topRow, UiStyle.matchWidth(10, this))

        val now = TimeUtil.now()
        val (projects, goals) = app.withState { store ->
            val pList = store.state.projects.filter { !it.deleted }.sortedByDescending { it.isActive }.map { p ->
                val open = store.state.tasks.count { it.isOpen && it.projectId == p.id }
                val last = RiskEngine.latestProjectActivity(store.state, p)
                val idle = if (last > 0) TimeUtil.daysBetween(last, now).toInt() else 0
                val meta = "Status: ${p.status} • Importance ${p.importance}/5 • $open open task(s)" +
                    (if (p.deadline > 0) " • Due ${TimeUtil.formatDate(p.deadline)}" else "") +
                    (if (p.isActive && idle >= store.state.settings.neglectDays) " • Idle ${idle}d" else "")
                p to meta
            }
            val gList = store.state.goals.filter { !it.deleted }.sortedByDescending { it.isActive }
            pList to gList
        }

        contentContainer.addView(UiStyle.heading(this, "Projects (${projects.size})", 15f))
        if (projects.isEmpty()) contentContainer.addView(UiStyle.muted(this, "No projects yet."))
        for ((project, meta) in projects) {
            val card = UiStyle.card(this)
            card.addView(UiStyle.heading(this, project.title, 14.5f))
            card.addView(UiStyle.muted(this, meta))
            if (project.description.isNotBlank()) card.addView(UiStyle.body(this, project.description, UiStyle.TEXT, 12.5f))
            card.addView(UiStyle.spacer(this, 0, 6))
            val actions = UiStyle.row(this)
            if (project.isActive) {
                actions.addView(UiStyle.secondaryButton(this, "Log work") {
                    EntityDialogs.showLogWorkDialog(this, project.title) { minutes, note ->
                        app.withState { store ->
                            CommandProcessor.logManualProgress(store.state, "project", project.id, minutes, note, TimeUtil.now(), "manual")
                            store.saveState()
                        }
                        renderCurrentTab()
                    }
                })
                actions.addView(UiStyle.spacer(this, 6))
            }
            actions.addView(UiStyle.secondaryButton(this, "Edit") {
                val snapshot = app.snapshotState()
                val editable = snapshot.projects.firstOrNull { it.id == project.id } ?: return@secondaryButton
                EntityDialogs.showProjectEditor(this, snapshot, editable) { updated, _ ->
                    app.withState { store ->
                        val target = store.state.projects.firstOrNull { it.id == updated.id }
                        if (target != null) {
                            target.title = updated.title; target.description = updated.description
                            target.goalId = updated.goalId; target.importance = updated.importance
                            target.deadline = updated.deadline; target.status = updated.status
                            target.deleted = updated.deleted; target.updatedAt = updated.updatedAt
                        }
                        store.saveState()
                    }
                    renderCurrentTab()
                }
            })
            card.addView(actions)
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }

        contentContainer.addView(UiStyle.heading(this, "Goals (${goals.size})", 15f))
        if (goals.isEmpty()) contentContainer.addView(UiStyle.muted(this, "No goals yet."))
        for (goal in goals) {
            val card = UiStyle.card(this)
            card.addView(UiStyle.heading(this, goal.title, 14.5f))
            val meta = "Status: ${goal.status} • Importance ${goal.importance}/5" +
                (if (goal.horizon.isNotBlank()) " • ${goal.horizon}" else "") +
                (if (goal.targetDate > 0) " • Target ${TimeUtil.formatDate(goal.targetDate)}" else "")
            card.addView(UiStyle.muted(this, meta))
            if (goal.description.isNotBlank()) card.addView(UiStyle.body(this, goal.description, UiStyle.TEXT, 12.5f))
            card.addView(UiStyle.spacer(this, 0, 6))
            card.addView(UiStyle.secondaryButton(this, "Edit") {
                val snapshot = app.snapshotState()
                val editable = snapshot.goals.firstOrNull { it.id == goal.id } ?: return@secondaryButton
                EntityDialogs.showGoalEditor(this, editable) { updated, _ ->
                    app.withState { store ->
                        val target = store.state.goals.firstOrNull { it.id == updated.id }
                        if (target != null) {
                            target.title = updated.title; target.description = updated.description
                            target.horizon = updated.horizon; target.importance = updated.importance
                            target.targetDate = updated.targetDate; target.status = updated.status
                            target.deleted = updated.deleted; target.updatedAt = updated.updatedAt
                        }
                        store.saveState()
                    }
                    renderCurrentTab()
                }
            })
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Calendar tab

    private fun renderCalendarTab() {
        val (googleStatus, events, connected) = app.withState { store ->
            val conn = store.device.googleConnected
            val last = if (store.device.lastGoogleSyncAt > 0) "Last synced ${TimeUtil.formatDateTime(store.device.lastGoogleSyncAt)}" else "Not synced yet"
            val status = if (conn) "Google Calendar connected (read-only). $last" else "Google Calendar not connected. Configure OAuth Client ID/Secret in Settings."
            val from = TimeUtil.now() - 86400000L
            val evs = store.state.events.filter { !it.deleted && it.endAt >= from }.sortedBy { it.startAt }
            Triple(status, evs, conn)
        }

        val actionScroll = HorizontalScrollView(this).apply { isHorizontalScrollBarEnabled = false }
        val actionRow = UiStyle.row(this)
        actionRow.addView(UiStyle.primaryButton(this, "+ Event") {
            EntityDialogs.showEventEditor(this, null) { item, _ ->
                app.withState { store ->
                    store.state.events.add(item)
                    store.saveState()
                }
                renderCurrentTab()
            }
        })
        actionRow.addView(UiStyle.spacer(this, 6))
        actionRow.addView(UiStyle.secondaryButton(this, if (connected) "Sync Google" else "Connect Google") {
            if (connected) syncGoogle() else connectGoogle()
        })
        if (connected) {
            actionRow.addView(UiStyle.spacer(this, 6))
            actionRow.addView(UiStyle.dangerButton(this, "Disconnect") {
                UiStyle.confirm(this, "Disconnect Google", "Keep imported events locally and clear Google tokens?", "Disconnect") {
                    app.withState { store ->
                        store.device.googleConnected = false
                        store.secrets.googleAccessToken = ""
                        store.secrets.googleRefreshToken = ""
                        store.secrets.googleTokenExpiresAt = 0L
                        store.saveDevice()
                        store.saveSecrets()
                    }
                    renderCurrentTab()
                }
            })
        }
        actionScroll.addView(actionRow)
        contentContainer.addView(actionScroll, UiStyle.matchWidth(8, this))
        contentContainer.addView(UiStyle.muted(this, googleStatus), UiStyle.matchWidth(10, this))

        if (events.isEmpty()) {
            contentContainer.addView(UiStyle.muted(this, "No upcoming events."))
            return
        }
        for (ev in events.take(50)) {
            val card = UiStyle.card(this)
            val head = UiStyle.row(this)
            head.addView(TextView(this).apply {
                text = ev.title
                textSize = 14.5f
                setTextColor(UiStyle.TEXT)
                setTypeface(typeface, Typeface.BOLD)
            }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            head.addView(UiStyle.badge(this, if (ev.source == "google") "Google" else "Manual", UiStyle.PRIMARY, UiStyle.PRIMARY_SOFT))
            card.addView(head)
            val whenText = if (ev.allDay) "All day • ${TimeUtil.formatDate(ev.startAt)}" else "${TimeUtil.formatDateTime(ev.startAt)} – ${TimeUtil.formatTime(ev.endAt)}"
            card.addView(UiStyle.muted(this, whenText + (if (ev.busy) " • Busy" else " • Free")))
            if (ev.source != "google") {
                card.addView(UiStyle.spacer(this, 0, 6))
                card.addView(UiStyle.secondaryButton(this, "Edit") {
                    val snapshot = app.snapshotState()
                    val editable = snapshot.events.firstOrNull { it.id == ev.id } ?: return@secondaryButton
                    EntityDialogs.showEventEditor(this, editable) { updated, _ ->
                        app.withState { store ->
                            val target = store.state.events.firstOrNull { it.id == updated.id }
                            if (target != null) {
                                target.title = updated.title; target.notes = updated.notes
                                target.startAt = updated.startAt; target.endAt = updated.endAt
                                target.allDay = updated.allDay; target.busy = updated.busy
                                target.deleted = updated.deleted; target.updatedAt = updated.updatedAt
                            }
                            store.saveState()
                        }
                        renderCurrentTab()
                    }
                })
            }
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Plan tab

    private fun renderPlanTab() {
        val plan: PlanResult = app.withState { store -> CapacityEngine.buildPlan(store.state, TimeUtil.now(), 7) }
        val summaryCard = UiStyle.card(this, UiStyle.PRIMARY_SOFT)
        summaryCard.addView(UiStyle.heading(this, "7-day capacity plan", 15.5f))
        summaryCard.addView(UiStyle.body(this, "Free capacity: ${plan.totalAvailableMinutes} min • Due within 7d: ${plan.totalDueMinutes} min • Planned: ${plan.totalPlannedMinutes} min"))
        contentContainer.addView(summaryCard, UiStyle.matchWidth(10, this))

        for (day in plan.days) {
            val card = UiStyle.card(this)
            val pct = Math.round(day.loadRatio * 100)
            card.addView(UiStyle.heading(this, "${TimeUtil.formatDate(day.date)} — ${day.plannedMinutes}/${day.availableMinutes} min ($pct%)", 14f))
            if (day.eventSummaries.isNotEmpty()) {
                card.addView(UiStyle.muted(this, "Events: " + day.eventSummaries.joinToString("; ")))
            }
            if (day.items.isEmpty()) {
                card.addView(UiStyle.muted(this, "No tasks allocated."))
            } else {
                for (item in day.items) {
                    card.addView(UiStyle.body(this, "• ${TimeUtil.formatMinuteOfDay(item.startMinute)}–${TimeUtil.formatMinuteOfDay(item.endMinute)}  ${item.title} (${item.minutes}m, ${item.priorityLabel})", UiStyle.TEXT, 13f))
                }
            }
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }

        if (plan.unscheduled.isNotEmpty()) {
            val warnCard = UiStyle.card(this, UiStyle.WARN_BG, UiStyle.WARN)
            warnCard.addView(UiStyle.heading(this, "Unscheduled / at risk (${plan.unscheduled.size})", 14.5f))
            for (u in plan.unscheduled.take(15)) {
                warnCard.addView(UiStyle.body(this, "• ${u.title} (${u.remainingMinutes}m) — ${u.reason}", UiStyle.WARN, 12.5f))
            }
            contentContainer.addView(warnCard, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Memory tab

    private fun renderMemoryTab() {
        val searchInput = UiStyle.textField(this, "Search memories…", memoryQuery)
        val topRow = UiStyle.row(this)
        topRow.addView(searchInput, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
        topRow.addView(UiStyle.spacer(this, 6))
        topRow.addView(UiStyle.secondaryButton(this, "Find") {
            memoryQuery = searchInput.text.toString().trim()
            renderCurrentTab()
        })
        topRow.addView(UiStyle.spacer(this, 6))
        topRow.addView(UiStyle.primaryButton(this, "+ Add") {
            EntityDialogs.showMemoryEditor(this, null) { item, _ ->
                app.withState { store ->
                    store.state.memories.add(item)
                    store.saveState()
                }
                renderCurrentTab()
            }
        })
        contentContainer.addView(topRow, UiStyle.matchWidth(10, this))

        val memories: List<MemoryItem> = app.withState { store ->
            store.state.memories.filter { !it.deleted }
                .filter { memoryQuery.isBlank() || (it.title + " " + it.content + " " + it.category).contains(memoryQuery, true) }
                .sortedWith(compareByDescending<MemoryItem> { it.pinned }.thenByDescending { it.importance }.thenByDescending { it.updatedAt })
        }
        if (memories.isEmpty()) {
            contentContainer.addView(UiStyle.muted(this, "No matching memories. Say 'remember that ...' or tap + Add."))
            return
        }
        for (mem in memories) {
            val card = UiStyle.card(this)
            val head = UiStyle.row(this)
            head.addView(TextView(this).apply {
                text = (if (mem.pinned) "★ " else "") + mem.title
                textSize = 14f
                setTextColor(UiStyle.TEXT)
                setTypeface(typeface, Typeface.BOLD)
            }, LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f))
            head.addView(UiStyle.badge(this, mem.category, UiStyle.PRIMARY, UiStyle.PRIMARY_SOFT))
            card.addView(head)
            card.addView(UiStyle.spacer(this, 0, 3))
            card.addView(UiStyle.body(this, mem.content, UiStyle.TEXT, 13f))
            card.addView(UiStyle.spacer(this, 0, 6))
            card.addView(UiStyle.secondaryButton(this, "Edit / Forget") {
                val snapshot = app.snapshotState()
                val editable = snapshot.memories.firstOrNull { it.id == mem.id } ?: return@secondaryButton
                EntityDialogs.showMemoryEditor(this, editable) { updated, _ ->
                    app.withState { store ->
                        val target = store.state.memories.firstOrNull { it.id == updated.id }
                        if (target != null) {
                            target.title = updated.title; target.content = updated.content
                            target.category = updated.category; target.importance = updated.importance
                            target.pinned = updated.pinned; target.deleted = updated.deleted
                            target.updatedAt = updated.updatedAt
                        }
                        store.saveState()
                    }
                    renderCurrentTab()
                }
            })
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Activity tab

    private fun renderActivityTab() {
        val hasAccess = ActivityAndroid.hasUsageAccess(this)
        val actCfg = app.withState { store ->
            val now = TimeUtil.now()
            arrayOf<Any>(
                store.device.activityEnabled,
                store.device.lastActivitySampleAt,
                ActivityAnalytics.summarize(store.state, now - 7L * 86400000L, now),
                ActivityClassifier.formatRules(store.state.settings.activityRules),
            )
        }
        val enabled = actCfg[0] as Boolean
        val lastSample = actCfg[1] as Long
        val summary = actCfg[2] as ActivitySummary
        val rulesText = actCfg[3] as String

        val controlCard = UiStyle.card(this)
        controlCard.addView(UiStyle.heading(this, "Opt-in app usage monitoring", 15f))
        controlCard.addView(UiStyle.muted(this, "Only app labels and focus/neutral/distraction categories are stored. Window titles and message contents are never read."))
        controlCard.addView(UiStyle.spacer(this, 0, 6))
        controlCard.addView(UiStyle.badge(
            this,
            if (hasAccess) "Usage access: Granted" else "Usage access: Not granted",
            if (hasAccess) UiStyle.SUCCESS else UiStyle.WARN,
            if (hasAccess) UiStyle.SUCCESS_BG else UiStyle.WARN_BG,
        ))
        val toggle = CheckBox(this).apply {
            text = "Track foreground app usage & send distraction alerts"
            isChecked = enabled
            setOnCheckedChangeListener { _, checked ->
                app.withState { store ->
                    store.device.activityEnabled = checked
                    store.saveDevice()
                }
                ActivityCheckScheduler.schedule(this@MainActivity)
                setStatus(if (checked) "Activity tracking enabled." else "Activity tracking paused.")
            }
        }
        controlCard.addView(toggle)
        val row = UiStyle.row(this)
        if (!hasAccess) {
            row.addView(UiStyle.primaryButton(this, "Grant usage access") {
                try {
                    startActivity(Intent(Settings.ACTION_USAGE_ACCESS_SETTINGS))
                } catch (exception: Exception) {
                    UiStyle.info(this, "Settings unavailable", "Open Android Settings > Apps > Special app access > Usage access and enable Aegis.")
                }
            })
            row.addView(UiStyle.spacer(this, 6))
        }
        row.addView(UiStyle.secondaryButton(this, "Sample now") {
            val result = app.withState { store ->
                val count = ActivityAndroid.sample(this, store, TimeUtil.now())
                if (count >= 0) {
                    store.saveState()
                    store.saveDevice()
                }
                count
            }
            when {
                result < 0 -> setStatus("Usage access is required before sampling.")
                !enabled -> setStatus("Enable tracking first to sample usage.")
                else -> setStatus("Sampled usage ($result new bucket(s)).")
            }
            renderCurrentTab()
        })
        controlCard.addView(row)
        if (lastSample > 0) controlCard.addView(UiStyle.muted(this, "Last sample: ${TimeUtil.formatDateTime(lastSample)}"))
        contentContainer.addView(controlCard, UiStyle.matchWidth(10, this))

        val statsCard = UiStyle.card(this)
        statsCard.addView(UiStyle.heading(this, "Last 7 days (all synced devices)", 14.5f))
        statsCard.addView(UiStyle.body(this, "Total: ${summary.totalMinutes}m • Focus: ${summary.focusMinutes}m • Neutral: ${summary.neutralMinutes}m • Distraction: ${summary.distractionMinutes}m (${Math.round(summary.distractionRatio * 100)}%)"))
        if (summary.deviceMinutes.isNotEmpty()) {
            statsCard.addView(UiStyle.muted(this, "By device: " + summary.deviceMinutes.entries.joinToString(", ") { "${it.key} ${it.value}m" }))
        }
        for (appUsage in summary.apps.take(10)) {
            statsCard.addView(UiStyle.body(this, "• ${appUsage.appName} — ${appUsage.minutes}m [${appUsage.category}]", UiStyle.TEXT, 12.5f))
        }
        contentContainer.addView(statsCard, UiStyle.matchWidth(10, this))

        val rulesCard = UiStyle.card(this)
        rulesCard.addView(UiStyle.heading(this, "Classification rules (pattern = category)", 14.5f))
        val rulesInput = UiStyle.textField(this, "youtube = distraction", rulesText, singleLine = false).apply {
            minLines = 5
            gravity = Gravity.TOP or Gravity.START
            textSize = 12.5f
        }
        rulesCard.addView(rulesInput, UiStyle.matchWidth(6, this))
        rulesCard.addView(UiStyle.secondaryButton(this, "Save rules") {
            app.withState { store ->
                store.state.settings.activityRules = ActivityClassifier.parseRules(rulesInput.text.toString())
                store.state.settings.updatedAt = TimeUtil.now()
                store.saveState()
            }
            setStatus("Activity rules saved.")
        })
        contentContainer.addView(rulesCard, UiStyle.matchWidth(8, this))
    }

    // ------------------------------------------------------------------ Insights & Decisions tab

    private fun renderInsightsTab() {
        val now = TimeUtil.now()
        val (insights, decisions) = app.withState { store ->
            BehaviorEngine.analyze(store.state, now) to store.state.decisions.filter { !it.deleted }.sortedByDescending { it.createdAt }
        }

        contentContainer.addView(UiStyle.heading(this, "Behavioural insights", 15f))
        if (insights.isEmpty()) {
            contentContainer.addView(UiStyle.muted(this, "Not enough data yet. Keep adding tasks, logging work, and enabling activity tracking."), UiStyle.matchWidth(8, this))
        } else {
            for (insight in insights) {
                val (fg, bg) = when {
                    insight.category == "positive" -> UiStyle.SUCCESS to UiStyle.SUCCESS_BG
                    insight.severity >= 3 -> UiStyle.DANGER to UiStyle.DANGER_BG
                    else -> UiStyle.WARN to UiStyle.WARN_BG
                }
                val card = UiStyle.card(this)
                card.addView(UiStyle.badge(this, insight.title, fg, bg))
                card.addView(UiStyle.spacer(this, 0, 4))
                card.addView(UiStyle.body(this, insight.detail, UiStyle.TEXT, 13f))
                card.addView(UiStyle.spacer(this, 0, 3))
                card.addView(UiStyle.muted(this, "Try: ${insight.recommendation}", 12f))
                contentContainer.addView(card, UiStyle.matchWidth(8, this))
            }
        }

        contentContainer.addView(UiStyle.heading(this, "Decision council", 15f))
        val councilCard = UiStyle.card(this)
        val qInput = UiStyle.textField(this, "Should I take on another commitment this month?", "", singleLine = false)
        councilCard.addView(qInput, UiStyle.matchWidth(6, this))
        val councilButtons = UiStyle.row(this)
        councilButtons.addView(UiStyle.primaryButton(this, "Ask Council") {
            val q = qInput.text.toString().trim()
            if (q.isNotEmpty()) {
                qInput.text.clear()
                runCouncil(q, fromVoice = false)
            }
        })
        councilButtons.addView(UiStyle.spacer(this, 8))
        councilButtons.addView(UiStyle.secondaryButton(this, "What-if simulate") {
            showSimulationDialog()
        })
        councilButtons.addView(UiStyle.spacer(this, 8))
        councilButtons.addView(UiStyle.secondaryButton(this, "Adaptive") {
            val profile = app.withState { store -> AdaptiveEngine.compute(store.state, TimeUtil.now()) }
            val msg = "Confidence: ${profile.confidence} (n=${profile.sampleCount})\n" +
                "Estimate multiplier: ×${profile.estimateMultiplier}\n" +
                "Completion rate: ${Math.round(profile.completionRate * 100)}%\n" +
                "Suggested daily cap: ${profile.suggestedDailyCapacityMinutes} min\n" +
                "Suggested buffer: ${profile.suggestedBufferMinutes} min\n\n" +
                profile.notes.joinToString("\n• ", prefix = if (profile.notes.isNotEmpty()) "• " else "")
            UiStyle.info(this, "Adaptive capacity profile", msg)
        })
        councilCard.addView(councilButtons)
        contentContainer.addView(councilCard, UiStyle.matchWidth(10, this))

        for (decision in decisions.take(10)) {
            val card = UiStyle.card(this)
            card.addView(UiStyle.heading(this, decision.question, 14f))
            card.addView(UiStyle.body(this, decision.verdict, UiStyle.PRIMARY, 13f))
            card.addView(UiStyle.muted(this, "${TimeUtil.formatDateTime(decision.createdAt)} • Mode: ${decision.mode}"))
            card.setOnClickListener {
                UiStyle.info(this, "Council decision", CouncilEngine.formatDecision(decision))
            }
            contentContainer.addView(card, UiStyle.matchWidth(8, this))
        }
    }

    // ------------------------------------------------------------------ Commands, Voice & AI

    private fun runCommand(raw: String, fromVoice: Boolean) {
        val text = raw.trim()
        if (text.isEmpty()) return
        addTranscript(if (fromVoice) "You (voice)" else "You", text, UiStyle.MUTED)
        val now = TimeUtil.now()
        val source = if (fromVoice) "voice" else "typed"
        conversationTurn++
        if (!fromVoice) { followUpArmed = false; stopRecognition() }
        val key = text.trimEnd('.', '?', '!').lowercase(java.util.Locale.ROOT)
        if (key == "repeat that" || key == "say that again") {
            speakReply(lastSpokenReply, fromVoice)
            return
        }
        val device = app.withState { it.device.copy() }
        val useLlm = device.llmEnabled && (!fromVoice || device.llmShareVoiceTranscript)
        val parsed = if (key == "explain why" && (!useLlm || voiceIntent == CommandIntent.FOCUS.name)) ParsedCommand().apply { intent = CommandIntent.FOCUS }
            else conversation.parse(text, now)
        voiceIntent = parsed.intent.name
        if (parsed.intent == CommandIntent.COUNCIL && parsed.query.isNotBlank() && (!fromVoice || useLlm)) {
            runCouncil(parsed.query, fromVoice)
            return
        }
        if (useLlm && !localFastPath(parsed, key) && !privateLocalRead(parsed, device)) {
            voiceIntent = "Conversational AI"
            askAi(AiAssistance.question(text), speakReply = fromVoice, offlineText = text)
            return
        }

        val outcome = app.withState { store ->
            val result = if (parsed.intent == CommandIntent.START_FOCUS || parsed.intent == CommandIntent.TAKE_BREAK)
                executeFocusIntentLocked(store, parsed, now)
            else conversation.execute(store.state, parsed, now, source)
            if (result.success && !result.needsChoice && !result.needsConfirmation) store.saveState()
            result
        }
        resolveOutcome(outcome, source, fromVoice)
    }

    private fun executeFocusIntentLocked(store: LocalStore, cmd: ParsedCommand, now: Long): CommandOutcome {
        if (cmd.reviewProposal) {
            val message = if (cmd.intent == CommandIntent.START_FOCUS) {
                val planned = FocusCoach.clampFocusMinutes(cmd.minutes)
                val label = if (cmd.title.isBlank()) "" else " on '${cmd.title.trim()}'"
                "Start a $planned-minute focus session$label?"
            } else "Take a ${FocusCoach.clampBreakMinutes(cmd.minutes)}-minute break?"
            return CommandOutcome().apply {
                needsConfirmation = true
                pending = cmd
                this.message = message
            }
        }
        if (cmd.intent == CommandIntent.START_FOCUS) {
            var title = cmd.title.trim()
            var taskId = ""
            if (title.isNotEmpty()) {
                val matches = CommandProcessor.findOpenTaskMatches(store.state, title)
                val normalized = CommandProcessor.normalizeQuery(title)
                val exact = matches.firstOrNull { CommandProcessor.normalizeQuery(it.title) == normalized }
                if (exact != null) { taskId = exact.id; title = exact.title }
                else if (matches.size == 1) { taskId = matches[0].id; title = matches[0].title }
            }
            val message = FocusCoach.start(store.device, title, taskId, cmd.minutes, now)
            store.saveDevice()
            return CommandProcessor.success(message)
        }
        val message = FocusCoach.takeBreak(store.device, cmd.minutes, now)
        store.saveDevice()
        return CommandProcessor.success(message)
    }

    private fun resolveOutcome(outcome: CommandOutcome, source: String, fromVoice: Boolean) {
        val turn = conversationTurn
        if (outcome.needsChoice && outcome.pending != null) {
            if (fromVoice) speakConversation(outcome.message)
            val labels = outcome.candidates.map { if (it.detail.isBlank()) it.title else "${it.title} (${it.detail})" }.toTypedArray()
            AlertDialog.Builder(this)
                .setTitle(outcome.message.ifBlank { "Choose a match" })
                .setItems(labels) { _, index ->
                    if (turn != conversationTurn) return@setItems
                    val chosen = outcome.candidates[index]
                    val next = app.withState { store ->
                        val res = CommandProcessor.choose(store.state, outcome.pending!!, chosen.entityType, chosen.id, TimeUtil.now(), source)
                        if (res.success && !res.needsChoice && !res.needsConfirmation) store.saveState()
                        res
                    }
                    resolveOutcome(next, source, fromVoice)
                }
                .setNegativeButton("Cancel") { _, _ -> addTranscript("Aegis", "Cancelled.", UiStyle.MUTED); renderCurrentTab() }
                .show()
            return
        }
        if (outcome.needsConfirmation && outcome.pending != null) {
            if (fromVoice) speakConversation(outcome.message)
            AlertDialog.Builder(this)
                .setTitle("Confirm with Aegis")
                .setMessage(outcome.message)
                .setNegativeButton("Cancel") { _, _ ->
                    app.withState { store -> CommandProcessor.confirm(store.state, outcome.pending!!, false, TimeUtil.now(), source) }
                    presentOutcome(CommandProcessor.failure("No change made."), fromVoice)
                }
                .setPositiveButton("Confirm") { _, _ ->
                    if (turn != conversationTurn) return@setPositiveButton
                    val finalOutcome = app.withState { store ->
                        val pending = outcome.pending!!
                        val res = if (pending.intent == CommandIntent.START_FOCUS || pending.intent == CommandIntent.TAKE_BREAK) {
                            pending.reviewProposal = false
                            executeFocusIntentLocked(store, pending, TimeUtil.now())
                        } else CommandProcessor.confirm(store.state, pending, true, TimeUtil.now(), source)
                        store.saveState()
                        res
                    }
                    presentOutcome(finalOutcome, fromVoice)
                }
                .show()
            return
        }
        presentOutcome(outcome, fromVoice)
    }

    private fun presentOutcome(outcome: CommandOutcome, fromVoice: Boolean) {
        if (outcome.stopSpeech) { followUpArmed = false; stopRecognition(); speech.stop() }
        if (outcome.success) app.rescheduleAll()
        addTranscript("Aegis", outcome.message, if (outcome.success) UiStyle.TEXT else UiStyle.DANGER)
        setStatus(outcome.message)
        if (!outcome.stopSpeech) {
            lastSpokenReply = outcome.briefing?.spoken ?: conversationSpeech(outcome.message)
            if (outcome.briefing != null || fromVoice) speakReply(lastSpokenReply, fromVoice)
        }
        renderCurrentTab()
    }

    private fun conversationSpeech(message: String): String =
        message.replace("• ", "").replace(" — ", ", ").replace("–", " to ").replace("**", "")

    private fun copySecrets(store: LocalStore): LocalSecrets = LocalSecrets().apply {
        llmApiKey = store.secrets.llmApiKey
        transcriptionApiKey = store.secrets.transcriptionApiKey
    }

    private fun speakConversation(text: String) {
        if (recognizer == null && remoteSpeech == null) {
            val (device, secrets) = app.withState { it.device.copy() to copySecrets(it) }
            speech.speak(text, device, userInitiated = true, secrets = secrets)
        }
    }

    private fun showBriefing(kind: BriefingKind) {
        val (briefing, device, secrets) = app.withState { store ->
            Triple(BriefingEngine.generate(store.state, TimeUtil.now(), kind), store.device.copy(), copySecrets(store))
        }
        addTranscript("Aegis — ${briefing.title}", briefing.text, UiStyle.PRIMARY)
        setStatus("${briefing.title} ready.")
        speech.speak(briefing.spoken, device, userInitiated = true, secrets = secrets)
        renderCurrentTab()
    }

    private fun privateLocalRead(parsed: ParsedCommand, device: DeviceSettings): Boolean =
        parsed.intent == CommandIntent.CONVERSATION && when (parsed.range) {
            "agenda", "free" -> device.llmMinimalContext || !device.llmShareCalendar
            "workload" -> device.llmMinimalContext || !device.llmShareTasks
            "neglect", "productivity" -> device.llmMinimalContext || !device.llmShareBehavior
            else -> false
        }

    private fun readOnlyVoice(parsed: ParsedCommand): Boolean = parsed.intent in setOf(CommandIntent.BRIEFING,
        CommandIntent.LIST_TASKS, CommandIntent.AGENDA, CommandIntent.FOCUS, CommandIntent.RECALL,
        CommandIntent.HELP, CommandIntent.PAUSE, CommandIntent.CONVERSATION)

    private fun localFastPath(parsed: ParsedCommand, text: String): Boolean =
        parsed.intent in setOf(CommandIntent.HELP, CommandIntent.PAUSE, CommandIntent.COUNCIL, CommandIntent.RECALL,
            CommandIntent.LIST_TASKS, CommandIntent.AGENDA, CommandIntent.FOCUS, CommandIntent.START_FOCUS,
            CommandIntent.TAKE_BREAK) ||
            parsed.intent == CommandIntent.CONVERSATION && parsed.range in setOf("greeting", "clarify", "move") ||
            text.startsWith("add task ")

    private fun speakReply(text: String, fromVoice: Boolean) {
        if (text.isBlank() || recognizer != null || remoteSpeech != null) return
        val turn = conversationTurn
        val followUp = fromVoice && followUpArmed
        if (followUp) followUpArmed = false
        val (settings, secrets) = app.withState { it.device.copy() to copySecrets(it) }
        speech.speak(text, settings, userInitiated = true, secrets = secrets, onSpoken = if (!followUp) null else { {
            runOnUiThread {
                if (!isDestroyed && hasWindowFocus() && turn == conversationTurn && settings.followUpSeconds >= 4)
                    startVoiceCapture(followUp = true)
            }
        } })
    }

    private fun askAi(question: String, speakReply: Boolean, offlineText: String? = null) {
        val turn = ++conversationTurn
        val (settings, secrets) = app.withState { store ->
            val dev = store.device.copy()
            val sec = LocalSecrets().apply {
                llmApiKey = store.secrets.llmApiKey
                transcriptionApiKey = store.secrets.transcriptionApiKey
            }
            dev to sec
        }
        val primary = AiRouter.primaryClient(settings, secrets)
        val fallbackReady = AiRouter.hasFallback(settings) && AiProviders.isLoopbackUrl(settings.llmFallbackBaseUrl)
        if (!settings.llmEnabled || (!primary.isConfigured && !fallbackReady)) {
            showAiUnavailable("Set an AI endpoint and model in Settings.", speakReply, offlineText)
            return
        }
        val snapshot = app.snapshotState()
        val history = dialogueHistory.toList()
        setStatus("Asking " + (if (primary.isConfigured) primary.modelName else settings.llmFallbackModel) + "…")
        dialogueWorker.execute {
            val started = android.os.SystemClock.elapsedRealtime()
            val result = runCatching {
                AiRouter.converse(snapshot, settings, secrets, question, history, reserve = {
                    app.withState { store ->
                        if (turn != conversationTurn || !store.device.llmEnabled || !AiAssistance.reserveRequest(store.device, TimeUtil.now())) false
                        else { store.saveDevice(); true }
                    }
                }, active = { turn == conversationTurn }, onStreaming = {
                    runOnUiThread { if (turn == conversationTurn && !isDestroyed) setStatus("AI reply is arriving…") }
                })
            }
            runOnUiThread {
                if (isDestroyed || turn != conversationTurn) return@runOnUiThread
                reasoningMs = android.os.SystemClock.elapsedRealtime() - started
                result.onSuccess { reply ->
                    voiceTools = reply.tools
                    if (reply.usedFallback && reply.fallbackNotice.isNotBlank())
                        addTranscript("Aegis", reply.fallbackNotice, UiStyle.MUTED)
                    val proposal = reply.proposal
                    if (proposal == null) {
                        rememberDialogue(settings, question, reply.text)
                        addTranscript("Aegis (AI)", reply.text, UiStyle.SUCCESS)
                        setStatus(if (reply.usedFallback && reply.fallbackNotice.isNotBlank()) reply.fallbackNotice else "AI reply received.")
                        lastSpokenReply = conversationSpeech(reply.text)
                        if (speakReply) speakReply(lastSpokenReply, true)
                        renderCurrentTab()
                    } else {
                        voiceIntent = proposal.intent.name
                        val outcome = app.withState { store ->
                            val out = if (proposal.intent == CommandIntent.START_FOCUS || proposal.intent == CommandIntent.TAKE_BREAK)
                                executeFocusIntentLocked(store, proposal, TimeUtil.now())
                            else conversation.execute(store.state, proposal, TimeUtil.now(), "ai")
                            if (out.success && !out.needsChoice && !out.needsConfirmation) store.saveState()
                            out
                        }
                        rememberDialogue(settings, question, "Aegis processed a proposed action locally.")
                        resolveOutcome(outcome, "ai", speakReply)
                    }
                }.onFailure { err ->
                    val message = (err as? IllegalStateException)?.message ?: "The AI endpoint returned an unexpected response."
                    voiceError = message
                    showAiUnavailable(message, speakReply, offlineText)
                }
            }
        }
    }

    private fun rememberDialogue(settings: DeviceSettings, question: String, answer: String) {
        if (settings.llmMinimalContext || !settings.llmShareHistory) return
        dialogueHistory.add(DialogueMessage("user", question.take(700)))
        dialogueHistory.add(DialogueMessage("assistant", answer.take(700)))
        while (dialogueHistory.size > 8) dialogueHistory.removeAt(0)
    }

    private fun showAiUnavailable(message: String, fromVoice: Boolean, offlineText: String?) {
        if (offlineText != null) {
            val now = TimeUtil.now()
            val fallback = conversation.parse(offlineText, now)
            if (fallback.intent != CommandIntent.UNKNOWN) {
                val response = app.withState { store ->
                    val local = if (fallback.intent == CommandIntent.START_FOCUS || fallback.intent == CommandIntent.TAKE_BREAK)
                        executeFocusIntentLocked(store, fallback, now)
                    else conversation.execute(store.state, fallback, now, "offline")
                    if (local.success && !local.needsChoice && !local.needsConfirmation) store.saveState()
                    local
                }
                resolveOutcome(response, "offline", fromVoice)
                return
            }
        }
        presentOutcome(CommandProcessor.failure(message + " I can still help with your schedule and tasks offline."), fromVoice)
    }

    private fun runCouncil(question: String, fromVoice: Boolean) {
        val (llm, privacy) = app.withState { store ->
            val dev = store.device
            val client = LlmClient(dev.llmBaseUrl, dev.llmModel, store.secrets.llmApiKey)
            val use = dev.llmEnabled && dev.councilUseLlm && client.isConfigured && AiAssistance.reserveRequest(dev, TimeUtil.now())
            if (use) store.saveDevice()
            (if (use) client else null) to dev.copy()
        }
        if (llm == null) {
            val record = app.withState { store ->
                val rec = CouncilEngine.decide(store.state, question, TimeUtil.now(), null, false)
                store.saveState()
                rec
            }
            presentCouncil(record, fromVoice)
            return
        }
        val snapshot = app.snapshotState()
        setStatus("Council gathering local voices and the optional AI advisor…")
        worker.execute {
            val record = CouncilEngine.decide(snapshot, question, TimeUtil.now(), llm, true, privacy)
            runOnUiThread {
                if (isDestroyed) return@runOnUiThread
                app.withState { store ->
                    if (store.state.decisions.none { it.id == record.id }) store.state.decisions.add(record)
                    store.saveState()
                }
                presentCouncil(record, fromVoice)
            }
        }
    }

    private fun presentCouncil(record: DecisionRecord, fromVoice: Boolean) {
        addTranscript("Aegis — Council", CouncilEngine.formatDecision(record), UiStyle.PRIMARY)
        setStatus("Council saved: " + record.verdict)
        lastSpokenReply = "The Council recommends " + record.verdict + "."
        if (fromVoice) speakConversation(lastSpokenReply)
        renderCurrentTab()
    }

    // ------------------------------------------------------------------ Voice capture

    private fun requestVoiceInput() {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            pendingPermissionAction = ACTION_VOICE
            requestPermissions(arrayOf(Manifest.permission.RECORD_AUDIO), REQUEST_PERMISSION)
            return
        }
        startVoiceCapture()
    }

    private fun startVoiceCapture(followUp: Boolean = false) {
        conversationTurn++
        if (recognizer != null || remoteSpeech != null || voiceStarting) {
            followUpArmed = false
            stopRecognition()
            setStatus("Microphone off. Capture cancelled.")
            return
        }
        val (settings, key) = try {
            app.withState { store ->
                val d = store.device
                val secret = if (d.transcriptionEnabled) {
                    check(Transcription.isEndpoint(d.transcriptionUrl) && d.transcriptionModel.isNotBlank()) {
                        "Configure the remote transcription endpoint or select local recognition."
                    }
                    Transcription.resolveKey(d, store.secrets).also {
                        check(Transcription.reserve(d, TimeUtil.now())) {
                            "The daily transcription limit has been reached. Local recognition is available in Settings."
                        }
                        store.saveDevice()
                    }
                } else ""
                d.copy() to secret
            }
        } catch (error: IllegalStateException) {
            voiceError = error.message.orEmpty()
            setStatus(voiceError)
            return
        }
        followUpArmed = !followUp && settings.followUpSeconds >= 4
        if (followUp) settings.recordingSeconds = settings.followUpSeconds.coerceIn(4, 15)
        voiceError = ""
        transcriptionMs = 0
        reasoningMs = 0
        voiceTools = ""
        voiceProvider = if (settings.transcriptionEnabled) settings.transcriptionModel + " (remote)" else "Android on-device"
        voiceCapture = "Microphone starting."
        setStatus(voiceCapture)
        speech.stop()
        playVoiceCue()
        val turn = conversationTurn
        if (settings.transcriptionEnabled) {
            lateinit var provider: RemoteSpeech
            provider = RemoteSpeech(settings, key, { status ->
                runOnUiThread { if (remoteSpeech === provider) { voiceCapture = status; setStatus(status) } }
            }) { result, latency, mic ->
                runOnUiThread {
                    if (remoteSpeech !== provider || turn != conversationTurn || isDestroyed) return@runOnUiThread
                    remoteSpeech = null
                    voiceCapture = "Microphone off."
                    voiceMicrophone = mic
                    transcriptionMs = latency
                    result.onSuccess {
                        voiceTranscript = it
                        val parsed = conversation.parse(it, TimeUtil.now())
                        if (readOnlyVoice(parsed) || (settings.llmEnabled && settings.llmShareVoiceTranscript &&
                                !localFastPath(parsed, it.lowercase(java.util.Locale.ROOT)))) runCommand(it, fromVoice = true)
                        else showVoiceConfirmDialog(listOf(it), null, "Remote transcription")
                    }.onFailure {
                        voiceError = it.message ?: "Remote transcription failed."
                        setStatus(voiceError)
                    }
                }
            }
            remoteSpeech = provider
            val host = java.net.URI(settings.transcriptionUrl).host
            window.decorView.postDelayed({
                if (remoteSpeech === provider) {
                    voiceCapture = "Microphone on. This session sends audio to $host."
                    setStatus(voiceCapture)
                    provider.startSingleShot({}, {}, {})
                }
            }, 180)
        } else {
            voiceStarting = true
            window.decorView.postDelayed({
                if (turn == conversationTurn && !isDestroyed && hasWindowFocus()) {
                    voiceStarting = false
                    startOfflineRecognition(settings)
                } else if (turn == conversationTurn) voiceStarting = false
            }, 180)
        }
    }

    private fun playVoiceCue() {
        runCatching {
            val cue = tone ?: android.media.ToneGenerator(android.media.AudioManager.STREAM_NOTIFICATION, 45).also { tone = it }
            cue.startTone(android.media.ToneGenerator.TONE_PROP_BEEP, 130)
        }
    }

    private fun showVoiceDiagnostics() {
        UiStyle.info(this, "Voice diagnostics", voiceCapture + "\nMicrophone: " + voiceMicrophone +
            "\nProvider: " + voiceProvider + "\nLatest transcript: " + voiceTranscript + "\nRecognition time: " + transcriptionMs +
            " ms\nAI time: " + reasoningMs + " ms\nIntent: " + voiceIntent + "\nTools: " + voiceTools + "\nError: " + voiceError)
    }

    private fun startOfflineRecognition(settings: DeviceSettings) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) {
            setStatus("On-device speech recognition requires Android 12 or later; network recognition is not used.")
            return
        }
        if (recognizer != null) {
            stopRecognition()
            setStatus("Microphone off. Listening cancelled.")
            return
        }
        if (!SpeechRecognizer.isOnDeviceRecognitionAvailable(this)) {
            setStatus("No on-device recognizer installed. Install an offline speech language in Android settings.")
            return
        }
        try {
            speech.stop()
            stopRecognition()
            val sr = SpeechRecognizer.createOnDeviceSpeechRecognizer(this)
            recognizer = sr
            val started = android.os.SystemClock.elapsedRealtime()
            sr.setRecognitionListener(object : RecognitionListener {
                override fun onReadyForSpeech(params: Bundle?) {
                    if (recognizer === sr) { voiceCapture = "Microphone on. Listening on this device."; setStatus(voiceCapture) }
                }
                override fun onBeginningOfSpeech() = Unit
                override fun onRmsChanged(rmsdB: Float) = Unit
                override fun onBufferReceived(buffer: ByteArray?) = Unit
                override fun onEndOfSpeech() {
                    if (recognizer === sr) { voiceCapture = "Microphone off. Processing on this device."; setStatus(voiceCapture) }
                }
                override fun onError(error: Int) {
                    if (recognizer !== sr) return
                    stopRecognition()
                    val detail = describeSpeechError(error)
                    voiceError = detail
                    setStatus("Offline voice error ($error): $detail")
                    addTranscript("Aegis — voice", "Offline recognition stopped: $detail (code $error).", UiStyle.WARN)
                    renderCurrentTab()
                }
                override fun onResults(results: Bundle?) {
                    if (recognizer !== sr) return
                    val candidates = results?.getStringArrayList(SpeechRecognizer.RESULTS_RECOGNITION).orEmpty()
                    val scores = results?.getFloatArray(SpeechRecognizer.CONFIDENCE_SCORES)
                    stopRecognition()
                    val best = candidates.firstOrNull()?.trim().orEmpty()
                    if (best.isEmpty()) {
                        setStatus("No clear command heard. Check microphone and offline speech pack.")
                        return
                    }
                    val bestConf = scores?.firstOrNull() ?: -1f
                    val confLabel = if (bestConf >= 0f) "${Math.round(bestConf * 100)}%" else "n/a"
                    transcriptionMs = android.os.SystemClock.elapsedRealtime() - started
                    voiceTranscript = best
                    val parsed = conversation.parse(best, TimeUtil.now())
                    val isReadOnly = readOnlyVoice(parsed)
                    val uncertain = (!isReadOnly && (!bestConf.isFinite() || bestConf < settings.nativeConfidencePercent.coerceIn(0, 100) / 100f)) ||
                        (parsed.intent == CommandIntent.UNKNOWN && !settings.llmShareVoiceTranscript)
                    addTranscript("You (voice)", "Heard ($confLabel): $best" +
                        (if (candidates.size > 1) "\nAlternatives: " + candidates.drop(1).take(3).joinToString(" | ") else ""), UiStyle.MUTED)
                    if (uncertain) {
                        showVoiceConfirmDialog(candidates, scores, confLabel)
                    } else {
                        runCommand(best, fromVoice = true)
                    }
                }
                override fun onPartialResults(partialResults: Bundle?) = Unit
                override fun onEvent(eventType: Int, params: Bundle?) = Unit
            })
            val preferredLocale = java.util.Locale.getDefault().let { loc ->
                if (loc.language.equals("en", true)) loc.toLanguageTag() else "en-IN"
            }
            val intent = Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH).apply {
                putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM)
                putExtra(RecognizerIntent.EXTRA_LANGUAGE, preferredLocale)
                putExtra(RecognizerIntent.EXTRA_PREFER_OFFLINE, true)
                putExtra(RecognizerIntent.EXTRA_PARTIAL_RESULTS, false)
                putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 5)
            }
            sr.startListening(intent)
            window.decorView.postDelayed({
                if (recognizer === sr) {
                    runCatching { sr.stopListening() }
                    window.decorView.postDelayed({
                        if (recognizer === sr) {
                            stopRecognition()
                            setStatus("Microphone off. Recognition timed out.")
                        }
                    }, 3500)
                }
            }, settings.recordingSeconds.coerceIn(4, 45) * 1000L)
        } catch (exception: RuntimeException) {
            stopRecognition()
            setStatus("Could not start on-device recognizer: ${exception.message}")
        }
    }

    private fun describeSpeechError(error: Int): String = when (error) {
        SpeechRecognizer.ERROR_AUDIO -> "Audio recording error — check microphone access and whether another app is using the mic."
        SpeechRecognizer.ERROR_CLIENT -> "Client-side recognition error — try again."
        SpeechRecognizer.ERROR_INSUFFICIENT_PERMISSIONS -> "Microphone permission is missing."
        SpeechRecognizer.ERROR_NETWORK, SpeechRecognizer.ERROR_NETWORK_TIMEOUT -> "Network error — Aegis uses offline recognition only; download an offline English language pack."
        SpeechRecognizer.ERROR_NO_MATCH -> "No speech matched — speak clearly and try a shorter command or type it."
        SpeechRecognizer.ERROR_RECOGNIZER_BUSY -> "Recognizer is busy — wait a moment and try again."
        SpeechRecognizer.ERROR_SERVER -> "On-device recognizer service error — check downloaded offline speech languages."
        SpeechRecognizer.ERROR_SPEECH_TIMEOUT -> "No speech detected before timeout."
        SpeechRecognizer.ERROR_LANGUAGE_NOT_SUPPORTED, SpeechRecognizer.ERROR_LANGUAGE_UNAVAILABLE -> "Requested offline language is not installed — download English (India) or English in Android Settings."
        else -> "Recognition failed (Android error code $error)."
    }

    private fun showVoiceConfirmDialog(candidates: List<String>, scores: FloatArray?, confLabel: String) {
        val container = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(18), dp(8), dp(18), 0)
        }
        val edit = UiStyle.textField(this, "Edit command", candidates.firstOrNull().orEmpty())
        container.addView(UiStyle.muted(this, "Confidence: $confLabel. Review or edit before running:"))
        container.addView(edit)
        if (candidates.size > 1) {
            container.addView(UiStyle.spacer(this, 0, 8))
            container.addView(UiStyle.muted(this, "Tap an alternative:"))
            candidates.take(4).forEachIndexed { idx, text ->
                val score = scores?.getOrNull(idx)?.let { " (${Math.round(it * 100)}%)" } ?: ""
                container.addView(UiStyle.secondaryButton(this, "$text$score") {
                    edit.setText(text)
                })
            }
        }
        AlertDialog.Builder(this)
            .setTitle("Confirm voice command")
            .setView(ScrollView(this).apply { addView(container) })
            .setNegativeButton("Cancel") { _, _ -> followUpArmed = false; setStatus("Voice command cancelled.") }
            .setPositiveButton("Run") { _, _ ->
                val chosen = edit.text.toString().trim()
                if (chosen.isNotEmpty()) runCommand(chosen, fromVoice = true)
            }
            .show()
    }

    private fun stopRecognition() {
        voiceStarting = false
        val remote = remoteSpeech
        remoteSpeech = null
        remote?.stop()
        voiceCapture = "Microphone off."
        val active = recognizer
        recognizer = null
        try { active?.destroy() } catch (exception: Exception) { }
    }

    // ------------------------------------------------------------------ Sync, Google, Backup & Import

    private fun syncNow() {
        if (syncBusy) { setStatus("Sync already running…"); return }
        val (url, pass) = app.withState { store ->
            store.device.syncPeerUrl.trim() to store.secrets.syncPassphrase
        }
        if (url.isEmpty() || pass.isEmpty()) {
            UiStyle.info(this, "Configure sync", "Open Settings and enter your Windows PC's sync URL (e.g. http://192.168.1.10:8765) and shared passphrase.")
            return
        }
        val snapshot = app.snapshotState()
        syncBusy = true
        setStatus("Syncing with $url (PBKDF2-encrypted, may take several seconds)…")
        worker.execute {
            val result = try { Result.success(SyncClient.syncWithPeer(url, snapshot, pass, 120000)) } catch (e: Exception) { Result.failure(e) }
            runOnUiThread {
                syncBusy = false
                if (isDestroyed) return@runOnUiThread
                result.onSuccess { merged ->
                    val changes = app.withState { store ->
                        val c = StateMerger.merge(store.state, merged)
                        store.device.lastSyncAt = TimeUtil.now()
                        store.saveState()
                        store.saveDevice()
                        c
                    }
                    app.rescheduleAll()
                    val msg = "Sync with $url complete ($changes change(s) applied)."
                    addTranscript("Aegis", msg, UiStyle.SUCCESS)
                    setStatus(msg)
                }.onFailure { err ->
                    val msg = "Sync failed: ${err.message}"
                    addTranscript("Aegis", msg, UiStyle.DANGER)
                    setStatus(msg)
                }
                renderCurrentTab()
            }
        }
    }

    private fun connectGoogle() {
        if (googleBusy) return
        val calendarId = app.withState { store -> store.device.googleCalendarId.ifBlank { "primary" } }
        pendingGoogleCalendarId = calendarId
        googleBusy = true
        setStatus("Requesting read-only Google Calendar authorization (Play services)…")
        GoogleAuthAndroid.authorizeInteractive(
            this,
            REQUEST_GOOGLE_AUTH,
            onToken = { accessToken ->
                fetchGoogleEventsWithToken(accessToken, calendarId, "Connected Google Calendar.")
            },
            onError = { message ->
                googleBusy = false
                withGoogleError(message)
                setStatus(message)
                addTranscript("Aegis", message, UiStyle.DANGER)
                renderCurrentTab()
            },
        )
    }

    private fun syncGoogle() {
        if (googleBusy) return
        val calendarId = app.withState { store -> store.device.googleCalendarId.ifBlank { "primary" } }
        googleBusy = true
        setStatus("Syncing Google Calendar…")
        GoogleAuthAndroid.tryGetAccessTokenSilent(
            this,
            onToken = { accessToken ->
                fetchGoogleEventsWithToken(accessToken, calendarId, "Google Calendar synced.")
            },
            onAuthRequired = { message ->
                googleBusy = false
                withGoogleError(message)
                setStatus(message)
                addTranscript("Aegis", message, UiStyle.WARN)
                UiStyle.confirm(this, "Reconnect Google Calendar", message, "Reconnect") {
                    connectGoogle()
                }
                renderCurrentTab()
            },
            onError = { message ->
                googleBusy = false
                withGoogleError(message)
                setStatus(message)
                renderCurrentTab()
            },
        )
    }

    private fun fetchGoogleEventsWithToken(accessToken: String, calendarId: String, prefix: String) {
        worker.execute {
            try {
                val now = TimeUtil.now()
                val (pastDays, futureDays) = app.withState { store ->
                    store.state.settings.calendarPastDays to store.state.settings.calendarFutureDays
                }
                val wStart = now - pastDays * 86400000L
                val wEnd = now + futureDays * 86400000L
                val fetched = GoogleCalendarClient.fetchEvents(accessToken, calendarId, wStart, wEnd)
                val signals = app.applyGoogleEventsAndScan(fetched, calendarId, now, wStart, wEnd)
                app.dispatchSecretaryNotifications(signals, now)
                app.rescheduleAll()
                runOnUiThread {
                    googleBusy = false
                    val msg = "$prefix ${fetched.size} event(s) synced" + (if (signals.isNotEmpty()) ", ${signals.size} secretary signal(s)." else ".")
                    addTranscript("Aegis", msg, UiStyle.SUCCESS)
                    setStatus(msg)
                    renderCurrentTab()
                }
            } catch (e: Exception) {
                val msg = e.message ?: e.javaClass.simpleName
                withGoogleError(msg)
                runOnUiThread {
                    googleBusy = false
                    setStatus("Google sync failed: $msg")
                    addTranscript("Aegis", "Google sync failed: $msg", UiStyle.DANGER)
                    renderCurrentTab()
                }
            }
        }
    }

    private fun withGoogleError(message: String) {
        app.withState { store ->
            store.device.lastGoogleSyncError = message
            store.saveDevice()
        }
    }

    private fun startImportRoadmap() {
        val intent = Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
            addCategory(Intent.CATEGORY_OPENABLE)
            type = "*/*"
            putExtra(Intent.EXTRA_MIME_TYPES, arrayOf("text/markdown", "text/plain", "text/*"))
        }
        startActivityForResult(intent, REQUEST_IMPORT_ROADMAP)
    }

    private fun startExportBackup() {
        EntityDialogs.showPassphraseDialog(this, "Export encrypted backup", confirmTwice = true) { pass ->
            pendingBackupPassphrase = pass
            val intent = Intent(Intent.ACTION_CREATE_DOCUMENT).apply {
                addCategory(Intent.CATEGORY_OPENABLE)
                type = "application/octet-stream"
                putExtra(Intent.EXTRA_TITLE, "aegis-backup-${TimeUtil.dateKey(TimeUtil.now())}.aegisbackup")
            }
            startActivityForResult(intent, REQUEST_EXPORT_BACKUP)
        }
    }

    private fun startImportBackup() {
        EntityDialogs.showPassphraseDialog(this, "Import encrypted backup", confirmTwice = false) { pass ->
            pendingBackupPassphrase = pass
            val intent = Intent(Intent.ACTION_OPEN_DOCUMENT).apply {
                addCategory(Intent.CATEGORY_OPENABLE)
                type = "*/*"
            }
            startActivityForResult(intent, REQUEST_IMPORT_BACKUP)
        }
    }

    @Deprecated("Deprecated in Java")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        if (requestCode == REQUEST_GOOGLE_AUTH) {
            if (resultCode != RESULT_OK) {
                googleBusy = false
                setStatus("Google Calendar authorization was cancelled.")
                return
            }
            try {
                val token = GoogleAuthAndroid.extractAccessTokenFromIntent(this, data)
                if (token.isNullOrBlank()) {
                    googleBusy = false
                    setStatus("Google authorization did not return an access token.")
                    return
                }
                fetchGoogleEventsWithToken(token, pendingGoogleCalendarId, "Connected Google Calendar.")
            } catch (e: Exception) {
                googleBusy = false
                val msg = e.message ?: e.javaClass.simpleName
                withGoogleError(msg)
                setStatus("Google authorization error: $msg")
            }
            return
        }
        if (resultCode != RESULT_OK) return
        val uri = data?.data ?: return
        when (requestCode) {
            REQUEST_IMPORT_ROADMAP -> handleRoadmapUri(uri)
            REQUEST_EXPORT_BACKUP -> handleExportBackupUri(uri)
            REQUEST_IMPORT_BACKUP -> handleImportBackupUri(uri)
        }
    }

    private fun handleRoadmapUri(uri: Uri) {
        try {
            val text = readUriText(uri)
            val parsed = ImportParser.parse(text, TimeUtil.now())
            val summary = "Project: ${parsed.projectTitle}\nTasks found: ${parsed.tasks.size}" +
                (if (parsed.warnings.isNotEmpty()) "\nWarnings:\n• " + parsed.warnings.take(3).joinToString("\n• ") else "")
            UiStyle.confirm(this, "Import roadmap?", summary, "Import") {
                val applied = app.withState { store ->
                    val res = ImportParser.apply(store.state, parsed, TimeUtil.now(), "import")
                    store.saveState()
                    res
                }
                app.rescheduleAll()
                val msg = "Imported '${applied.projectTitle}': ${applied.tasksAdded} task(s) added, ${applied.skippedDuplicates} duplicate(s) skipped."
                addTranscript("Aegis", msg, UiStyle.SUCCESS)
                setStatus(msg)
                renderCurrentTab()
            }
        } catch (e: Exception) {
            UiStyle.info(this, "Import failed", e.message ?: "Could not read file.")
        }
    }

    private fun handleExportBackupUri(uri: Uri) {
        val pass = pendingBackupPassphrase ?: return
        pendingBackupPassphrase = null
        if (backupBusy) return
        backupBusy = true
        setStatus("Encrypting backup (PBKDF2, may take several seconds)…")
        val payloadJson = app.withState { store -> StateJson.serializeBackup(store.state, store.device) }
        worker.execute {
            try {
                val envelope = SyncCodec.encrypt(payloadJson, pass)
                contentResolver.openOutputStream(uri)?.use { it.write(envelope.toByteArray(Charsets.UTF_8)) }
                    ?: throw IllegalStateException("Could not open destination file.")
                runOnUiThread {
                    backupBusy = false
                    setStatus("Encrypted backup exported. Secrets/tokens were excluded.")
                    addTranscript("Aegis", "Encrypted backup exported successfully.", UiStyle.SUCCESS)
                    renderCurrentTab()
                }
            } catch (e: Exception) {
                runOnUiThread {
                    backupBusy = false
                    setStatus("Backup export failed: ${e.message}")
                }
            }
        }
    }

    private fun handleImportBackupUri(uri: Uri) {
        val pass = pendingBackupPassphrase ?: return
        pendingBackupPassphrase = null
        if (backupBusy) return
        backupBusy = true
        setStatus("Decrypting and verifying backup…")
        worker.execute {
            try {
                val envelope = readUriText(uri)
                val plain = SyncCodec.decrypt(envelope, pass)
                val payload = StateJson.parseBackupPayload(plain) ?: throw IllegalStateException("Not a valid Aegis backup file.")
                runOnUiThread {
                    backupBusy = false
                    UiStyle.confirm(this, "Restore backup?", "This replaces your shared data on this device. Previous state is kept in state.json.bak.", "Restore") {
                        app.withState { store -> store.applyBackupPayload(payload) }
                        app.updateSyncServer()
                        app.rescheduleAll()
                        setStatus("Backup restored successfully.")
                        addTranscript("Aegis", "Encrypted backup restored.", UiStyle.SUCCESS)
                        renderCurrentTab()
                    }
                }
            } catch (e: Exception) {
                runOnUiThread {
                    backupBusy = false
                    UiStyle.info(this, "Restore failed", e.message ?: "Wrong passphrase or corrupt backup.")
                    setStatus("Restore failed.")
                }
            }
        }
    }

    private fun readUriText(uri: Uri): String {
        val stream = contentResolver.openInputStream(uri) ?: throw IllegalStateException("Could not open file.")
        stream.use { input ->
            val out = ByteArrayOutputStream()
            val buf = ByteArray(4096)
            var read: Int
            while (input.read(buf).also { read = it } != -1) {
                out.write(buf, 0, read)
                if (out.size() > 16 * 1024 * 1024) throw IllegalStateException("File exceeds 16 MB limit.")
            }
            return out.toString("UTF-8")
        }
    }

    // ------------------------------------------------------------------ Settings & permissions

    private fun openSettings() {
        conversationTurn++
        dialogueHistory.clear()
        followUpArmed = false
        stopRecognition()
        EntityDialogs.showSettingsDialog(
            this,
            app,
            speech,
            onSaved = {
                setStatus("Settings saved.")
                renderCurrentTab()
            },
            onExportBackup = { startExportBackup() },
            onImportBackup = { startImportBackup() },
            onToggleQuickVoice = { toggleQuickVoiceNotification() },
        )
    }

    private fun toggleQuickVoiceNotification() {
        if (app.quickVoiceEnabled && notificationsAllowed()) {
            app.quickVoiceEnabled = false
            NotificationHelper.cancelQuickVoice(this)
            setStatus("Quick voice notification disabled.")
        } else if (!notificationsAllowed()) {
            pendingPermissionAction = ACTION_QUICK_NOTIFICATION
            requestPermissions(arrayOf(Manifest.permission.POST_NOTIFICATIONS), REQUEST_PERMISSION)
        } else {
            app.quickVoiceEnabled = true
            NotificationHelper.showQuickVoice(this)
            setStatus("Quick voice notification enabled.")
        }
    }

    private fun notificationsAllowed(): Boolean =
        Build.VERSION.SDK_INT < 33 || checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        if (requestCode != REQUEST_PERMISSION) return
        val action = pendingPermissionAction
        pendingPermissionAction = null
        if (grantResults.firstOrNull() != PackageManager.PERMISSION_GRANTED) {
            setStatus("Permission denied; no microphone or notification action was started.")
            return
        }
        if (action == ACTION_VOICE) startVoiceCapture()
        if (action == ACTION_QUICK_NOTIFICATION) toggleQuickVoiceNotification()
    }

    private fun showSimulationDialog() {
        val container = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(18), dp(8), dp(18), 0)
        }
        val titleInput = UiStyle.textField(this, "Proposed commitment title", "New project")
        val minutesInput = UiStyle.textField(this, "Estimated minutes (next 7 days)", "180").apply {
            inputType = android.text.InputType.TYPE_CLASS_NUMBER
        }
        container.addView(UiStyle.muted(this, "Commitment title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(this, "Total minutes within 7 days"))
        container.addView(minutesInput)
        AlertDialog.Builder(this)
            .setTitle("What-if workload simulation")
            .setView(container)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Simulate") { _, _ ->
                val scenario = SimulationScenario().apply {
                    kind = "add_project"
                    title = titleInput.text.toString().trim().ifEmpty { "Proposed commitment" }
                    addedMinutes = (minutesInput.text.toString().trim().toIntOrNull() ?: 120).coerceAtLeast(15)
                }
                val sim = app.withState { store -> SimulationEngine.evaluate(store.state, scenario, TimeUtil.now()) }
                addTranscript("Aegis — Simulation", sim.summary, if (sim.feasible) UiStyle.SUCCESS else UiStyle.WARN)
                UiStyle.info(this, if (sim.feasible) "Feasible scenario" else "Overload / Trade-off", sim.summary)
                renderCurrentTab()
            }
            .show()
    }

    private fun handleVoiceLaunchIntent() {
        if (intent?.getBooleanExtra(EXTRA_START_VOICE, false) == true) {
            intent.removeExtra(EXTRA_START_VOICE)
            window.decorView.post { requestVoiceInput() }
        }
    }

    private fun addTranscript(speaker: String, message: String, color: Int) {
        transcript.add(Triple(speaker, message, color))
        while (transcript.size > 40) transcript.removeAt(0)
    }

    private fun setStatus(message: String) {
        if (::statusView.isInitialized) statusView.text = message.replace("\n", " ").trim()
    }

    companion object {
        const val EXTRA_START_VOICE = "startVoice"
        private const val REQUEST_GOOGLE_AUTH = 705
        private const val REQUEST_PERMISSION = 701
        private const val REQUEST_IMPORT_ROADMAP = 702
        private const val REQUEST_EXPORT_BACKUP = 703
        private const val REQUEST_IMPORT_BACKUP = 704
        private const val ACTION_VOICE = "voice"
        private const val ACTION_QUICK_NOTIFICATION = "quick-notification"
    }
}
