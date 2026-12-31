package com.aegis.voice

import android.app.Activity
import android.app.AlertDialog
import android.content.Context
import android.text.InputType
import android.widget.CheckBox
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.SeekBar
import android.widget.TextView
import com.aegis.voice.UiStyle.dp
import java.time.LocalTime

object EntityDialogs {

    fun showTaskEditor(
        context: Context,
        state: AegisState,
        existing: TaskItem?,
        onSaved: (TaskItem, Boolean) -> Unit, // (task, deleted)
    ) {
        val now = TimeUtil.now()
        var dueAt = existing?.dueAt ?: 0L
        val activeProjects = state.projects.filter { !it.deleted && (it.isActive || it.id == existing?.projectId) }
        val projectLabels = listOf("(No project)") + activeProjects.map { it.title }
        val selectedProject = existing?.projectId?.let { pid ->
            activeProjects.indexOfFirst { it.id == pid }.takeIf { it >= 0 }?.plus(1) ?: 0
        } ?: 0

        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Task title", existing?.title ?: "")
        val notesInput = UiStyle.textField(context, "Notes (optional)", existing?.notes ?: "", singleLine = false)
        val importanceSpinner = UiStyle.spinner(context, listOf("1 (Low)", "2", "3 (Normal)", "4 (High)", "5 (Critical)"), ((existing?.importance ?: 3) - 1).coerceIn(0, 4))
        val estimateInput = UiStyle.textField(context, "Estimate in minutes (0 = default)", if ((existing?.estimateMinutes ?: 0) > 0) existing!!.estimateMinutes.toString() else "")
        estimateInput.inputType = InputType.TYPE_CLASS_NUMBER
        val progressInput = UiStyle.textField(context, "Confirmed progress (min)", if ((existing?.confirmedProgressMinutes ?: 0) > 0) existing!!.confirmedProgressMinutes.toString() else "")
        progressInput.inputType = InputType.TYPE_CLASS_NUMBER
        val remainingInput = UiStyle.textField(context, "Remaining override (0 = auto)", if ((existing?.remainingMinutes ?: 0) > 0) existing!!.remainingMinutes.toString() else "")
        remainingInput.inputType = InputType.TYPE_CLASS_NUMBER
        val projectSpinner = UiStyle.spinner(context, projectLabels, selectedProject)
        val recurrenceInput = UiStyle.textField(context, "Recurrence (e.g. daily, weekdays, weekly:MON,WED)", existing?.recurrence ?: "")
        val dueLabel = UiStyle.body(context, if (dueAt > 0) "Due: ${TimeUtil.formatDateTime(dueAt)}" else "Due: none")
        val dueRow = UiStyle.row(context).apply {
            addView(UiStyle.secondaryButton(context, "Pick due") {
                UiStyle.pickDateTime(context, dueAt, LocalTime.of(18, 0)) { millis ->
                    dueAt = millis
                    dueLabel.text = "Due: ${TimeUtil.formatDateTime(dueAt)}"
                }
            })
            addView(UiStyle.spacer(context, 8))
            addView(UiStyle.secondaryButton(context, "Clear") {
                dueAt = 0L
                dueLabel.text = "Due: none"
            })
        }
        val statusSpinner = UiStyle.spinner(
            context,
            listOf("open", "done", "cancelled"),
            when (existing?.status?.lowercase()) {
                "done" -> 1
                "cancelled" -> 2
                else -> 0
            },
        )

        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Notes"))
        container.addView(notesInput)
        container.addView(UiStyle.muted(context, "Importance"))
        container.addView(importanceSpinner)
        container.addView(UiStyle.muted(context, "Estimate (minutes)"))
        container.addView(estimateInput)
        container.addView(UiStyle.muted(context, "Confirmed progress (minutes)"))
        container.addView(progressInput)
        container.addView(UiStyle.muted(context, "Remaining override (0 = auto)"))
        container.addView(remainingInput)
        container.addView(UiStyle.muted(context, "Project"))
        container.addView(projectSpinner)
        container.addView(UiStyle.muted(context, "Due date"))
        container.addView(dueLabel)
        container.addView(dueRow)
        container.addView(UiStyle.muted(context, "Recurrence"))
        container.addView(recurrenceInput)
        if (existing != null) {
            container.addView(UiStyle.muted(context, "Status"))
            container.addView(statusSpinner)
        }

        val builder = AlertDialog.Builder(context)
            .setTitle(if (existing == null) "New task" else "Edit task")
            .setView(ScrollView(context).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val title = titleInput.text.toString().trim()
                if (title.isEmpty()) {
                    UiStyle.info(context, "Missing title", "Enter a task title.")
                    return@setPositiveButton
                }
                val task = existing ?: TaskItem().apply { createdAt = now }
                val oldDue = task.dueAt
                val oldStatus = task.status
                task.title = title
                task.notes = notesInput.text.toString().trim()
                task.importance = importanceSpinner.selectedItemPosition + 1
                task.estimateMinutes = (estimateInput.text.toString().trim().toIntOrNull() ?: 0).coerceAtLeast(0)
                task.confirmedProgressMinutes = (progressInput.text.toString().trim().toIntOrNull() ?: 0).coerceAtLeast(0)
                task.remainingMinutes = (remainingInput.text.toString().trim().toIntOrNull() ?: 0).coerceAtLeast(0)
                task.projectId = if (projectSpinner.selectedItemPosition == 0) "" else activeProjects[projectSpinner.selectedItemPosition - 1].id
                task.recurrence = RecurrenceRules.normalize(recurrenceInput.text.toString())
                if (dueAt != oldDue) {
                    if (existing != null && oldDue > 0 && dueAt > 0) task.rescheduleCount++
                    task.dueAt = dueAt
                    task.reminderSentAt = 0L
                }
                if (existing != null) {
                    val newStatus = statusSpinner.selectedItem.toString()
                    task.status = newStatus
                    if (newStatus == "done" && oldStatus != "done") task.completedAt = now
                    else if (newStatus != "done") task.completedAt = 0L
                }
                task.updatedAt = now
                onSaved(task, false)
            }
        if (existing != null) {
            builder.setNeutralButton("Delete") { _, _ ->
                UiStyle.confirm(context, "Delete task", "Delete “${existing.title}”?", "Delete") {
                    existing.deleted = true
                    existing.updatedAt = TimeUtil.now()
                    onSaved(existing, true)
                }
            }
        }
        builder.show()
    }

