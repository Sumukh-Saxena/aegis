package com.aegis.voice

import org.json.JSONArray
import org.json.JSONObject
import java.io.File
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.text.SimpleDateFormat
import java.util.Date
import java.util.Locale

/** Encrypts local secrets at rest. Android uses the Keystore (AES/GCM); tests use a fake. */
interface SecretBox {
    fun seal(plain: ByteArray): ByteArray
    fun open(sealed: ByteArray): ByteArray
}

/**
 * Legacy data imported once from the old Android "voice slice": the task list and voice preferences that
 * were stored in SharedPreferences. Supplied by the app layer (or by tests) so the store stays pure JVM.
 */
class LegacyImport {
    /** Raw JSON array from SharedPreferences "aegis_local" key "tasks", or null when absent. */
    var tasksJson: String? = null
    /** Values from SharedPreferences "aegis_voice" (String / Boolean / Float / Int), or null when absent. */
    var voicePrefs: Map<String, Any?>? = null
}

/**
 * Local, offline-first persistence. Keeps shared state (state.json), device settings (local.json) and
 * encrypted secrets (secrets.dat) in the app's private files directory, mirroring the Windows store layout.
 */
class LocalStore(private val directory: File, private val secretBox: SecretBox) {
    var state: AegisState = AegisState()
    var device: DeviceSettings = DeviceSettings()
    var secrets: LocalSecrets = LocalSecrets()

    /** True when legacy Android preferences were migrated during the last [load]. */
    var legacyMigrated: Boolean = false
        private set

    val directoryPath: String get() = directory.absolutePath
    val statePath: File get() = File(directory, "state.json")
    val stateBackupPath: File get() = File(directory, "state.json.bak")
    val devicePath: File get() = File(directory, "local.json")
    val secretsPath: File get() = File(directory, "secrets.dat")
    val logPath: File get() = File(directory, "logs/aegis.log")

    init {
        if (!directory.exists()) directory.mkdirs()
    }

    /**
     * Loads state, device settings and secrets. [legacy] is consulted only when no state file exists at all,
     * so an existing user's data is never overwritten by old preferences.
     */
    fun load(legacy: LegacyImport? = null) {
        legacyMigrated = false
        state = loadState(legacy)
        device = loadDevice()
        secrets = loadSecrets()
    }

    private fun loadState(legacy: LegacyImport?): AegisState {
        if (statePath.exists()) {
            try {
                val parsed = StateJson.stateFromJson(statePath.readText(StandardCharsets.UTF_8))
                parsed.normalize()
                return parsed
            } catch (exception: Exception) {
                log("state.json could not be read: " + (exception.message ?: exception.javaClass.simpleName))
                quarantine(statePath)
            }
        }
        if (stateBackupPath.exists()) {
            try {
                val backup = StateJson.stateFromJson(stateBackupPath.readText(StandardCharsets.UTF_8))
                backup.normalize()
                log("Recovered state from state.json.bak.")
                return backup
            } catch (exception: Exception) {
                log("state.json.bak could not be read: " + (exception.message ?: exception.javaClass.simpleName))
            }
        }
        val migrated = migrateLegacy(legacy)
        if (migrated != null) return migrated
        val fresh = AegisState()
        fresh.normalize()
        return fresh
    }

    private fun loadDevice(): DeviceSettings {
        if (devicePath.exists()) {
            try {
                val loaded = StateJson.deviceFromJson(devicePath.readText(StandardCharsets.UTF_8))
                loaded.normalize()
                return loaded
            } catch (exception: Exception) {
                log("local.json could not be read: " + (exception.message ?: exception.javaClass.simpleName))
            }
        }
        val fresh = DeviceSettings()
        fresh.normalize()
        return fresh
    }

    private fun loadSecrets(): LocalSecrets {
        if (!secretsPath.exists()) return LocalSecrets()
        return try {
            val plain = secretBox.open(secretsPath.readBytes())
            StateJson.secretsFromJson(String(plain, StandardCharsets.UTF_8))
        } catch (exception: Exception) {
            log("secrets.dat could not be decrypted: " + (exception.message ?: exception.javaClass.simpleName))
            LocalSecrets()
        }
    }

