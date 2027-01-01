package com.aegis.voice

import android.app.AlertDialog
import android.app.DatePickerDialog
import android.app.TimePickerDialog
import android.content.Context
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.view.Gravity
import android.view.View
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.CheckBox
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.Spinner
import android.widget.TextView
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.LocalTime

object UiStyle {
    // Restrained dark navy / graphite / blue palette. No animated or decorative effects.
    const val BG = 0xFF0B1220.toInt()
    const val SURFACE = 0xFF121B2E.toInt()
    const val BORDER = 0xFF22314C.toInt()
    const val PRIMARY = 0xFF3B82F6.toInt()
    const val PRIMARY_SOFT = 0xFF152A4D.toInt()
    const val TEXT = 0xFFE8EEF8.toInt()
    const val MUTED = 0xFF95A6C2.toInt()
    const val SUCCESS = 0xFF5EE39A.toInt()
    const val SUCCESS_BG = 0xFF103226.toInt()
    const val WARN = 0xFFF6C453.toInt()
    const val WARN_BG = 0xFF3A2B0B.toInt()
    const val DANGER = 0xFFF87171.toInt()
    const val DANGER_BG = 0xFF3B1717.toInt()
    const val NEUTRAL_BG = 0xFF172238.toInt()

    fun Context.dp(value: Int): Int = (value * resources.displayMetrics.density).toInt()

    fun cardBg(color: Int = SURFACE, stroke: Int = BORDER, radiusDp: Float = 10f, context: Context): GradientDrawable =
        GradientDrawable().apply {
            setColor(color)
            setStroke(Math.max(1, context.dp(1)), stroke)
            cornerRadius = radiusDp * context.resources.displayMetrics.density
        }

