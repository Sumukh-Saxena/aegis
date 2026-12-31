package com.aegis.voice

import java.io.File
import java.net.ServerSocket
import java.nio.file.Files
import java.time.LocalDateTime
import java.util.concurrent.atomic.AtomicInteger

/** Shared helpers for the pure-JVM JUnit tests. Mirrors windows/tests/CoreTests.cs. */
object TestSupport {
    const val DAY: Long = 86400000L

    val checks = AtomicInteger(0)

    /** Fixed "now" used by the Windows tests: local 2026-12-31 10:00 (a Thursday). */
    fun testNow(): Long = TimeUtil.dateTimeToMillis(LocalDateTime.of(2026, 12, 31, 10, 0))

    fun local(year: Int, month: Int, day: Int, hour: Int = 0, minute: Int = 0): Long =
        TimeUtil.dateTimeToMillis(LocalDateTime.of(year, month, day, hour, minute))

    fun assertTrue(condition: Boolean, name: String) {
        checks.incrementAndGet()
        if (!condition) throw AssertionError("Failed: $name")
    }

    fun <T> assertEqual(expected: T, actual: T, name: String) {
        checks.incrementAndGet()
        if (expected != actual) throw AssertionError("Failed: $name (expected '$expected', got '$actual')")
    }

    inline fun <reified T : Throwable> assertThrows(name: String, block: () -> Unit) {
        checks.incrementAndGet()
        try {
            block()
        } catch (exception: Throwable) {
            if (exception is T) return
            throw AssertionError("Failed: $name (threw ${exception.javaClass.simpleName} instead of ${T::class.java.simpleName}: ${exception.message})")
        }
        throw AssertionError("Failed: $name (no exception thrown)")
    }

    fun tempDir(label: String): File {
        val root = File(System.getProperty("java.io.tmpdir"), "aegis-junit")
        if (!root.exists()) root.mkdirs()
        val dir = File(root, label + "-" + java.util.UUID.randomUUID().toString().replace("-", ""))
        dir.mkdirs()
        return dir
    }

    fun freeTcpPort(): Int {
        ServerSocket(0).use { socket ->
            socket.reuseAddress = true
            return socket.localPort
        }
    }

    fun newState(): AegisState {
        val state = AegisState()
        state.normalize()
        state.settings.dailyCapacityMinutes = 240
        state.settings.weekendCapacityMinutes = 60
        state.settings.workdayStartMinute = 9 * 60
        state.settings.workdayEndMinute = 17 * 60
        state.settings.bufferMinutes = 0
        state.settings.defaultTaskMinutes = 60
        state.settings.workingDays = mutableListOf(1, 2, 3, 4, 5)
        return state
    }

    fun makeTask(title: String, importance: Int, dueAt: Long, createdAt: Long, estimate: Int): TaskItem {
        val task = TaskItem()
        task.title = title
        task.status = "open"
        task.importance = importance
        task.dueAt = dueAt
        task.createdAt = createdAt
        task.updatedAt = createdAt
        task.estimateMinutes = estimate
        return task
    }

    fun runCommand(state: AegisState, text: String, now: Long): CommandOutcome =
        CommandProcessor.execute(state, CommandProcessor.parse(text, now), now, "test")

    fun runConfirmed(state: AegisState, text: String, now: Long): CommandOutcome {
        val outcome = runCommand(state, text, now)
        if (outcome.needsChoice) throw AssertionError("Unexpected choice for: $text")
        if (outcome.needsConfirmation) return CommandProcessor.confirm(state, outcome.pending, true, now, "test")
        return outcome
    }

    fun deleteRecursively(file: File) {
        try {
            if (file.isDirectory) {
                file.listFiles()?.forEach { deleteRecursively(it) }
            }
            Files.deleteIfExists(file.toPath())
        } catch (exception: Exception) {
            // Best-effort cleanup of temp test folders.
        }
    }
}

/** Simple reversible obfuscation standing in for the Android Keystore in pure-JVM tests. */
class FakeSecretBox(private val key: Byte = 0x5A) : SecretBox {
    override fun seal(plain: ByteArray): ByteArray = ByteArray(plain.size) { i -> (plain[i].toInt() xor key.toInt()).toByte() }
    override fun open(sealed: ByteArray): ByteArray = ByteArray(sealed.size) { i -> (sealed[i].toInt() xor key.toInt()).toByte() }
}