    fun showProjectEditor(
        context: Context,
        state: AegisState,
        existing: ProjectItem?,
        onSaved: (ProjectItem, Boolean) -> Unit,
    ) {
        val now = TimeUtil.now()
        var deadline = existing?.deadline ?: 0L
        val goals = state.goals.filter { !it.deleted && (it.isActive || it.id == existing?.goalId) }
        val goalLabels = listOf("(No goal)") + goals.map { it.title }
        val selectedGoal = existing?.goalId?.let { gid ->
            goals.indexOfFirst { it.id == gid }.takeIf { it >= 0 }?.plus(1) ?: 0
        } ?: 0

        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Project title", existing?.title ?: "")
        val descInput = UiStyle.textField(context, "Description (optional)", existing?.description ?: "", singleLine = false)
        val importanceSpinner = UiStyle.spinner(context, listOf("1 (Low)", "2", "3 (Normal)", "4 (High)", "5 (Critical)"), ((existing?.importance ?: 3) - 1).coerceIn(0, 4))
        val minWeeklyInput = UiStyle.textField(context, "Protected weekly minutes (0 = none)", if ((existing?.minWeeklyMinutes ?: 0) > 0) existing!!.minWeeklyMinutes.toString() else "")
        minWeeklyInput.inputType = InputType.TYPE_CLASS_NUMBER
        val lifeAreaInput = UiStyle.textField(context, "Life area (optional)", existing?.lifeArea ?: "")
        val goalSpinner = UiStyle.spinner(context, goalLabels, selectedGoal)
        val deadlineLabel = UiStyle.body(context, if (deadline > 0) "Deadline: ${TimeUtil.formatDate(deadline)}" else "Deadline: none")
        val deadlineRow = UiStyle.row(context).apply {
            addView(UiStyle.secondaryButton(context, "Pick deadline") {
                UiStyle.pickDate(context, deadline) { millis ->
                    deadline = millis
                    deadlineLabel.text = "Deadline: ${TimeUtil.formatDate(deadline)}"
                }
            })
            addView(UiStyle.spacer(context, 8))
            addView(UiStyle.secondaryButton(context, "Clear") {
                deadline = 0L
                deadlineLabel.text = "Deadline: none"
            })
        }
        val statusSpinner = UiStyle.spinner(context, listOf("active", "paused", "done"), when (existing?.status?.lowercase()) {
            "paused" -> 1
            "done" -> 2
            else -> 0
        })

        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Description"))
        container.addView(descInput)
        container.addView(UiStyle.muted(context, "Importance"))
        container.addView(importanceSpinner)
        container.addView(UiStyle.muted(context, "Protected minimum weekly minutes"))
        container.addView(minWeeklyInput)
        container.addView(UiStyle.muted(context, "Life area (optional)"))
        container.addView(lifeAreaInput)
        container.addView(UiStyle.muted(context, "Linked goal"))
        container.addView(goalSpinner)
        container.addView(UiStyle.muted(context, "Deadline"))
        container.addView(deadlineLabel)
        container.addView(deadlineRow)
        if (existing != null) {
            container.addView(UiStyle.muted(context, "Status"))
            container.addView(statusSpinner)
        }

        val builder = AlertDialog.Builder(context)
            .setTitle(if (existing == null) "New project" else "Edit project")
            .setView(ScrollView(context).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val title = titleInput.text.toString().trim()
                if (title.isEmpty()) return@setPositiveButton
                val project = existing ?: ProjectItem().apply { createdAt = now }
                project.title = title
                project.description = descInput.text.toString().trim()
                project.importance = importanceSpinner.selectedItemPosition + 1
                project.minWeeklyMinutes = (minWeeklyInput.text.toString().trim().toIntOrNull() ?: 0).coerceAtLeast(0)
                project.lifeArea = lifeAreaInput.text.toString().trim()
                project.goalId = if (goalSpinner.selectedItemPosition == 0) "" else goals[goalSpinner.selectedItemPosition - 1].id
                project.deadline = deadline
                if (existing != null) project.status = statusSpinner.selectedItem.toString()
                project.updatedAt = now
                onSaved(project, false)
            }
        if (existing != null) {
            builder.setNeutralButton("Delete") { _, _ ->
                UiStyle.confirm(context, "Delete project", "Delete project “${existing.title}”?", "Delete") {
                    existing.deleted = true
                    existing.updatedAt = TimeUtil.now()
                    onSaved(existing, true)
                }
            }
        }
        builder.show()
    }