    fun matchWidth(marginBottomDp: Int = 0, context: Context? = null): LinearLayout.LayoutParams =
        LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT).apply {
            if (marginBottomDp > 0 && context != null) bottomMargin = context.dp(marginBottomDp)
        }

    fun card(context: Context, color: Int = SURFACE, stroke: Int = BORDER): LinearLayout =
        LinearLayout(context).apply {
            orientation = LinearLayout.VERTICAL
            background = cardBg(color, stroke, 10f, context)
            val p = context.dp(12)
            setPadding(p, p, p, p)
        }

    fun row(context: Context, gravity: Int = Gravity.CENTER_VERTICAL): LinearLayout =
        LinearLayout(context).apply {
            orientation = LinearLayout.HORIZONTAL
            this.gravity = gravity
        }

    fun heading(context: Context, text: String, sizeSp: Float = 16f): TextView =
        TextView(context).apply {
            this.text = text
            textSize = sizeSp
            setTextColor(TEXT)
            setTypeface(typeface, Typeface.BOLD)
            setPadding(0, context.dp(6), 0, context.dp(4))
        }

    fun body(context: Context, text: String, color: Int = TEXT, sizeSp: Float = 13.5f): TextView =
        TextView(context).apply {
            this.text = text
            textSize = sizeSp
            setTextColor(color)
        }

    fun muted(context: Context, text: String, sizeSp: Float = 12f): TextView =
        body(context, text, MUTED, sizeSp)

    fun badge(context: Context, text: String, textColor: Int, bgColor: Int): TextView =
        TextView(context).apply {
            this.text = text
            textSize = 11f
            setTextColor(textColor)
            setTypeface(typeface, Typeface.BOLD)
            background = cardBg(bgColor, bgColor, 6f, context)
            setPadding(context.dp(7), context.dp(2), context.dp(7), context.dp(2))
        }

    fun primaryButton(context: Context, label: String, onClick: () -> Unit): Button =
        Button(context).apply {
            text = label
            isAllCaps = false
            textSize = 13f
            setTextColor(0xFFFFFFFF.toInt())
            background = cardBg(PRIMARY, PRIMARY, 8f, context)
            setPadding(context.dp(12), context.dp(7), context.dp(12), context.dp(7))
            minimumHeight = context.dp(36)
            minHeight = context.dp(36)
            minimumWidth = 0
            minWidth = 0
            setOnClickListener { onClick() }
        }

    fun secondaryButton(context: Context, label: String, onClick: () -> Unit): Button =
        Button(context).apply {
            text = label
            isAllCaps = false
            textSize = 12.5f
            setTextColor(PRIMARY)
            background = cardBg(PRIMARY_SOFT, BORDER, 8f, context)
            setPadding(context.dp(10), context.dp(6), context.dp(10), context.dp(6))
            minimumHeight = context.dp(34)
            minHeight = context.dp(34)
            minimumWidth = 0
            minWidth = 0
            setOnClickListener { onClick() }
        }

    fun dangerButton(context: Context, label: String, onClick: () -> Unit): Button =
        Button(context).apply {
            text = label
            isAllCaps = false
            textSize = 12.5f
            setTextColor(DANGER)
            background = cardBg(DANGER_BG, DANGER_BG, 8f, context)
            setPadding(context.dp(10), context.dp(6), context.dp(10), context.dp(6))
            minimumHeight = context.dp(34)
            minHeight = context.dp(34)
            minimumWidth = 0
            minWidth = 0
            setOnClickListener { onClick() }
        }

    fun textField(context: Context, hint: String, value: String = "", singleLine: Boolean = true): EditText =
        EditText(context).apply {
            this.hint = hint
            setText(value)
            setSingleLine(singleLine)
            textSize = 14f
            setTextColor(TEXT)
            setHintTextColor(0xFF7C8DA8.toInt())
            background = cardBg(NEUTRAL_BG, BORDER, 6f, context)
            setPadding(context.dp(8), context.dp(6), context.dp(8), context.dp(6))
        }

    fun checkBox(context: Context, label: String, checked: Boolean = false): CheckBox =
        CheckBox(context).apply {
            text = label
            isChecked = checked
            setTextColor(TEXT)
            buttonTintList = android.content.res.ColorStateList.valueOf(PRIMARY)
        }

    fun spinner(context: Context, items: List<String>, selectedIndex: Int = 0): Spinner =
        Spinner(context).apply {
            adapter = ArrayAdapter(context, android.R.layout.simple_spinner_dropdown_item, items)
            if (selectedIndex in items.indices) setSelection(selectedIndex)
        }

    fun spacer(context: Context, widthDp: Int = 6, heightDp: Int = 0): View =
        View(context).apply { layoutParams = LinearLayout.LayoutParams(context.dp(widthDp), context.dp(heightDp)) }

    fun pickDateTime(context: Context, initialMillis: Long, defaultTime: LocalTime, onPicked: (Long) -> Unit) {
        val initial = if (initialMillis > 0) TimeUtil.millsToLocal(initialMillis)
        else LocalDateTime.of(LocalDate.now(), defaultTime)
        DatePickerDialog(context, { _, year, month, day ->
            TimePickerDialog(context, { _, hour, minute ->
                val picked = LocalDateTime.of(year, month + 1, day, hour, minute)
                onPicked(TimeUtil.dateTimeToMillis(picked))
            }, initial.hour, initial.minute, true).show()
        }, initial.year, initial.monthValue - 1, initial.dayOfMonth).show()
    }

    fun pickDate(context: Context, initialMillis: Long, onPicked: (Long) -> Unit) {
        val initial = if (initialMillis > 0) TimeUtil.dateOnly(initialMillis) else LocalDate.now()
        DatePickerDialog(context, { _, year, month, day ->
            onPicked(TimeUtil.dayStart(LocalDate.of(year, month + 1, day)))
        }, initial.year, initial.monthValue - 1, initial.dayOfMonth).show()
    }

    fun confirm(context: Context, title: String, message: String, positiveLabel: String = "Confirm", onConfirm: () -> Unit) {
        AlertDialog.Builder(context)
            .setTitle(title)
            .setMessage(message)
            .setNegativeButton("Cancel", null)
            .setPositiveButton(positiveLabel) { _, _ -> onConfirm() }
            .show()
    }

    fun info(context: Context, title: String, message: String) {
        AlertDialog.Builder(context)
            .setTitle(title)
            .setMessage(message)
            .setPositiveButton("OK", null)
            .show()
    }
}
