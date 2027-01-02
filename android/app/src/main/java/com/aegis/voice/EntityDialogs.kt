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

        // Focus & distraction coaching
        container.addView(UiStyle.heading(activity, "Focus & Distraction Coaching", 15f))
        val weeklyGoal = numField(d.weeklyFocusGoalMinutes)
        val interventions = UiStyle.checkBox(activity, "Enable progressive anti-doomscrolling interventions", d.distractionInterventionsEnabled)
        val stage1 = numField(d.distractionStage1Minutes)
        val stage2 = numField(d.distractionStage2Minutes)
        val stage3 = numField(d.distractionStage3Minutes)
        val stage4 = numField(d.distractionStage4Minutes)
        val restriction = UiStyle.checkBox(activity, "Optional focus restriction at the final stage (returns to home screen on Android / minimizes distracting window on Windows)", d.distractionRestrictionEnabled)
        val allowEdu = UiStyle.checkBox(activity, "Do not flag educational or reference use", d.allowEducationalContent)
        val allowComms = UiStyle.checkBox(activity, "Do not flag essential communication", d.allowEssentialCommunication)
        addLabeled("Weekly focus goal (minutes)", weeklyGoal)
        container.addView(interventions)
        addLabeled("Stage 1 reminder after (minutes)", stage1)
        addLabeled("Stage 2 direct warning after (minutes)", stage2)
        addLabeled("Stage 3 spoken intervention after (minutes)", stage3)
        addLabeled("Stage 4 final intervention after (minutes)", stage4)
        container.addView(restriction)
        container.addView(allowEdu)
        container.addView(allowComms)
        container.addView(UiStyle.muted(activity, "Only app labels and focus/neutral/distraction categories are stored. Intentional breaks and planned recreation are respected. Interventions are progressive and never use OS security bypasses."))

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
            addView(UiStyle.secondaryButton(activity, "Preview voice") {
                val preview = d.copy().apply {
                    voiceName = if (voiceSpinner.selectedItemPosition == 0) "" else voiceSpinner.selectedItem.toString()
                    communicationStyle = styleSpinner.selectedItem.toString()
                    speakingRate = rateBar.progress - 10
                    volume = volBar.progress
                }
                speech.speak("Hello, this is Aegis. Voice output is working.", preview, userInitiated = true, secrets = sec)
            })
            addView(UiStyle.spacer(activity, 8))
            addView(UiStyle.secondaryButton(activity, if (app.quickVoiceEnabled) "Disable quick notif" else "Enable quick notif") {
                onToggleQuickVoice()
            })
        })
        container.addView(UiStyle.muted(activity, "Wake-word listening is disabled. Speech runs only after explicit Push to talk, the notification action, or the Quick Settings tile."))

        // AI & Google
        container.addView(UiStyle.heading(activity, "Optional AI & Google Calendar", 15f))
        val llmEnabled = CheckBox(activity).apply { text = "Enable optional OpenAI-compatible AI"; isChecked = d.llmEnabled; setTextColor(UiStyle.TEXT) }
        val llmBaseUrl = UiStyle.textField(activity, "https://api.groq.com/openai/v1", d.llmBaseUrl)
        val llmModel = UiStyle.textField(activity, "Model identifier", d.llmModel)
        val llmKey = UiStyle.textField(activity, "API key (blank for local servers)", sec.llmApiKey).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val ttsEnabled = UiStyle.checkBox(activity, "Use Groq cloud text-to-speech (falls back to offline voice)", d.useCloudTts)
        val ttsUrl = UiStyle.textField(activity, "Cloud voice endpoint", d.ttsBaseUrl)
        val ttsModel = UiStyle.textField(activity, "Cloud voice model", d.ttsModel)
        val ttsVoice = UiStyle.textField(activity, "Cloud voice name (for example autumn)", d.ttsVoice)
        val fallbackEnabled = UiStyle.checkBox(activity, "Fall back to local Ollama when primary is unavailable", d.llmFallbackEnabled)
        val fallbackUrl = UiStyle.textField(activity, "Local fallback URL (localhost only)", d.llmFallbackBaseUrl)
        val fallbackModel = UiStyle.textField(activity, "Installed local fallback model", d.llmFallbackModel)
        val minimal = CheckBox(activity).apply { text = "Minimal context"; isChecked = d.llmMinimalContext }
        val shareTasks = CheckBox(activity).apply { text = "Share task details"; isChecked = d.llmShareTasks }
        val shareCalendar = CheckBox(activity).apply { text = "Share calendar events"; isChecked = d.llmShareCalendar }
        val shareMemories = CheckBox(activity).apply { text = "Share saved memories"; isChecked = d.llmShareMemories }
        val shareBehavior = CheckBox(activity).apply { text = "Share recent work and activity totals"; isChecked = d.llmShareBehavior }
        val sharing = listOf(shareTasks, shareCalendar, shareMemories, shareBehavior)
        sharing.forEach { it.isEnabled = !minimal.isChecked }
        minimal.setOnCheckedChangeListener { _, checked -> sharing.forEach { it.isEnabled = !checked } }
        val budget = numField(d.llmDailyBudget)
        llmBaseUrl.addTextChangedListener(object : android.text.TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: android.text.Editable?) {
                llmModel.text.clear()
                llmKey.text.clear()
                minimal.isChecked = true
                sharing.forEach { it.isChecked = false }
            }
        })
        val shareTranscript = CheckBox(activity).apply { text = "Allow the reasoning provider to receive voice transcripts"; isChecked = d.llmShareVoiceTranscript }
        val shareHistory = CheckBox(activity).apply { text = "Include recent conversation turns"; isChecked = d.llmShareHistory }
        val shareProjects = CheckBox(activity).apply { text = "Share project information with AI tools"; isChecked = d.llmShareProjects }
        val nativeTools = CheckBox(activity).apply { text = "Use native function calling (compatible models)"; isChecked = d.llmNativeTools }
        val streamAi = CheckBox(activity).apply { text = "Stream replies in structured JSON mode"; isChecked = d.llmStreaming }
        val councilLlm = CheckBox(activity).apply { text = "Add AI advisor voice to Council mode"; isChecked = d.councilUseLlm }
        val googleClientId = UiStyle.textField(activity, "Android/Desktop OAuth Client ID (optional for Play Services)", d.googleClientId)
        val googleClientSecret = UiStyle.textField(activity, "Client Secret (Desktop only; blank for Android)", sec.googleClientSecret).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val googleCalId = UiStyle.textField(activity, "primary", d.googleCalendarId)
        val autoGoogleCheck = CheckBox(activity).apply { text = "Auto-sync Google Calendar in background"; isChecked = d.autoGoogleSyncEnabled }
        val googleInterval = numField(d.googleSyncIntervalMinutes)
        container.addView(llmEnabled)
        container.addView(UiStyle.secondaryButton(activity, "Apply Groq defaults") {
            val preview = d.copy()
            Onboarding.applyGroqDefaults(preview, enableTranscription = true)
            llmEnabled.isChecked = preview.llmEnabled
            llmBaseUrl.setText(preview.llmBaseUrl)
            llmModel.setText(preview.llmModel)
            ttsUrl.setText(preview.ttsBaseUrl)
            ttsModel.setText(preview.ttsModel)
            ttsVoice.setText(preview.ttsVoice)
            fallbackUrl.setText(preview.llmFallbackBaseUrl)
            fallbackModel.setText(preview.llmFallbackModel)
        })
        container.addView(UiStyle.secondaryButton(activity, "Choose provider preset") {
            val names = AiAssistance.presets.keys.toTypedArray()
            AlertDialog.Builder(activity).setTitle("AI provider preset").setItems(names) { _, index ->
                llmBaseUrl.setText(AiAssistance.presets.getValue(names[index]))
                llmBaseUrl.requestFocus()
            }.show()
        })
        addLabeled("Base URL", llmBaseUrl)
        addLabeled("LLM Model", llmModel)
        addLabeled("LLM API key (encrypted in Keystore)", llmKey)
        container.addView(ttsEnabled)
        addLabeled("Cloud voice endpoint", ttsUrl)
        addLabeled("Cloud voice model", ttsModel)
        addLabeled("Cloud voice name", ttsVoice)
        container.addView(fallbackEnabled)
        addLabeled("Local fallback URL (localhost only)", fallbackUrl)
        addLabeled("Local fallback model", fallbackModel)
        val verification = UiStyle.muted(activity, "")
        container.addView(UiStyle.row(activity).apply {
            addView(UiStyle.secondaryButton(activity, "Check installed Ollama models") {
                val url = fallbackUrl.text.toString().trim()
                verification.text = "Checking local Ollama models…"
                Thread {
                    val result = runCatching { OllamaDiscovery.discoverModels(url) }
                    activity.runOnUiThread {
                        if (activity.isDestroyed || !verification.isAttachedToWindow) return@runOnUiThread
                        result.onSuccess { models ->
                            if (models.isEmpty()) {
                                fallbackEnabled.isChecked = false
                                verification.text = "Ollama has no compatible installed chat models."
                            }
                            else {
                                verification.text = "Installed Ollama models: " + models.joinToString(", ")
                                AlertDialog.Builder(activity).setTitle("Installed Ollama models (nothing is downloaded)")
                                    .setItems(models.toTypedArray()) { _, index -> fallbackModel.setText(models[index]) }.show()
                            }
                        }.onFailure {
                            fallbackEnabled.isChecked = false
                            verification.text = it.message ?: "Could not reach Ollama on this device."
                        }
                    }
                }.start()
            })
            addView(UiStyle.spacer(activity, 6))
            addView(UiStyle.secondaryButton(activity, "Test cloud voice") {
                val settings = draftForCloudTest(d, llmBaseUrl, ttsUrl, ttsModel, ttsVoice, ttsEnabled.isChecked)
                val testSecrets = LocalSecrets().apply { llmApiKey = llmKey.text.toString().trim() }
                verification.text = "Testing cloud voice…"
                Thread {
                    val result = runCatching { GroqSpeech.synthesize(settings, testSecrets, "Hello, this is Aegis.") }
                    activity.runOnUiThread {
                        if (activity.isDestroyed || !verification.isAttachedToWindow) return@runOnUiThread
                        result.onSuccess { verification.text = "Cloud voice synthesized ${it.size} bytes of WAV audio." }
                            .onFailure { verification.text = it.message ?: "Cloud voice test failed." }
                    }
                }.start()
            })
        })
        fun checkAiEndpoint(discover: Boolean) {
            val url = llmBaseUrl.text.toString().trim()
            val model = llmModel.text.toString().trim()
            val key = llmKey.text.toString().trim()
            val client = LlmClient(url, model, key)
            verification.text = "Contacting the AI endpoint…"
            Thread {
                val result = runCatching {
                    if (discover) client.discoverModels() else {
                        client.testConnection()
                        emptyList()
                    }
                }
                activity.runOnUiThread {
                    if (activity.isDestroyed || !verification.isAttachedToWindow) return@runOnUiThread
                    if (url != llmBaseUrl.text.toString().trim() || key != llmKey.text.toString().trim()
                        || model != llmModel.text.toString().trim()) {
                        verification.text = "Settings changed. Run the check again."
                        return@runOnUiThread
                    }
                    result.onSuccess { models ->
                        verification.text = when {
                            !discover -> "The selected model replied successfully."
                            models.isEmpty() -> "No available models were returned. You can enter a model ID manually."
                            else -> "Found " + models.size + " model IDs."
                        }
                        if (discover && models.isNotEmpty()) {
                            AlertDialog.Builder(activity).setTitle("Select a model")
                                .setItems(models.toTypedArray()) { _, index -> llmModel.setText(models[index]) }.show()
                        }
                    }.onFailure { verification.text = it.message ?: "Could not contact the AI endpoint." }
                }
            }.start()
        }
        container.addView(UiStyle.row(activity).apply {
            addView(UiStyle.secondaryButton(activity, "Test connection") { checkAiEndpoint(false) })
            addView(UiStyle.spacer(activity, 8))
            addView(UiStyle.secondaryButton(activity, "Discover models") { checkAiEndpoint(true) })
        })
        container.addView(verification)
        addLabeled("Daily AI request limit (0 pauses chat)", budget)
        container.addView(minimal)
        sharing.forEach { container.addView(it) }
        listOf(shareTranscript, shareHistory, shareProjects, nativeTools, streamAi).forEach { container.addView(it) }
        container.addView(councilLlm)
        container.addView(UiStyle.muted(activity, "AI receives the current message and local date. Turn off Minimal context to share selected app data. The daily limit covers chat and the Council advisor. Connection tests send a fixed message. Use HTTPS for hosted endpoints."))
        addLabeled("Google Client ID", googleClientId)
        addLabeled("Google Client Secret (encrypted)", googleClientSecret)
        container.addView(UiStyle.heading(activity, "Google Calendar", 16f))
        container.addView(UiStyle.muted(activity, "Leave primary for your main calendar. Save and choose Connect Google in Calendar to authorize read-only access through Google Play services."))
        addLabeled("Google Calendar ID", googleCalId)
        container.addView(autoGoogleCheck)
        addLabeled("Google sync interval (minutes)", googleInterval)

        container.addView(UiStyle.heading(activity, "Speech transcription", 15f))
        val remoteSpeech = CheckBox(activity).apply {
            text = "Send push-to-talk audio to the selected transcription endpoint"
            isChecked = d.transcriptionEnabled
        }
        val reuseGroq = CheckBox(activity).apply { text = "Reuse the Groq conversation key for Groq transcription"; isChecked = d.transcriptionReuseGroqKey }
        val speechUrl = UiStyle.textField(activity, "HTTPS transcription endpoint", d.transcriptionUrl)
        val speechModel = UiStyle.textField(activity, "Transcription model", d.transcriptionModel)
        val speechLanguage = UiStyle.textField(activity, "Blank for multilingual auto", d.transcriptionLanguage)
        val vocabulary = UiStyle.textField(activity, "Technical terms and project names", d.transcriptionVocabulary)
        val speechKey = UiStyle.textField(activity, "Transcription key", sec.transcriptionApiKey).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val recordingSeconds = numField(d.recordingSeconds)
        val followUpSeconds = numField(d.followUpSeconds)
        val speechBudget = numField(d.transcriptionDailyBudget)
        speechUrl.addTextChangedListener(object : android.text.TextWatcher {
            override fun beforeTextChanged(s: CharSequence?, start: Int, count: Int, after: Int) = Unit
            override fun onTextChanged(s: CharSequence?, start: Int, before: Int, count: Int) = Unit
            override fun afterTextChanged(s: android.text.Editable?) {
                speechKey.text.clear()
                reuseGroq.isChecked = false
            }
        })
        fun readTranscription(dev: DeviceSettings) = dev.apply {
            transcriptionEnabled = remoteSpeech.isChecked
            transcriptionUrl = speechUrl.text.toString().trim()
            transcriptionModel = speechModel.text.toString().trim()
            transcriptionLanguage = speechLanguage.text.toString().trim()
            transcriptionVocabulary = vocabulary.text.toString().trim().take(600)
            transcriptionReuseGroqKey = reuseGroq.isChecked
            this.recordingSeconds = (recordingSeconds.text.toString().toIntOrNull() ?: 18).coerceIn(4, 45)
            this.followUpSeconds = (followUpSeconds.text.toString().toIntOrNull() ?: 0).coerceIn(0, 15)
            transcriptionDailyBudget = (speechBudget.text.toString().toIntOrNull() ?: 20).coerceIn(0, 10000)
            this.llmBaseUrl = llmBaseUrl.text.toString().trim()
        }
        fun testSecrets() = LocalSecrets().apply {
            llmApiKey = llmKey.text.toString().trim()
            transcriptionApiKey = speechKey.text.toString().trim()
        }
        container.addView(remoteSpeech)
        container.addView(UiStyle.secondaryButton(activity, "Groq Whisper Large V3 Turbo") {
            speechUrl.setText(Transcription.groqUrl)
            speechModel.setText(Transcription.groqModel)
            speechLanguage.text.clear()
        })
        addLabeled("Transcription HTTPS URL", speechUrl)
        addLabeled("Transcription model", speechModel)
        addLabeled("Language code (blank for auto)", speechLanguage)
        addLabeled("Vocabulary hints sent with the recording", vocabulary)
        addLabeled("Transcription key (encrypted)", speechKey)
        container.addView(reuseGroq)
        addLabeled("Daily transcription request limit", speechBudget)
        addLabeled("Recording limit in seconds", recordingSeconds)
        addLabeled("One follow-up capture in seconds (0 off)", followUpSeconds)
        val micTestLabel = UiStyle.muted(activity, "")
        var micTest: RemoteSpeech? = null
        val localMicTest = java.util.concurrent.atomic.AtomicBoolean()
        val closingSettings = java.util.concurrent.atomic.AtomicBoolean()
        container.addView(UiStyle.secondaryButton(activity, "Test microphone locally") {
            if (activity.checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                micTestLabel.text = "Grant microphone permission in Android app settings before testing."
                return@secondaryButton
            }
            if (micTest != null || !localMicTest.compareAndSet(false, true)) return@secondaryButton
            micTestLabel.text = "Listening for 1.5 seconds. This test stays on the phone."
            Thread {
                var microphone = "System default"
                val result = runCatching {
                    AndroidSpeechService.holdPlaybackForCapture().use {
                        captureMicrophone(1500, { closingSettings.get() }, false, routed = { microphone = it }) { pcm, peak ->
                            "$microphone delivered ${pcm.size / 32} ms of audio. Peak: ${peak * 100 / 32768}%."
                        }
                    }
                }
                localMicTest.set(false)
                activity.runOnUiThread {
                    if (!closingSettings.get()) micTestLabel.text = result.getOrElse { it.message ?: "Microphone check failed." }
                }
            }.start()
        })
        container.addView(UiStyle.secondaryButton(activity, "Record and transcribe a test phrase") {
            if (localMicTest.get()) return@secondaryButton
            micTest?.let {
                it.stop()
                micTest = null
                micTestLabel.text = "Microphone test cancelled."
                return@secondaryButton
            }
            if (activity.checkSelfPermission(android.Manifest.permission.RECORD_AUDIO) != android.content.pm.PackageManager.PERMISSION_GRANTED) {
                micTestLabel.text = "Grant microphone permission in Android app settings before testing."
                return@secondaryButton
            }
            val settings = readTranscription(d.copy())
            if (!settings.transcriptionEnabled || !Transcription.isEndpoint(settings.transcriptionUrl) || settings.transcriptionModel.isBlank()) {
                micTestLabel.text = "Enable remote transcription and enter its HTTPS URL and model."
                return@secondaryButton
            }
            val key = try { Transcription.resolveKey(settings, testSecrets()) } catch (e: IllegalStateException) {
                micTestLabel.text = e.message
                return@secondaryButton
            }
            lateinit var provider: RemoteSpeech
            provider = RemoteSpeech(settings, key, { status ->
                activity.runOnUiThread { if (micTest === provider) micTestLabel.text = status }
            }) { result, latency, _ ->
                activity.runOnUiThread {
                    if (micTest === provider) {
                        micTest = null
                        micTestLabel.text = result.fold({ "Test transcript (" + latency + " ms): " + it }, { it.message.orEmpty() })
                    }
                }
            }
            micTest = provider
            micTestLabel.text = "Microphone on. This test sends audio to the selected transcription endpoint."
            provider.startSingleShot({}, {}, {})
        })
        container.addView(micTestLabel)
        container.addView(UiStyle.muted(activity, "Audio is sent only during an enabled voice session or an explicit microphone test. Aegis keeps the recording in memory. Cloud voice falls back to the installed offline voice chosen above."))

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

                    val aiUrl = llmBaseUrl.text.toString().trim()
                    val aiModel = llmModel.text.toString().trim()
                    val aiBudget = budget.text.toString().toIntOrNull()?.takeIf { it in 0..10000 }
                        ?: throw IllegalArgumentException("Enter a daily AI limit from 0 to 10000.")
                    if (llmEnabled.isChecked && (!LlmClient.isValidEndpoint(aiUrl) || aiModel.isEmpty()))
                        throw IllegalArgumentException("Enter a valid AI base URL and model to enable optional AI.")
                    val speechSettings = readTranscription(d.copy())
                    if (speechSettings.transcriptionEnabled) {
                        require(Transcription.isEndpoint(speechSettings.transcriptionUrl) && speechSettings.transcriptionModel.isNotBlank()) {
                            "Enter a valid HTTPS transcription URL and model."
                        }
                        Transcription.resolveKey(speechSettings, testSecrets())
                    }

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
                        dev.weeklyFocusGoalMinutes = (weeklyGoal.text.toString().toIntOrNull() ?: d.weeklyFocusGoalMinutes).coerceIn(30, 10080)
                        dev.distractionInterventionsEnabled = interventions.isChecked
                        dev.distractionStage1Minutes = (stage1.text.toString().toIntOrNull() ?: d.distractionStage1Minutes).coerceAtLeast(1)
                        dev.distractionStage2Minutes = (stage2.text.toString().toIntOrNull() ?: d.distractionStage2Minutes).coerceAtLeast(dev.distractionStage1Minutes + 1)
                        dev.distractionStage3Minutes = (stage3.text.toString().toIntOrNull() ?: d.distractionStage3Minutes).coerceAtLeast(dev.distractionStage2Minutes + 1)
                        dev.distractionStage4Minutes = (stage4.text.toString().toIntOrNull() ?: d.distractionStage4Minutes).coerceAtLeast(dev.distractionStage3Minutes + 1)
                        dev.distractionRestrictionEnabled = restriction.isChecked
                        dev.allowEducationalContent = allowEdu.isChecked
                        dev.allowEssentialCommunication = allowComms.isChecked
                        dev.deviceName = deviceName.text.toString().trim().ifEmpty { dev.deviceName }
                        dev.voiceName = if (voiceSpinner.selectedItemPosition == 0) "" else voiceSpinner.selectedItem.toString()
                        dev.communicationStyle = styleSpinner.selectedItem.toString()
                        dev.speakingRate = rateBar.progress - 10
                        dev.volume = volBar.progress
                        dev.quietStartMinute = qs
                        dev.quietEndMinute = qe
                        dev.speakReminders = speakRem.isChecked
                        dev.llmEnabled = llmEnabled.isChecked
                        dev.llmBaseUrl = aiUrl
                        dev.llmModel = aiModel
                        dev.llmDailyBudget = aiBudget
                        dev.llmMinimalContext = minimal.isChecked
                        dev.llmShareTasks = shareTasks.isChecked
                        dev.llmShareCalendar = shareCalendar.isChecked
                        dev.llmShareMemories = shareMemories.isChecked
                        dev.llmShareBehavior = shareBehavior.isChecked
                        dev.llmShareVoiceTranscript = shareTranscript.isChecked
                        dev.llmShareHistory = shareHistory.isChecked
                        dev.llmShareProjects = shareProjects.isChecked
                        dev.llmNativeTools = nativeTools.isChecked
                        dev.llmStreaming = streamAi.isChecked
                        dev.useCloudTts = ttsEnabled.isChecked
                        dev.ttsBaseUrl = ttsUrl.text.toString().trim()
                        dev.ttsModel = ttsModel.text.toString().trim()
                        dev.ttsVoice = ttsVoice.text.toString().trim().ifBlank { "autumn" }
                        dev.llmFallbackEnabled = fallbackEnabled.isChecked
                        dev.llmFallbackBaseUrl = fallbackUrl.text.toString().trim()
                        dev.llmFallbackModel = fallbackModel.text.toString().trim()
                        if (dev.llmFallbackEnabled && !AiProviders.isLoopbackUrl(dev.llmFallbackBaseUrl))
                            throw IllegalArgumentException("Local fallback must use localhost, 127.0.0.1 or ::1.")
                        if (dev.useCloudTts && (!GroqSpeech.isEndpoint(dev.ttsBaseUrl) || dev.ttsModel.isBlank()))
                            throw IllegalArgumentException("Enter a valid cloud voice endpoint and model.")
                        readTranscription(dev)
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
                        secret.transcriptionApiKey = speechKey.text.toString().trim()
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
            .setOnDismissListener { closingSettings.set(true); micTest?.stop(); micTest = null }
            .show()
    }

    /**
     * First-run setup: Groq key and defaults, provider tests, optional local Ollama fallback.
     * Every network action is explicit; nothing is downloaded and no paid service is enabled automatically.
     */
    fun showOnboardingDialog(
        activity: Activity,
        app: AegisApp,
        speech: AndroidSpeechService,
        onDone: () -> Unit,
    ) {
        val (device, secrets) = app.withState { store -> store.device.copy() to LocalSecrets().apply {
            llmApiKey = store.secrets.llmApiKey
            transcriptionApiKey = store.secrets.transcriptionApiKey
        } }
        val container = LinearLayout(activity).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(activity.dp(18), activity.dp(8), activity.dp(18), activity.dp(12))
        }
        container.addView(UiStyle.heading(activity, "Welcome to Aegis", 18f))
        container.addView(UiStyle.body(activity,
            "Your data stays on this device unless you choose to sync. Groq gives natural conversation, voice input and optional voice output; Ollama is an optional local fallback on this device. Everything still works offline for tasks, planning and briefings.",
            UiStyle.MUTED, 12.5f))
        container.addView(UiStyle.spacer(activity, 0, 8))

        container.addView(UiStyle.heading(activity, "Groq (recommended primary)", 15f))
        val apiKey = UiStyle.textField(activity, "Groq API key", secrets.llmApiKey).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
        }
        val baseUrl = UiStyle.textField(activity, "Base URL", device.llmBaseUrl.ifBlank { AiProviders.GROQ_BASE_URL })
        val reasoningModel = UiStyle.textField(activity, "Reasoning model", device.llmModel.ifBlank { AiProviders.GROQ_REASONING_MODEL })
        val transcriptionModel = UiStyle.textField(activity, "Speech recognition model", device.transcriptionModel.ifBlank { AiProviders.GROQ_STT_MODEL })
        val ttsModel = UiStyle.textField(activity, "Cloud voice model", device.ttsModel.ifBlank { AiProviders.GROQ_TTS_MODEL })
        val ttsVoice = UiStyle.textField(activity, "Cloud voice (for example autumn)", device.ttsVoice.ifBlank { "autumn" })
        val shareAudio = UiStyle.checkBox(activity, "Send microphone recordings to Groq Whisper for transcription", device.transcriptionEnabled)
        val shareVoice = UiStyle.checkBox(activity, "Send voice transcripts to the reasoning provider", device.llmShareVoiceTranscript)
        val useCloudTts = UiStyle.checkBox(activity, "Use Groq cloud voice when available (falls back to offline voice)", device.useCloudTts)
        container.addView(UiStyle.secondaryButton(activity, "Apply Groq defaults") {
            val defaults = device.copy()
            Onboarding.applyGroqDefaults(defaults, enableTranscription = true)
            baseUrl.setText(defaults.llmBaseUrl)
            reasoningModel.setText(defaults.llmModel)
            transcriptionModel.setText(defaults.transcriptionModel)
            ttsModel.setText(defaults.ttsModel)
            ttsVoice.setText(defaults.ttsVoice)
        })
        fun labeled(label: String, view: android.view.View) {
            container.addView(UiStyle.muted(activity, label, 11.5f))
            container.addView(view)
        }
        labeled("Groq API key (stored encrypted on this device)", apiKey)
        labeled("Conversation base URL", baseUrl)
        labeled("Reasoning model", reasoningModel)
        labeled("Speech-to-text model", transcriptionModel)
        labeled("Text-to-speech model", ttsModel)
        labeled("Cloud voice name", ttsVoice)
        container.addView(shareAudio)
        container.addView(shareVoice)
        container.addView(useCloudTts)
        val status = UiStyle.muted(activity, "Tests are optional; nothing is sent until you tap a test button.", 11.5f)
        container.addView(status)

        fun draftDevice(): DeviceSettings = device.copy().apply {
            llmBaseUrl = baseUrl.text.toString().trim().ifBlank { AiProviders.GROQ_BASE_URL }
            llmModel = reasoningModel.text.toString().trim().ifBlank { AiProviders.GROQ_REASONING_MODEL }
            llmEnabled = true
            transcriptionUrl = AiProviders.GROQ_STT_URL
            this.transcriptionModel = transcriptionModel.text.toString().trim().ifBlank { AiProviders.GROQ_STT_MODEL }
            transcriptionReuseGroqKey = true
            transcriptionEnabled = shareAudio.isChecked
            llmShareVoiceTranscript = shareVoice.isChecked
            ttsBaseUrl = AiProviders.GROQ_TTS_URL
            this.ttsModel = ttsModel.text.toString().trim().ifBlank { AiProviders.GROQ_TTS_MODEL }
            this.ttsVoice = ttsVoice.text.toString().trim().ifBlank { "autumn" }
            this.useCloudTts = useCloudTts.isChecked
        }
        fun draftSecrets(): LocalSecrets = LocalSecrets().apply {
            llmApiKey = apiKey.text.toString().trim()
        }
        fun runTest(label: String, action: (DeviceSettings, LocalSecrets) -> String) {
            val settings = draftDevice()
            val sec = draftSecrets()
            status.text = "Testing $label…"
            Thread {
                val result = runCatching { action(settings, sec) }
                activity.runOnUiThread {
                    if (activity.isDestroyed || !status.isAttachedToWindow) return@runOnUiThread
                    status.text = result.fold({ "✓ $label: $it" }, { "✗ $label: ${it.message ?: "failed"}" })
                }
            }.start()
        }
        container.addView(UiStyle.row(activity).apply {
            addView(UiStyle.secondaryButton(activity, "Test reasoning") {
                runTest("Reasoning") { settings, sec ->
                    val client = LlmClient(settings.llmBaseUrl, settings.llmModel, sec.llmApiKey)
                    client.testConnection()
                    "model replied"
                }
            })
            addView(UiStyle.spacer(activity, 6))
            addView(UiStyle.secondaryButton(activity, "Test speech recognition") {
                runTest("Speech recognition") { settings, sec ->
                    val key = Transcription.resolveKey(settings, sec)
                    check(settings.transcriptionReuseGroqKey || key.isNotBlank()) { "Enter a Groq API key first." }
                    settings.transcriptionEnabled = true
                    Transcription.send(settings, key, Transcription.wav(ByteArray(9600)))
                    "endpoint accepted test audio"
                }
            })
            addView(UiStyle.spacer(activity, 6))
            addView(UiStyle.secondaryButton(activity, "Test cloud voice") {
                runTest("Cloud voice") { settings, sec ->
                    val audio = GroqSpeech.synthesize(settings, sec, "Hello, this is Aegis.")
                    "${audio.size} bytes synthesized"
                }
            })
        })

        container.addView(UiStyle.spacer(activity, 0, 10))
        container.addView(UiStyle.heading(activity, "Optional local fallback (Ollama)", 15f))
        val fallbackEnabled = UiStyle.checkBox(activity, "Use local Ollama when Groq is unavailable or over quota", device.llmFallbackEnabled)
        val fallbackUrl = UiStyle.textField(activity, "Ollama URL", device.llmFallbackBaseUrl.ifBlank { AiProviders.OLLAMA_BASE_URL })
        val fallbackModel = UiStyle.textField(activity, "Installed Ollama model", device.llmFallbackModel.ifBlank { AiProviders.OLLAMA_RECOMMENDED_MODEL })
        container.addView(fallbackEnabled)
        labeled("Local Ollama URL (localhost only)", fallbackUrl)
        labeled("Local fallback model", fallbackModel)
        val ollamaStatus = UiStyle.muted(activity,
            "Recommended on an i5 / 16 GB / RTX 3050 6 GB laptop: qwen3:4b. Aegis only detects models you already installed; it never downloads one. Run 'ollama pull qwen3:4b' yourself if you want it.", 11.5f)
        container.addView(UiStyle.secondaryButton(activity, "Check installed Ollama models") {
            val url = fallbackUrl.text.toString().trim()
            ollamaStatus.text = "Checking installed Ollama models…"
            Thread {
                val result = runCatching { OllamaDiscovery.discoverModels(url) }
                activity.runOnUiThread {
                    if (activity.isDestroyed || !ollamaStatus.isAttachedToWindow) return@runOnUiThread
                    result.onSuccess { models ->
                        if (models.isEmpty()) {
                            ollamaStatus.text = "Ollama is running but no models are installed. Aegis will not download any."
                        } else {
                            ollamaStatus.text = "Installed models: " + models.joinToString(", ")
                            if (models.none { it.equals(fallbackModel.text.toString().trim(), true) })
                                fallbackModel.setText(models.first())
                        }
                    }.onFailure { ollamaStatus.text = it.message ?: "Ollama was not reachable on this device." }
                }
            }.start()
        })
        container.addView(ollamaStatus)
        container.addView(UiStyle.muted(activity,
            "Google Calendar, device sync, notification permission and distraction monitoring are optional and can be configured later in Settings. The microphone always requires an explicit tap.", 11.5f))

        AlertDialog.Builder(activity)
            .setTitle("Aegis setup")
            .setView(ScrollView(activity).apply { addView(container) })
            .setNegativeButton("Skip for now") { _, _ ->
                saveOnboarding(activity, app, device, null, complete = true)
                onDone()
            }
            .setPositiveButton("Save & finish") { _, _ ->
                val updated = draftDevice().apply {
                    llmFallbackEnabled = fallbackEnabled.isChecked
                    llmFallbackBaseUrl = fallbackUrl.text.toString().trim().ifBlank { AiProviders.OLLAMA_BASE_URL }
                    llmFallbackModel = fallbackModel.text.toString().trim().ifBlank { AiProviders.OLLAMA_RECOMMENDED_MODEL }
                    if (!LlmClient.isValidEndpoint(llmBaseUrl) || llmModel.isBlank()) llmEnabled = false
                }
                val sec = draftSecrets()
                saveOnboarding(activity, app, device, Pair(updated, sec), complete = true)
                onDone()
            }
            .show()
    }

    private fun draftForCloudTest(
        base: DeviceSettings,
        llmBaseUrl: EditText,
        ttsUrl: EditText,
        ttsModel: EditText,
        ttsVoice: EditText,
        useCloudTts: Boolean,
    ): DeviceSettings = base.copy().apply {
        this.llmBaseUrl = llmBaseUrl.text.toString().trim()
        ttsBaseUrl = ttsUrl.text.toString().trim()
        this.ttsModel = ttsModel.text.toString().trim()
        this.ttsVoice = ttsVoice.text.toString().trim().ifBlank { "autumn" }
        this.useCloudTts = useCloudTts
    }

    private fun saveOnboarding(
        activity: Activity,
        app: AegisApp,
        original: DeviceSettings,
        update: Pair<DeviceSettings, LocalSecrets>?,
        complete: Boolean,
    ) {
        app.withState { store ->
            val dev = store.device
            if (update != null) {
                val updated = update.first
                dev.llmBaseUrl = updated.llmBaseUrl
                dev.llmModel = updated.llmModel
                dev.llmEnabled = updated.llmEnabled
                dev.llmShareVoiceTranscript = updated.llmShareVoiceTranscript
                dev.transcriptionUrl = updated.transcriptionUrl
                dev.transcriptionModel = updated.transcriptionModel
                dev.transcriptionReuseGroqKey = updated.transcriptionReuseGroqKey
                dev.transcriptionEnabled = updated.transcriptionEnabled
                dev.ttsBaseUrl = updated.ttsBaseUrl
                dev.ttsModel = updated.ttsModel
                dev.ttsVoice = updated.ttsVoice
                dev.useCloudTts = updated.useCloudTts
                dev.llmFallbackEnabled = updated.llmFallbackEnabled
                dev.llmFallbackBaseUrl = updated.llmFallbackBaseUrl
                dev.llmFallbackModel = updated.llmFallbackModel
                val key = update.second.llmApiKey.trim()
                if (key.isNotBlank()) {
                    store.secrets.llmApiKey = key
                }
                store.saveSecrets()
            }
            if (complete) Onboarding.complete(dev)
            dev.normalize()
            store.saveDevice()
        }
        app.rescheduleAll()
    }
}