    fun showGoalEditor(
        context: Context,
        existing: GoalItem?,
        onSaved: (GoalItem, Boolean) -> Unit,
    ) {
        val now = TimeUtil.now()
        var targetDate = existing?.targetDate ?: 0L
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Goal title", existing?.title ?: "")
        val descInput = UiStyle.textField(context, "Description (optional)", existing?.description ?: "", singleLine = false)
        val horizonInput = UiStyle.textField(context, "Horizon (e.g. semester, quarter, year)", existing?.horizon ?: "")
        val importanceSpinner = UiStyle.spinner(context, listOf("1 (Low)", "2", "3 (Normal)", "4 (High)", "5 (Critical)"), ((existing?.importance ?: 3) - 1).coerceIn(0, 4))
        val targetLabel = UiStyle.body(context, if (targetDate > 0) "Target: ${TimeUtil.formatDate(targetDate)}" else "Target date: none")
        val targetRow = UiStyle.row(context).apply {
            addView(UiStyle.secondaryButton(context, "Pick date") {
                UiStyle.pickDate(context, targetDate) { millis ->
                    targetDate = millis
                    targetLabel.text = "Target: ${TimeUtil.formatDate(targetDate)}"
                }
            })
            addView(UiStyle.spacer(context, 8))
            addView(UiStyle.secondaryButton(context, "Clear") {
                targetDate = 0L
                targetLabel.text = "Target date: none"
            })
        }
        val statusSpinner = UiStyle.spinner(context, listOf("active", "paused", "done"), when (existing?.status?.lowercase()) {
            "paused" -> 1
            "done" -> 2
            else -> 0
        })

        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Description"))
        container.addView(descInput)
        container.addView(UiStyle.muted(context, "Horizon"))
        container.addView(horizonInput)
        container.addView(UiStyle.muted(context, "Importance"))
        container.addView(importanceSpinner)
        container.addView(UiStyle.muted(context, "Target date"))
        container.addView(targetLabel)
        container.addView(targetRow)
        if (existing != null) {
            container.addView(UiStyle.muted(context, "Status"))
            container.addView(statusSpinner)
        }

        val builder = AlertDialog.Builder(context)
            .setTitle(if (existing == null) "New goal" else "Edit goal")
            .setView(ScrollView(context).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val title = titleInput.text.toString().trim()
                if (title.isEmpty()) return@setPositiveButton
                val goal = existing ?: GoalItem().apply { createdAt = now }
                goal.title = title
                goal.description = descInput.text.toString().trim()
                goal.horizon = horizonInput.text.toString().trim()
                goal.importance = importanceSpinner.selectedItemPosition + 1
                goal.targetDate = targetDate
                if (existing != null) goal.status = statusSpinner.selectedItem.toString()
                goal.updatedAt = now
                onSaved(goal, false)
            }
        if (existing != null) {
            builder.setNeutralButton("Delete") { _, _ ->
                UiStyle.confirm(context, "Delete goal", "Delete goal “${existing.title}”?", "Delete") {
                    existing.deleted = true
                    existing.updatedAt = TimeUtil.now()
                    onSaved(existing, true)
                }
            }
        }
        builder.show()
    }

