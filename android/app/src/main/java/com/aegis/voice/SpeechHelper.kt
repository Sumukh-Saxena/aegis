package com.aegis.voice

import android.content.Context
import android.media.AudioManager
import android.media.MediaPlayer
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.speech.tts.TextToSpeech
import android.speech.tts.UtteranceProgressListener
import android.speech.tts.Voice
import java.io.File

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
    fun speak(message: String, device: DeviceSettings, userInitiated: Boolean, onDone: (() -> Unit)? = null,
        onSpoken: (() -> Unit)? = null, secrets: LocalSecrets? = null)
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
    @Volatile private var cloudGeneration: Int = 0
    @Volatile private var cloudPlayer: MediaPlayer? = null
    @Volatile private var cloudFile: File? = null
    private val mainHandler = Handler(Looper.getMainLooper())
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

    init { synchronized(captureLock) { services.add(this) } }

    override fun availableVoices(): List<String> = localVoices.map { it.name }

    fun canSpeak(device: DeviceSettings, userInitiated: Boolean): Boolean {
        if (captureCount > 0 || device.speechMuted || device.volume <= 0) return false
        if (!userInitiated && AegisApp.isQuietHours(TimeUtil.now(), device)) return false
        val audio = context.getSystemService(Context.AUDIO_SERVICE) as AudioManager
        return audio.ringerMode == AudioManager.RINGER_MODE_NORMAL
    }

    override fun speak(message: String, device: DeviceSettings, userInitiated: Boolean, onDone: (() -> Unit)?,
        onSpoken: (() -> Unit)?, secrets: LocalSecrets?) {
        if (message.isBlank() || !canSpeak(device, userInitiated)) {
            onDone?.invoke()
            return
        }
        val styled = applyStyle(message, device.communicationStyle)
        if (styled.isBlank()) {
            onDone?.invoke()
            return
        }
        val generation = synchronized(this) {
            val gen = ++cloudGeneration
            stopPlaybackLocked()
            gen
        }
        val keyPresent = secrets != null && GroqSpeech.resolveKey(secrets).isNotEmpty()
        val useCloud = device.useCloudTts && keyPresent && GroqSpeech.isEndpoint(device.ttsBaseUrl) && device.ttsModel.isNotBlank()
        if (useCloud) {
            val deviceCopy = device.copy()
            val secretCopy = LocalSecrets().apply {
                llmApiKey = secrets!!.llmApiKey
                transcriptionApiKey = secrets.transcriptionApiKey
            }
            Thread {
                try {
                    val wav = GroqSpeech.synthesize(deviceCopy, secretCopy, styled) { generation == cloudGeneration }
                    if (generation != cloudGeneration) return@Thread
                    val file = File(context.cacheDir, "aegis-tts-$generation.wav")
                    file.writeBytes(wav)
                    val player = MediaPlayer()
                    try {
                        player.setDataSource(file.absolutePath)
                        player.prepare()
                    } catch (error: Exception) {
                        player.release()
                        file.delete()
                        throw error
                    }
                    player.setVolume(deviceCopy.volume.coerceIn(0, 100) / 100f, deviceCopy.volume.coerceIn(0, 100) / 100f)
                    val current = synchronized(this) {
                        if (generation != cloudGeneration) {
                            player.release()
                            file.delete()
                            false
                        } else {
                            cloudPlayer = player
                            cloudFile = file
                            true
                        }
                    }
                    if (!current) return@Thread
                    player.setOnCompletionListener {
                        val shouldNotify = synchronized(this) {
                            if (cloudPlayer === player) {
                                cloudPlayer = null
                                cloudFile?.delete()
                                cloudFile = null
                                true
                            } else false
                        }
                        if (shouldNotify) {
                            player.release()
                            onDone?.invoke()
                            onSpoken?.invoke()
                        }
                    }
                    player.setOnErrorListener { _, _, _ ->
                        val shouldNotify = synchronized(this) {
                            if (cloudPlayer === player) {
                                cloudPlayer = null
                                cloudFile?.delete()
                                cloudFile = null
                                true
                            } else false
                        }
                        try { player.release() } catch (_: Exception) { }
                        if (shouldNotify) onDone?.invoke()
                        true
                    }
                    synchronized(this) {
                        if (generation == cloudGeneration && cloudPlayer === player && captureCount == 0) {
                            player.start()
                            player.playbackParams = android.media.PlaybackParams().setSpeed(rateToMultiplier(deviceCopy.speakingRate))
                        }
                    }
                } catch (error: Exception) {
                    if (generation != cloudGeneration) return@Thread
                    // Any cloud voice failure falls back to the native installed voice.
                    mainHandler.post {
                        if (generation == cloudGeneration) {
                            synchronized(this) { stopPlaybackLocked() }
                            speakNative(styled, deviceCopy, onDone, onSpoken)
                        }
                    }
                }
            }.start()
            return
        }
        speakNative(styled, device, onDone, onSpoken)
    }

    private fun speakNative(styled: String, device: DeviceSettings, onDone: (() -> Unit)?, onSpoken: (() -> Unit)?) {
        if (!ready || captureCount > 0) {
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
            if (code == TextToSpeech.ERROR) {
                activeUtterance = null
                onDone?.invoke()
            }
        } catch (exception: RuntimeException) {
            onDone?.invoke()
        }
    }

    private fun isOfflineVoice(voice: Voice): Boolean =
        !voice.isNetworkConnectionRequired && TextToSpeech.Engine.KEY_FEATURE_NETWORK_SYNTHESIS !in voice.features.orEmpty()

    private fun stopPlaybackLocked() {
        val player = cloudPlayer
        cloudPlayer = null
        if (player != null) {
            try { player.stop() } catch (_: Exception) { }
            try { player.release() } catch (_: Exception) { }
        }
        val file = cloudFile
        cloudFile = null
        if (file != null) {
            try { file.delete() } catch (_: Exception) { }
        }
    }

    override fun stop() {
        synchronized(this) {
            cloudGeneration++
            stopPlaybackLocked()
        }
        activeUtterance = null
        if (!ready) return
        try { tts.stop() } catch (exception: Exception) { }
    }

    override fun shutdown() {
        synchronized(captureLock) { services.remove(this) }
        synchronized(this) {
            cloudGeneration++
            stopPlaybackLocked()
        }
        ready = false
        try { tts.stop() } catch (exception: Exception) { }
        try { tts.shutdown() } catch (exception: Exception) { }
    }

    companion object {
        private val captureLock = Any()
        private val services = mutableSetOf<AndroidSpeechService>()
        @Volatile private var captureCount = 0

        fun holdPlaybackForCapture(): java.io.Closeable {
            val active = synchronized(captureLock) {
                captureCount++
                services.toList()
            }
            active.forEach { it.stop() }
            val released = java.util.concurrent.atomic.AtomicBoolean()
            return java.io.Closeable {
                if (released.compareAndSet(false, true)) synchronized(captureLock) { captureCount-- }
            }
        }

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
