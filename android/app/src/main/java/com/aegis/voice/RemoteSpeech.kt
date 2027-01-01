package com.aegis.voice

import android.annotation.SuppressLint
import android.media.AudioFormat
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.SystemClock
import java.io.ByteArrayOutputStream
import java.net.HttpURLConnection
import kotlin.math.sqrt

internal class RemoteSpeech(
    private val settings: DeviceSettings,
    private val key: String,
    private val status: (String) -> Unit,
    private val result: (Result<String>, Long, String) -> Unit,
) : SpeechRecognizerPort {
    @Volatile private var stopped = false
    @Volatile private var running = false
    @Volatile private var connection: HttpURLConnection? = null
    override val isAvailable: Boolean get() = Transcription.isEndpoint(settings.transcriptionUrl)
    override val isListening: Boolean get() = running

    override fun startSingleShot(onStatus: (String) -> Unit, onResult: (String) -> Unit, onError: (String) -> Unit) {
        if (running) return
        running = true
        Thread({
            var latency = 0L
            var microphone = "System default"
            val response = runCatching {
                val audio = AndroidSpeechService.holdPlaybackForCapture().use {
                    captureMicrophone(settings.recordingSeconds.coerceIn(4, 45) * 1000L, { stopped }, true,
                        routed = { microphone = it },
                        started = { status("Listening · recording microphone audio") },
                        consume = { pcm, _ -> Transcription.wav(pcm) })
                }
                try {
                    check(!stopped)
                    status("Thinking · transcribing recorded audio")
                    val started = SystemClock.elapsedRealtime()
                    try {
                        Transcription.send(settings, key, audio) {
                            connection = it
                            if (stopped && it != null) error("Cancelled")
                        }.also { check(it.isNotBlank()) { "The provider returned no transcript." } }
                    } finally {
                        latency = SystemClock.elapsedRealtime() - started
                    }
                } finally { audio.fill(0) }
            }
            running = false
            if (!stopped) {
                response.onSuccess(onResult).onFailure { onError(it.message ?: "Remote transcription failed.") }
                result(response, latency, microphone)
            }
        }, "Aegis remote transcription").start()
    }

    override fun stop() {
        stopped = true
        val active = connection
        if (active != null) Thread { active.disconnect() }.start()
    }
}

@SuppressLint("MissingPermission")
internal fun <T> captureMicrophone(durationMs: Long, stopped: () -> Boolean, endOnSilence: Boolean,
    routed: (String) -> Unit = {}, started: () -> Unit = {}, consume: (ByteArray, Int) -> T): T {
    val bytesPerChunk = 3200
    val channels = AudioFormat.CHANNEL_IN_MONO
    val encoding = AudioFormat.ENCODING_PCM_16BIT
    val buffer = AudioRecord.getMinBufferSize(16000, channels, encoding)
    check(buffer > 0) { "This microphone does not support the recording format." }
    val record = AudioRecord(MediaRecorder.AudioSource.VOICE_RECOGNITION, 16000, channels, encoding, buffer.coerceAtLeast(bytesPerChunk * 3))
    try {
        check(record.state == AudioRecord.STATE_INITIALIZED) { "Could not open the microphone." }
        check(!stopped())
        record.startRecording()
        check(record.recordingState == AudioRecord.RECORDSTATE_RECORDING) { "Could not start the microphone." }
        routed(record.routedDevice?.productName?.toString() ?: "System default")
        started()
        val memory = ByteArrayOutputStream()
        val chunk = ByteArray(bytesPerChunk)
        val deadline = SystemClock.elapsedRealtime() + durationMs
        var lastSpeech = 0L
        var peak = 0
        var lastBuffer = SystemClock.elapsedRealtime()
        var ambient = 200.0
        while (!stopped() && SystemClock.elapsedRealtime() < deadline) {
            val read = record.read(chunk, 0, chunk.size, AudioRecord.READ_NON_BLOCKING)
            check(read >= 0) { "The microphone stopped delivering audio." }
            if (read == 0) {
                check(SystemClock.elapsedRealtime() - lastBuffer < 2500L) { "The microphone stopped delivering audio." }
                Thread.sleep(20)
                continue
            }
            memory.write(chunk, 0, read)
            var energy = 0.0
            for (i in 0 until read - 1 step 2) {
                val sample = ((chunk[i + 1].toInt() shl 8) or (chunk[i].toInt() and 255)).toShort().toDouble()
                peak = maxOf(peak, kotlin.math.abs(sample.toInt()))
                energy += sample * sample
            }
            val now = SystemClock.elapsedRealtime()
            lastBuffer = now
            val rms = sqrt(energy / (read / 2).coerceAtLeast(1))
            ambient = minOf(ambient, rms)
            if (rms >= maxOf(160.0, ambient * 2.5)) lastSpeech = now
            if (endOnSilence && lastSpeech > 0 && now - lastSpeech >= 1500) break
            if (endOnSilence && peak == 0 && memory.size() >= 160000) break
        }
        check(!stopped())
        check(memory.size() > 0) { "The microphone did not deliver any audio." }
        check(!endOnSilence || peak > 0) { "The microphone delivered only silence. Check input routing and volume." }
        val pcm = memory.toByteArray()
        return try { consume(pcm, peak) } finally { pcm.fill(0); chunk.fill(0) }
    } finally {
        runCatching { record.stop() }
        record.release()
    }
}