    fun showEventEditor(
        context: Context,
        existing: CalendarEvent?,
        onSaved: (CalendarEvent, Boolean) -> Unit,
    ) {
        val now = TimeUtil.now()
        var startAt = existing?.startAt?.takeIf { it > 0 } ?: (now + 3600000L)
        var endAt = existing?.endAt?.takeIf { it > startAt } ?: (startAt + 3600000L)
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Event title", existing?.title ?: "")
        val notesInput = UiStyle.textField(context, "Notes (optional)", existing?.notes ?: "", singleLine = false)
        val allDayCheck = CheckBox(context).apply { text = "All day event"; isChecked = existing?.allDay ?: false }
        val busyCheck = CheckBox(context).apply { text = "Counts as busy time"; isChecked = existing?.busy ?: true }
        val startLabel = UiStyle.body(context, "Start: ${TimeUtil.formatDateTime(startAt)}")
        val endLabel = UiStyle.body(context, "End: ${TimeUtil.formatDateTime(endAt)}")

        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Notes"))
        container.addView(notesInput)
        container.addView(allDayCheck)
        container.addView(busyCheck)
        container.addView(startLabel)
        container.addView(UiStyle.secondaryButton(context, "Pick start") {
            UiStyle.pickDateTime(context, startAt, LocalTime.of(10, 0)) { millis ->
                val duration = Math.max(1800000L, endAt - startAt)
                startAt = millis
                if (endAt <= startAt) endAt = startAt + duration
                startLabel.text = "Start: ${TimeUtil.formatDateTime(startAt)}"
                endLabel.text = "End: ${TimeUtil.formatDateTime(endAt)}"
            }
        })
        container.addView(endLabel)
        container.addView(UiStyle.secondaryButton(context, "Pick end") {
            UiStyle.pickDateTime(context, endAt, LocalTime.of(11, 0)) { millis ->
                endAt = millis
                endLabel.text = "End: ${TimeUtil.formatDateTime(endAt)}"
            }
        })

        val builder = AlertDialog.Builder(context)
            .setTitle(if (existing == null) "New event" else "Edit event")
            .setView(ScrollView(context).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val title = titleInput.text.toString().trim()
                if (title.isEmpty()) return@setPositiveButton
                val item = existing ?: CalendarEvent().apply { createdAt = now; source = "manual" }
                item.title = title
                item.notes = notesInput.text.toString().trim()
                item.allDay = allDayCheck.isChecked
                item.busy = if (item.allDay) false else busyCheck.isChecked
                if (item.allDay) {
                    val day = TimeUtil.dateOnly(startAt)
                    item.startAt = TimeUtil.dayStart(day)
                    item.endAt = TimeUtil.dayStart(day.plusDays(1))
                } else {
                    item.startAt = startAt
                    item.endAt = if (endAt > startAt) endAt else startAt + 3600000L
                }
                item.updatedAt = now
                onSaved(item, false)
            }
        if (existing != null) {
            builder.setNeutralButton("Delete") { _, _ ->
                UiStyle.confirm(context, "Delete event", "Delete “${existing.title}”?", "Delete") {
                    existing.deleted = true
                    existing.updatedAt = TimeUtil.now()
                    onSaved(existing, true)
                }
            }
        }
        builder.show()
    }

    fun showMemoryEditor(
        context: Context,
        existing: MemoryItem?,
        onSaved: (MemoryItem, Boolean) -> Unit,
    ) {
        val now = TimeUtil.now()
        val categories = listOf("fact", "preference", "routine", "constraint", "note")
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Short title", existing?.title ?: "")
        val contentInput = UiStyle.textField(context, "What should Aegis remember?", existing?.content ?: "", singleLine = false)
        val catSpinner = UiStyle.spinner(context, categories, categories.indexOf(existing?.category?.lowercase()).coerceAtLeast(0))
        val importanceSpinner = UiStyle.spinner(context, listOf("1", "2", "3", "4", "5"), ((existing?.importance ?: 3) - 1).coerceIn(0, 4))
        val pinnedCheck = CheckBox(context).apply { text = "Pinned (always included in AI context)"; isChecked = existing?.pinned ?: false }

        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Content"))
        container.addView(contentInput)
        container.addView(UiStyle.muted(context, "Category"))
        container.addView(catSpinner)
        container.addView(UiStyle.muted(context, "Importance"))
        container.addView(importanceSpinner)
        container.addView(pinnedCheck)

        val builder = AlertDialog.Builder(context)
            .setTitle(if (existing == null) "New memory" else "Edit memory")
            .setView(ScrollView(context).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                val content = contentInput.text.toString().trim()
                if (content.isEmpty()) return@setPositiveButton
                val item = existing ?: MemoryItem().apply { createdAt = now; source = "user" }
                item.title = titleInput.text.toString().trim().ifEmpty { content.take(40) }
                item.content = content
                item.category = catSpinner.selectedItem.toString()
                item.importance = importanceSpinner.selectedItemPosition + 1
                item.pinned = pinnedCheck.isChecked
                item.updatedAt = now
                onSaved(item, false)
            }
        if (existing != null) {
            builder.setNeutralButton("Forget") { _, _ ->
                UiStyle.confirm(context, "Forget memory", "Delete memory “${existing.title}”?", "Forget") {
                    existing.deleted = true
                    existing.updatedAt = TimeUtil.now()
                    onSaved(existing, true)
                }
            }
        }
        builder.show()
    }