    /** Converts the old SharedPreferences data into the shared state model. Returns null when there is nothing to migrate. */
    private fun migrateLegacy(legacy: LegacyImport?): AegisState? {
        if (legacy == null || (legacy.tasksJson == null && legacy.voicePrefs == null)) return null
        val migrated = AegisState()
        var migratedAnything = false

        val tasksJson = legacy.tasksJson
        if (tasksJson != null) {
            try {
                val array = JSONArray(tasksJson)
                for (i in 0 until array.length()) {
                    val item = array.optJSONObject(i) ?: continue
                    val title = item.str("title").trim()
                    if (title.isEmpty()) continue
                    val task = TaskItem()
                    val oldId = item.str("id").trim()
                    if (oldId.isNotEmpty()) task.id = oldId
                    val created = item.lng("createdAt", 0L)
                    val due = if (!item.has("dueAt") || item.isNull("dueAt")) 0L else item.lng("dueAt", 0L)
                    val completed = item.bool("completed", false)
                    task.title = title
                    task.createdAt = created
                    task.updatedAt = created
                    task.dueAt = due
                    if (item.bool("reminderSent", false)) task.reminderSentAt = if (due > 0) due else created
                    task.status = if (completed) "done" else "open"
                    if (completed) task.completedAt = if (created > 0) created else TimeUtil.now()
                    task.source = "legacy"
                    migrated.tasks.add(task)
                }
                migratedAnything = true
            } catch (exception: Exception) {
                log("Legacy task preferences could not be migrated: " + (exception.message ?: exception.javaClass.simpleName))
            }
        }

        val prefs = legacy.voicePrefs
        if (prefs != null) {
            try {
                val loadedDevice = loadDevice()
                fun str(key: String): String? = prefs[key] as? String
                fun bool(key: String): Boolean? = prefs[key] as? Boolean
                fun number(key: String): Number? = prefs[key] as? Number
                str("voice")?.let { loadedDevice.voiceName = it }
                str("style")?.let { if (it.isNotEmpty()) loadedDevice.communicationStyle = it }
                number("rate")?.let { rate ->
                    // Old prefs stored a TTS multiplier 0.5..2.0; device settings store -10..+10 (0 = normal).
                    loadedDevice.speakingRate = Math.round((rate.toFloat() - 1f) * 10f).coerceIn(-10, 10)
                }
                number("volume")?.let { loadedDevice.volume = it.toInt() }
                str("quietStart")?.let { TimeUtil.parseHhMm(it)?.let { minute -> loadedDevice.quietStartMinute = minute } }
                str("quietEnd")?.let { TimeUtil.parseHhMm(it)?.let { minute -> loadedDevice.quietEndMinute = minute } }
                bool("speakReminders")?.let { loadedDevice.speakReminders = it }
                bool("morningBriefingEnabled")?.let { migrated.settings.morningBriefingEnabled = it }
                str("morningBriefingTime")?.let { TimeUtil.parseHhMm(it)?.let { minute -> migrated.settings.morningBriefingMinute = minute } }
                str("lastBriefingDate")?.let { if (it.isNotEmpty()) loadedDevice.lastMorningBriefingDate = it }
                loadedDevice.normalize()
                device = loadedDevice
                migratedAnything = true
            } catch (exception: Exception) {
                log("Legacy voice preferences could not be migrated: " + (exception.message ?: exception.javaClass.simpleName))
            }
        }

        if (!migratedAnything) return null
        migrated.normalize()
        migrated.settings.updatedAt = TimeUtil.now()
        state = migrated
        try {
            saveState()
            saveDevice()
            legacyMigrated = true
            log("Migrated legacy Android preferences to the shared state model.")
        } catch (exception: Exception) {
            log("Could not save migrated state: " + (exception.message ?: exception.javaClass.simpleName))
        }
        return migrated
    }

    fun saveState() {
        state.normalize()
        writeFileWithBackup(statePath, StateJson.serializeState(state))
    }

    fun saveDevice() {
        device.normalize()
        writeFileWithBackup(devicePath, StateJson.serializeDevice(device))
    }

