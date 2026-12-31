package com.aegis.voice

import android.content.Context
import android.media.AudioManager
import android.os.Bundle
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.speech.tts.Voice

/**
 * Extensible speech interfaces so alternative offline recognizers (e.g., Whisper/Vosk/Sherpa-ONNX),
 * future opt-in wake-word engines, or more natural local voices can be plugged in without changing
 * command parsing or task storage.
 */
interface SpeechRecognizerPort {
    val isAvailable: Boolean
    val isListening: Boolean
    fun startSingleShot(onStatus: (String) -> Unit, onResult: (String) -> Unit, onError: (String) -> Unit)
    fun stop()
}

interface WakeWordPort {
    val isSupported: Boolean
    val isEnabled: Boolean
}

/** Disabled by default; wake-word detection is not implemented in this build. */
object DisabledWakeWord : WakeWordPort {
    override val isSupported: Boolean = false
    override val isEnabled: Boolean = false
}

interface SpeechSynthesizerPort {
    fun availableVoices(): List<String>
    fun speak(message: String, device: DeviceSettings, userInitiated: Boolean, onDone: (() -> Unit)? = null, onSpoken: (() -> Unit)? = null)
    fun stop()
    fun shutdown()
}

/**
 * On-device Android TextToSpeech wrapper. Network-only voices are strictly excluded.
 * Respects configured voice, speaking rate (-10..+10), volume (0..100), communication style,
 * quiet hours (unless user-initiated), and device silent/vibrate ringer modes.
 */
class AndroidSpeechService(private val context: Context) : SpeechSynthesizerPort {
    @Volatile private var ready: Boolean = false
    @Volatile private var localVoices: List<Voice> = emptyList()
    @Volatile private var activeUtterance: String? = null
    private val tts: TextToSpeech = TextToSpeech(context.applicationContext) { result ->
        if (result == TextToSpeech.SUCCESS) {
            ready = true
            localVoices = try {
                tts.voices.orEmpty()
                    .filter(::isOfflineVoice)
                    .sortedBy { it.name }
            } catch (exception: Exception) {
                emptyList()
            }
        }
    }

    override fun availableVoices(): List<String> = localVoices.map { it.name }

    fun canSpeak(device: DeviceSettings, userInitiated: Boolean): Boolean {
        if (device.volume <= 0) return false
        if (!userInitiated && AegisApp.isQuietHours(TimeUtil.now(), device)) return false
        val audio = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        return audio.ringerMode == AudioManager.RINGER_MODE_NORMAL
    }

    override fun speak(message: String, device: DeviceSettings, userInitiated: Boolean, onDone: (() -> Unit)?, onSpoken: (() -> Unit)?) {
        if (message.isBlank() || !ready || !canSpeak(device, userInitiated)) {
            onDone?.invoke()
            return
        }
        val styled = applyStyle(message, device.communicationStyle)
        if (styled.isBlank()) {
            onDone?.invoke()
            return
        }
        try {
            val selected = localVoices.firstOrNull { it.name == device.voiceName }
                ?: tts.defaultVoice?.takeIf(::isOfflineVoice)
                ?: localVoices.firstOrNull()
            if (selected == null) {
                onDone?.invoke()
                return
            }
            if (tts.setVoice(selected) != TextToSpeech.SUCCESS) {
                onDone?.invoke()
                return
            }
            tts.setSpeechRate(rateToMultiplier(device.speakingRate))
            val utterance = "aegis-" + System.nanoTime()
            activeUtterance = utterance
            if (onDone != null || onSpoken != null) {
                tts.setOnUtteranceProgressListener(object : UtteranceProgressListener() {
                    override fun onStart(utteranceId: String?) = Unit
                    override fun onDone(utteranceId: String?) {
                        if (utteranceId != utterance || activeUtterance != utterance) return
                        activeUtterance = null
                        onDone?.invoke()
                        onSpoken?.invoke()
                    }
                    @Deprecated("Deprecated in Java")
                    override fun onError(utteranceId: String?) {
                        if (utteranceId == utterance && activeUtterance == utterance) {
                            activeUtterance = null
                            onDone?.invoke()
                        }
                    }
                    override fun onError(utteranceId: String?, errorCode: Int) = onError(utteranceId)
                })
            }
            val params = Bundle().apply {
                putFloat(TextToSpeech.Engine.KEY_PARAM_VOLUME, device.volume / 100f)
            }
            val code = tts.speak(styled, TextToSpeech.QUEUE_FLUSH, params, utterance)
            if (code == TextToSpeech.ERROR) onDone?.invoke()
        } catch (exception: RuntimeException) {
            onDone?.invoke()
        }
    }

    private fun isOfflineVoice(voice: Voice): Boolean =
        !voice.isNetworkConnectionRequired && TextToSpeech.Engine.KEY_FEATURE_NETWORK_SYNTHESIS !in voice.features.orEmpty()

    override fun stop() {
        activeUtterance = null
        if (!ready) return
        try { tts.stop() } catch (exception: Exception) { }
    }

    override fun shutdown() {
        ready = false
        try { tts.stop() } catch (exception: Exception) { }
        try { tts.shutdown() } catch (exception: Exception) { }
    }

    companion object {
        fun rateToMultiplier(rate: Int): Float = (1.0f + rate.coerceIn(-10, 10) * 0.1f).coerceIn(0.5f, 2.0f)

        fun applyStyle(message: String, style: String): String {
            val text = message.trim()
            if (text.isEmpty()) return text
            return when {
                style.equals("Calm", true) -> "One step at a time. $text"
                style.equals("Strict", true) -> "Direct reminder: $text"
                style.equals("Minimal", true) -> if (text.length > 120) text.take(117).trimEnd() + "..." else text
                else -> text
            }
        }
    }
}