    fun showLogWorkDialog(context: Context, title: String, onLogged: (Int, String) -> Unit) {
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val minutesInput = UiStyle.textField(context, "Minutes worked", "30").apply {
            inputType = InputType.TYPE_CLASS_NUMBER
        }
        val noteInput = UiStyle.textField(context, "Optional note", "")
        container.addView(UiStyle.muted(context, "Minutes"))
        container.addView(minutesInput)
        container.addView(UiStyle.muted(context, "Note"))
        container.addView(noteInput)
        AlertDialog.Builder(context)
            .setTitle("Log work — $title")
            .setView(container)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Log") { _, _ ->
                val minutes = minutesInput.text.toString().trim().toIntOrNull() ?: 0
                if (minutes <= 0) return@setPositiveButton
                onLogged(minutes, noteInput.text.toString().trim())
            }
            .show()
    }

    fun showSeriesEditor(
        context: Context,
        onSaved: (RecurringSeries) -> Unit,
    ) {
        val now = TimeUtil.now()
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val titleInput = UiStyle.textField(context, "Recurring commitment title", "")
        val rules = listOf("daily", "weekdays", "weekly", "monthly", "weekly:MON,WED,FRI")
        val ruleSpinner = UiStyle.spinner(context, rules, 0)
        val estimateInput = UiStyle.textField(context, "Estimate per occurrence (min)", "30").apply {
            inputType = InputType.TYPE_CLASS_NUMBER
        }
        val policies = listOf("skip", "carry", "accumulate", "review")
        val policySpinner = UiStyle.spinner(context, policies, 0)
        container.addView(UiStyle.muted(context, "Title"))
        container.addView(titleInput)
        container.addView(UiStyle.muted(context, "Schedule rule"))
        container.addView(ruleSpinner)
        container.addView(UiStyle.muted(context, "Minutes per occurrence"))
        container.addView(estimateInput)
        container.addView(UiStyle.muted(context, "Missed-occurrence policy"))
        container.addView(policySpinner)

        AlertDialog.Builder(context)
            .setTitle("New recurring series")
            .setView(container)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Create") { _, _ ->
                val title = titleInput.text.toString().trim()
                if (title.isEmpty()) return@setPositiveButton
                val series = RecurringSeries().apply {
                    this.title = title
                    this.recurrence = ruleSpinner.selectedItem.toString()
                    this.estimateMinutes = (estimateInput.text.toString().toIntOrNull() ?: 30).coerceAtLeast(5)
                    this.missedPolicy = policySpinner.selectedItem.toString()
                    this.startDate = TimeUtil.dateKey(now)
                    this.dueMinuteOfDay = 18 * 60
                    this.createdAt = now
                    this.updatedAt = now
                }
                onSaved(series)
            }
            .show()
    }

    fun showPassphraseDialog(context: Context, title: String, confirmTwice: Boolean, onResult: (String) -> Unit) {
        val container = LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(context.dp(18), context.dp(8), context.dp(18), 0)
        }
        val first = UiStyle.textField(context, "Passphrase").apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val second = UiStyle.textField(context, "Confirm passphrase").apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        container.addView(UiStyle.muted(context, "Passphrase (never stored in backup files)"))
        container.addView(first)
        if (confirmTwice) container.addView(second)
        AlertDialog.Builder(context)
            .setTitle(title)
            .setView(container)
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Continue") { _, _ ->
                val p1 = first.text.toString()
                if (p1.isEmpty()) {
                    UiStyle.info(context, "Passphrase required", "Enter a non-empty passphrase.")
                    return@setPositiveButton
                }
                if (confirmTwice && p1 != second.text.toString()) {
                    UiStyle.info(context, "Mismatch", "The two passphrases do not match.")
                    return@setPositiveButton
                }
                onResult(p1)
            }
            .show()
    }

    fun showSettingsDialog(
        activity: Activity,
        app: AegisApp,
        speech: AndroidSpeechService,
        onSaved: () -> Unit,
        onExportBackup: () -> Unit,
        onImportBackup: () -> Unit,
        onToggleQuickVoice: () -> Unit,
    ) {
        val (s, d, sec) = app.withState { store ->
            Triple(
                StateJson.settingsFromJson(StateJson.settingsToJson(store.state.settings)),
                store.device.copy(),
                StateJson.secretsFromJson(StateJson.secretsToJson(store.secrets).toString()),
            )
        }
        val container = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(18), activity.dp(8), activity.dp(18), activity.dp(12))
        }
        fun numField(value: Int) = UiStyle.textField(activity, "", value.toString()).apply {
            inputType = InputType.TYPE_CLASS_NUMBER
        }
        fun hhmmField(minute: Int) = UiStyle.textField(activity, "HH:mm", TimeUtil.formatMinuteOfDay(minute))
        fun addLabeled(label: String, view: android.view.View) {
            container.addView(UiStyle.muted(activity, label))
            container.addView(view)
        }

        // General
        container.addView(UiStyle.heading(activity, "General & Capacity", 15f))
        val userName = UiStyle.textField(activity, "Your name (optional)", s.userName)
        val dailyCap = numField(s.dailyCapacityMinutes)
        val weekendCap = numField(s.weekendCapacityMinutes)
        val workStart = hhmmField(s.workdayStartMinute)
        val workEnd = hhmmField(s.workdayEndMinute)
        val buffer = numField(s.bufferMinutes)
        val defaultTaskMin = numField(s.defaultTaskMinutes)
        val reminderLead = numField(s.reminderLeadMinutes)
        val neglectDays = numField(s.neglectDays)
        val overcommitPct = numField(Math.round(s.overcommitThreshold * 100).toInt())
        val distractionAlertMin = numField(s.distractionAlertMinutes)
        val proactive = CheckBox(activity).apply { text = "Daily proactive risk heads-up"; isChecked = s.proactiveReminders }
        addLabeled("Name", userName)
        addLabeled("Weekday capacity (minutes)", dailyCap)
        addLabeled("Weekend capacity (minutes)", weekendCap)
        addLabeled("Workday start (HH:mm)", workStart)
        addLabeled("Workday end (HH:mm)", workEnd)
        addLabeled("Daily buffer (minutes)", buffer)
        addLabeled("Default task estimate (minutes)", defaultTaskMin)
        addLabeled("Reminder lead time (minutes)", reminderLead)
        addLabeled("Neglect warning threshold (days)", neglectDays)
        addLabeled("Overcommit threshold (%)", overcommitPct)
        addLabeled("Distraction alert threshold (min/hour)", distractionAlertMin)
        container.addView(proactive)

        // Briefings
        container.addView(UiStyle.heading(activity, "Briefings", 15f))
        val morningCheck = CheckBox(activity).apply { text = "Morning briefing"; isChecked = s.morningBriefingEnabled }
        val morningTime = hhmmField(s.morningBriefingMinute)
        val eveningCheck = CheckBox(activity).apply { text = "Evening review"; isChecked = s.eveningBriefingEnabled }
        val eveningTime = hhmmField(s.eveningBriefingMinute)
        val weeklyCheck = CheckBox(activity).apply { text = "Weekly review"; isChecked = s.weeklyBriefingEnabled }
        val weekdays = listOf("Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday")
        val weeklyDay = UiStyle.spinner(activity, weekdays, (s.weeklyBriefingDay - 1).coerceIn(0, 6))
        val weeklyTime = hhmmField(s.weeklyBriefingMinute)
        container.addView(morningCheck); addLabeled("Morning time (HH:mm)", morningTime)
        container.addView(eveningCheck); addLabeled("Evening time (HH:mm)", eveningTime)
        container.addView(weeklyCheck); addLabeled("Weekly day", weeklyDay); addLabeled("Weekly time (HH:mm)", weeklyTime)

        // Voice
        container.addView(UiStyle.heading(activity, "Voice (this device)", 15f))
        val localVoices = speech.availableVoices()
        val voiceItems = listOf("System offline default") + localVoices
        val voiceSpinner = UiStyle.spinner(activity, voiceItems, voiceItems.indexOf(d.voiceName).coerceAtLeast(0))
        val styles = listOf("Minimal", "Professional", "Direct", "Strict", "Calm")
        val styleSpinner = UiStyle.spinner(activity, styles, styles.indexOf(d.communicationStyle).coerceAtLeast(0))
        val rateBar = SeekBar(activity).apply { max = 20; progress = (d.speakingRate + 10).coerceIn(0, 20) }
        val volBar = SeekBar(activity).apply { max = 100; progress = d.volume.coerceIn(0, 100) }
        val quietStart = hhmmField(d.quietStartMinute)
        val quietEnd = hhmmField(d.quietEndMinute)
        val speakRem = CheckBox(activity).apply { text = "Speak reminders outside quiet hours"; isChecked = d.speakReminders }
        addLabeled("Offline voice", voiceSpinner)
        addLabeled("Communication style", styleSpinner)
        addLabeled("Speaking rate (-10 to +10)", rateBar)
        addLabeled("Volume (0 to 100)", volBar)
        addLabeled("Quiet hours start (HH:mm)", quietStart)
        addLabeled("Quiet hours end (HH:mm)", quietEnd)
        container.addView(speakRem)
        container.addView(UiStyle.row(activity).apply {
            addView(UiStyle.secondaryButton(activity, "Test voice") {
                val preview = d.copy().apply {
                    voiceName = if (voiceSpinner.selectedItemPosition == 0) "" else voiceSpinner.selectedItem.toString()
                    communicationStyle = styleSpinner.selectedItem.toString()
                    speakingRate = rateBar.progress - 10
                    volume = volBar.progress
                }
                speech.speak("Hello, this is Aegis. Offline voice output is working.", preview, userInitiated = true)
            })
            addView(UiStyle.spacer(activity, 8))
            addView(UiStyle.secondaryButton(activity, if (app.quickVoiceEnabled) "Disable quick notif" else "Enable quick notif") {
                onToggleQuickVoice()
            })
        })
        container.addView(UiStyle.muted(activity, "Wake-word listening is disabled. Speech runs only after explicit Push to talk, the notification action, or the Quick Settings tile."))

        // AI & Google
        container.addView(UiStyle.heading(activity, "Optional AI & Google Calendar", 15f))
        val llmEnabled = CheckBox(activity).apply { text = "Enable optional OpenAI-compatible AI"; isChecked = d.llmEnabled }
        val llmBaseUrl = UiStyle.textField(activity, "http://192.168.1.10:11434/v1", d.llmBaseUrl)
        val llmModel = UiStyle.textField(activity, "llama3.1", d.llmModel)
        val llmKey = UiStyle.textField(activity, "API key (blank for local Ollama)", sec.llmApiKey).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val councilLlm = CheckBox(activity).apply { text = "Add AI advisor voice to Council mode"; isChecked = d.councilUseLlm }
        val googleClientId = UiStyle.textField(activity, "Android/Desktop OAuth Client ID (optional for Play Services)", d.googleClientId)
        val googleClientSecret = UiStyle.textField(activity, "Client Secret (Desktop only; blank for Android)", sec.googleClientSecret).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val googleCalId = UiStyle.textField(activity, "primary", d.googleCalendarId)
        val autoGoogleCheck = CheckBox(activity).apply { text = "Auto-sync Google Calendar in background"; isChecked = d.autoGoogleSyncEnabled }
        val googleInterval = numField(d.googleSyncIntervalMinutes)
        container.addView(llmEnabled)
        addLabeled("LLM Base URL", llmBaseUrl)
        addLabeled("LLM Model", llmModel)
        addLabeled("LLM API key (encrypted in Keystore)", llmKey)
        container.addView(councilLlm)
        addLabeled("Google Client ID", googleClientId)
        addLabeled("Google Client Secret (encrypted)", googleClientSecret)
        addLabeled("Google Calendar ID", googleCalId)
        container.addView(autoGoogleCheck)
        addLabeled("Google sync interval (minutes)", googleInterval)

        // Sync & Backup
        container.addView(UiStyle.heading(activity, "Sync & Encrypted Backup", 15f))
        val deviceName = UiStyle.textField(activity, "Device name", d.deviceName)
        val syncServerCheck = CheckBox(activity).apply { text = "Run LAN sync server on this phone"; isChecked = d.syncServerEnabled }
        val autoSyncCheck = CheckBox(activity).apply { text = "Auto-sync with peer in background"; isChecked = d.autoSyncEnabled }
        val syncInterval = numField(d.syncIntervalMinutes)
        val syncPort = numField(d.syncPort)
        val syncPeer = UiStyle.textField(activity, "http://192.168.1.10:8765", d.syncPeerUrl)
        val syncPass = UiStyle.textField(activity, "Shared sync passphrase", sec.syncPassphrase).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val ips = AegisApp.localIpAddresses()
        val ipInfo = if (ips.isNotEmpty()) "This phone's LAN address: http://${ips.first()}:${d.syncPort}" else "No LAN IPv4 address detected."
        addLabeled("Device name", deviceName)
        container.addView(syncServerCheck)
        container.addView(autoSyncCheck)
        addLabeled("Auto-sync interval (minutes)", syncInterval)
        addLabeled("Sync server port", syncPort)
        container.addView(UiStyle.muted(activity, ipInfo))
        addLabeled("Peer URL (Windows PC)", syncPeer)
        addLabeled("Sync passphrase (encrypted in Keystore)", syncPass)
        container.addView(UiStyle.row(activity).apply {
            addView(UiStyle.secondaryButton(activity, "Export backup") { onExportBackup() })
            addView(UiStyle.spacer(activity, 8))
            addView(UiStyle.secondaryButton(activity, "Import backup") { onImportBackup() })
        })

        AlertDialog.Builder(activity)
            .setTitle("Aegis Settings")
            .setView(ScrollView(activity).apply { addView(container) })
            .setNegativeButton("Cancel", null)
            .setPositiveButton("Save") { _, _ ->
                try {
                    val ws = TimeUtil.parseHhMm(workStart.text.toString()) ?: throw IllegalArgumentException("Workday start must be HH:mm")
                    val we = TimeUtil.parseHhMm(workEnd.text.toString()) ?: throw IllegalArgumentException("Workday end must be HH:mm")
                    val mt = TimeUtil.parseHhMm(morningTime.text.toString()) ?: throw IllegalArgumentException("Morning time must be HH:mm")
                    val et = TimeUtil.parseHhMm(eveningTime.text.toString()) ?: throw IllegalArgumentException("Evening time must be HH:mm")
                    val wt = TimeUtil.parseHhMm(weeklyTime.text.toString()) ?: throw IllegalArgumentException("Weekly time must be HH:mm")
                    val qs = TimeUtil.parseHhMm(quietStart.text.toString()) ?: throw IllegalArgumentException("Quiet start must be HH:mm")
                    val qe = TimeUtil.parseHhMm(quietEnd.text.toString()) ?: throw IllegalArgumentException("Quiet end must be HH:mm")

                    app.withState { store ->
                        val shared = store.state.settings
                        shared.userName = userName.text.toString().trim()
                        shared.dailyCapacityMinutes = (dailyCap.text.toString().toIntOrNull() ?: shared.dailyCapacityMinutes).coerceAtLeast(0)
                        shared.weekendCapacityMinutes = (weekendCap.text.toString().toIntOrNull() ?: shared.weekendCapacityMinutes).coerceAtLeast(0)
                        shared.workdayStartMinute = ws
                        shared.workdayEndMinute = if (we > ws) we else Math.min(1440, ws + 60)
                        shared.bufferMinutes = (buffer.text.toString().toIntOrNull() ?: shared.bufferMinutes).coerceAtLeast(0)
                        shared.defaultTaskMinutes = (defaultTaskMin.text.toString().toIntOrNull() ?: shared.defaultTaskMinutes).coerceAtLeast(5)
                        shared.reminderLeadMinutes = (reminderLead.text.toString().toIntOrNull() ?: shared.reminderLeadMinutes).coerceAtLeast(0)
                        shared.neglectDays = (neglectDays.text.toString().toIntOrNull() ?: shared.neglectDays).coerceAtLeast(1)
                        shared.overcommitThreshold = ((overcommitPct.text.toString().toIntOrNull() ?: 100).coerceIn(50, 300)) / 100.0
                        shared.distractionAlertMinutes = (distractionAlertMin.text.toString().toIntOrNull() ?: shared.distractionAlertMinutes).coerceAtLeast(1)
                        shared.proactiveReminders = proactive.isChecked
                        shared.morningBriefingEnabled = morningCheck.isChecked
                        shared.morningBriefingMinute = mt
                        shared.eveningBriefingEnabled = eveningCheck.isChecked
                        shared.eveningBriefingMinute = et
                        shared.weeklyBriefingEnabled = weeklyCheck.isChecked
                        shared.weeklyBriefingDay = weeklyDay.selectedItemPosition + 1
                        shared.weeklyBriefingMinute = wt
                        shared.updatedAt = TimeUtil.now()

                        val dev = store.device
                        dev.deviceName = deviceName.text.toString().trim().ifEmpty { dev.deviceName }
                        dev.voiceName = if (voiceSpinner.selectedItemPosition == 0) "" else voiceSpinner.selectedItem.toString()
                        dev.communicationStyle = styleSpinner.selectedItem.toString()
                        dev.speakingRate = rateBar.progress - 10
                        dev.volume = volBar.progress
                        dev.quietStartMinute = qs
                        dev.quietEndMinute = qe
                        dev.speakReminders = speakRem.isChecked
                        dev.llmEnabled = llmEnabled.isChecked
                        dev.llmBaseUrl = llmBaseUrl.text.toString().trim()
                        dev.llmModel = llmModel.text.toString().trim()
                        dev.councilUseLlm = councilLlm.isChecked
                        dev.googleClientId = googleClientId.text.toString().trim()
                        dev.googleCalendarId = googleCalId.text.toString().trim().ifEmpty { "primary" }
                        dev.autoGoogleSyncEnabled = autoGoogleCheck.isChecked
                        dev.googleSyncIntervalMinutes = (googleInterval.text.toString().toIntOrNull() ?: 30).coerceIn(5, 1440)
                        dev.syncServerEnabled = syncServerCheck.isChecked
                        dev.autoSyncEnabled = autoSyncCheck.isChecked
                        dev.syncIntervalMinutes = (syncInterval.text.toString().toIntOrNull() ?: 5).coerceIn(1, 1440)
                        dev.syncPort = (syncPort.text.toString().toIntOrNull() ?: 8765).coerceIn(1024, 65535)
                        dev.syncPeerUrl = syncPeer.text.toString().trim()

                        val secret = store.secrets
                        secret.llmApiKey = llmKey.text.toString()
                        secret.googleClientSecret = googleClientSecret.text.toString()
                        secret.syncPassphrase = syncPass.text.toString()

                        store.saveAll()
                    }
                    app.updateSyncServer()
                    app.rescheduleAll()
                    onSaved()
                } catch (exception: Exception) {
                    UiStyle.info(activity, "Settings not saved", exception.message ?: "Check your inputs.")
                }
            }
            .show()
    }
}