    fun saveSecrets() {
        val plain = StateJson.serializeSecrets(secrets).toByteArray(StandardCharsets.UTF_8)
        val sealed = secretBox.seal(plain)
        writeFileAtomic(secretsPath, sealed)
    }

    fun saveAll() {
        saveState()
        saveDevice()
        saveSecrets()
    }

    fun exportBackup(passphrase: String): String {
        val payload = StateJson.serializeBackup(state, device)
        return SyncCodec.encrypt(payload, passphrase)
    }

    /**
     * Imports an encrypted backup. Throws [SyncAuthException] when the passphrase is wrong or the bundle was
     * modified, and [IllegalStateException] when the decrypted payload is not Aegis backup data.
     */
    fun importBackup(envelopeJson: String, passphrase: String) {
        val plain = SyncCodec.decrypt(envelopeJson, passphrase)
        val payload = StateJson.parseBackupPayload(plain)
            ?: throw IllegalStateException("The backup file is not valid Aegis backup data.")
        if (payload.state == null) throw IllegalStateException("The backup did not contain Aegis state.")
        applyBackupPayload(payload)
    }

    /** Applies an already-decrypted backup payload, preserving this device's identity and sync server settings. */
    fun applyBackupPayload(payload: BackupPayload) {
        val incomingState = payload.state ?: throw IllegalStateException("The backup did not contain Aegis state.")
        incomingState.normalize()
        state = incomingState
        val incomingDevice = payload.device
        if (incomingDevice != null) {
            incomingDevice.normalize()
            incomingDevice.deviceId = device.deviceId
            incomingDevice.deviceName = device.deviceName
            incomingDevice.googleConnected = false
            incomingDevice.syncServerEnabled = device.syncServerEnabled
            incomingDevice.syncPort = device.syncPort
            device = incomingDevice
        }
        saveState()
        saveDevice()
    }

    private fun writeFileWithBackup(target: File, text: String) {
        val temporary = File(target.path + ".tmp")
        temporary.writeBytes(text.toByteArray(StandardCharsets.UTF_8))
        if (target.exists()) {
            val backup = File(target.path + ".bak")
            try {
                Files.copy(target.toPath(), backup.toPath(), StandardCopyOption.REPLACE_EXISTING)
            } catch (exception: Exception) {
                log("Could not rotate backup " + backup.name + ": " + (exception.message ?: ""))
            }
        }
        replace(temporary, target)
    }

    private fun writeFileAtomic(target: File, bytes: ByteArray) {
        val temporary = File(target.path + ".tmp")
        temporary.writeBytes(bytes)
        replace(temporary, target)
    }

    private fun replace(temporary: File, target: File) {
        try {
            Files.move(temporary.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
        } catch (exception: Exception) {
            Files.move(temporary.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
    }

    private fun quarantine(path: File) {
        try {
            val stamp = SimpleDateFormat("yyyyMMddHHmmss", Locale.US).format(Date())
            val target = File(path.path + ".corrupt-" + stamp)
            var unique = target
            var counter = 1
            while (unique.exists()) {
                unique = File(target.path + "-" + counter)
                counter++
            }
            Files.move(path.toPath(), unique.toPath())
            log("Moved unreadable file to " + unique.name)
        } catch (exception: Exception) {
            log("Could not quarantine " + path.name + ": " + (exception.message ?: ""))
        }
    }

    fun log(message: String) {
        try {
            val logDirectory = File(directory, "logs")
            if (!logDirectory.exists()) logDirectory.mkdirs()
            val logFile = logPath
            if (logFile.exists() && logFile.length() > 1024 * 1024) {
                val old = File(logFile.path + ".old")
                if (old.exists()) old.delete()
                Files.move(logFile.toPath(), old.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
            val stamp = SimpleDateFormat("yyyy-MM-dd HH:mm:ss", Locale.US).format(Date())
            logFile.appendText(stamp + "  " + message + "\n", StandardCharsets.UTF_8)
        } catch (exception: Exception) {
            // Logging must never take down the app.
        }
    }
}
