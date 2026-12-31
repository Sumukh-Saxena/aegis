package com.aegis.voice

import org.json.JSONObject
import org.junit.Test
import com.aegis.voice.TestSupport.DAY
import com.aegis.voice.TestSupport.assertEqual
import com.aegis.voice.TestSupport.assertThrows
import com.aegis.voice.TestSupport.assertTrue
import com.aegis.voice.TestSupport.deleteRecursively
import com.aegis.voice.TestSupport.freeTcpPort
import com.aegis.voice.TestSupport.local
import com.aegis.voice.TestSupport.makeTask
import com.aegis.voice.TestSupport.newState
import com.aegis.voice.TestSupport.tempDir
import com.aegis.voice.TestSupport.testNow
import java.io.File
import java.net.HttpURLConnection
import java.net.Proxy
import java.net.URL
import java.nio.charset.StandardCharsets

/** Mirrors RunSyncTests / RunStoreTests from windows/tests/EngineSyncTests.cs, incl. the cross-language crypto vector. */
class SyncStoreTest {
    private val vectorPassphrase = "aegis-test-passphrase"
    private val vectorPlaintext = "{\"hello\":\"aegis\",\"n\":1}"
    private val vectorEnvelope = "{\"v\":1,\"alg\":\"PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256\"," +
        "\"salt\":\"AQIDBAUGBwgJCgsMDQ4PEA==\",\"iv\":\"oKGio6SlpqeoqaqrrK2urw==\"," +
        "\"data\":\"m9JCLGqVYDz/uQalf7O/3T6zuGwqoQuCWWW0SpzA6zg=\",\"mac\":\"+wGIuV9HTV55ItZ1c0lz53+X7KJUOTYphLFLwRS2ULA=\"}"

    @Test
    fun codecRoundTripAndTamperDetection() {
        val passphrase = "correct horse battery staple"
        val plain = "Aegis sync \u2713 \u2014 line\n2 \"quoted\""
        val envelope = SyncCodec.encrypt(plain, passphrase)
        assertEqual(plain, SyncCodec.decrypt(envelope, passphrase), "sync: codec roundtrip")
        assertTrue(envelope.contains("\"v\":1") && envelope.contains("PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256"), "sync: envelope algorithm label")
        assertTrue(!envelope.contains("Aegis sync"), "sync: envelope does not leak plaintext")
        assertThrows<SyncAuthException>("sync: wrong passphrase rejected") { SyncCodec.decrypt(envelope, "wrong passphrase") }
        assertThrows<SyncAuthException>("sync: empty passphrase rejected") { SyncCodec.decrypt(envelope, "") }
        assertThrows<IllegalArgumentException>("sync: encrypt requires passphrase") { SyncCodec.encrypt("data", "") }

        val tamperedData = JSONObject(envelope)
        val dataBytes = java.util.Base64.getDecoder().decode(tamperedData.getString("data"))
        dataBytes[0] = (dataBytes[0].toInt() xor 0x01).toByte()
        tamperedData.put("data", java.util.Base64.getEncoder().encodeToString(dataBytes))
        assertThrows<SyncAuthException>("sync: tampered ciphertext rejected") { SyncCodec.decrypt(tamperedData.toString(), passphrase) }

        val tamperedMac = JSONObject(envelope)
        val macBytes = java.util.Base64.getDecoder().decode(tamperedMac.getString("mac"))
        macBytes[5] = (macBytes[5].toInt() xor 0x80).toByte()
        tamperedMac.put("mac", java.util.Base64.getEncoder().encodeToString(macBytes))
        assertThrows<SyncAuthException>("sync: tampered MAC rejected") { SyncCodec.decrypt(tamperedMac.toString(), passphrase) }

        val movedIv = JSONObject(envelope)
        val ivBytes = java.util.Base64.getDecoder().decode(movedIv.getString("iv"))
        ivBytes[0] = (ivBytes[0].toInt() xor 0x01).toByte()
        movedIv.put("iv", java.util.Base64.getEncoder().encodeToString(ivBytes))
        assertThrows<SyncAuthException>("sync: tampered IV rejected") { SyncCodec.decrypt(movedIv.toString(), passphrase) }

        assertThrows<SyncAuthException>("sync: malformed envelope rejected") { SyncCodec.decrypt("not json at all", passphrase) }
        assertThrows<SyncAuthException>("sync: missing fields rejected") { SyncCodec.decrypt("{\"v\":1}", passphrase) }
        assertThrows<SyncAuthException>("sync: wrong version rejected") { SyncCodec.decrypt("{\"v\":2,\"alg\":\"x\",\"salt\":\"\",\"iv\":\"\",\"data\":\"\",\"mac\":\"\"}", passphrase) }

        // Deterministic cross-language vector (identical to VectorEnvelope in windows/tests/EngineSyncTests.cs).
        val salt = ByteArray(16) { i -> (i + 1).toByte() }
        val iv = ByteArray(16) { i -> (0xA0 + i).toByte() }
        val vector = SyncCodec.encryptWith(vectorPlaintext, vectorPassphrase, salt, iv)
        assertEqual(vectorPlaintext, SyncCodec.decrypt(vector, vectorPassphrase), "sync: vector decrypts")
        assertEqual(vectorEnvelope, vector, "sync: deterministic envelope matches cross-language vector")
    }

    @Test
    fun mergerLastWriteWinsWithTombstones() {
        val local = newState()
        local.tasks.add(TaskItem().also { it.id = "t1"; it.title = "Old"; it.status = "open"; it.importance = 3; it.createdAt = 50; it.updatedAt = 100 })
        val incoming = newState()
        incoming.tasks.add(TaskItem().also { it.id = "t1"; it.title = "New"; it.status = "open"; it.importance = 4; it.createdAt = 50; it.updatedAt = 200 })
        incoming.tasks.add(TaskItem().also { it.id = "t2"; it.title = "Remote only"; it.status = "open"; it.createdAt = 150; it.updatedAt = 150 })
        incoming.memories.add(MemoryItem().also { it.id = "m1"; it.title = "Remote memory"; it.content = "Remember"; it.createdAt = 150; it.updatedAt = 150 })
        incoming.settings.userName = "Remote"
        incoming.settings.updatedAt = 500
        val changed = StateMerger.merge(local, incoming)
        assertEqual(4, changed, "merge: changed count (task updated, task added, memory added, settings)")
        assertEqual("New", local.tasks.first { it.id == "t1" }.title, "merge: newer task wins")
        assertEqual(4, local.tasks.first { it.id == "t1" }.importance, "merge: newer task fields win")
        assertTrue(local.tasks.any { it.id == "t2" && it.title == "Remote only" }, "merge: new task added")
        assertTrue(local.memories.any { it.id == "m1" }, "merge: new memory added")
        assertEqual("Remote", local.settings.userName, "merge: newer settings win")

        val older = newState()
        older.tasks.add(TaskItem().also { it.id = "t1"; it.title = "Stale"; it.status = "open"; it.updatedAt = 150 })
        older.settings.userName = "Stale"
        older.settings.updatedAt = 400
        assertEqual(0, StateMerger.merge(local, older), "merge: older incoming changes ignored")
        assertEqual("New", local.tasks.first { it.id == "t1" }.title, "merge: older task not applied")
        assertEqual("Remote", local.settings.userName, "merge: older settings not applied")

        val tombstone = newState()
        tombstone.tasks.add(TaskItem().also { it.id = "t1"; it.title = "New"; it.status = "open"; it.deleted = true; it.updatedAt = 300 })
        assertEqual(1, StateMerger.merge(local, tombstone), "merge: newer tombstone applied")
        assertTrue(local.tasks.first { it.id == "t1" }.deleted, "merge: task marked deleted")
        assertTrue(!local.tasks.first { it.id == "t1" }.isOpen, "merge: tombstoned task is not open")

        val olderTombstone = newState()
        olderTombstone.tasks.add(TaskItem().also { it.id = "t1"; it.title = "New"; it.status = "open"; it.deleted = false; it.updatedAt = 250 })
        assertEqual(0, StateMerger.merge(local, olderTombstone), "merge: older resurrection ignored")
        assertTrue(local.tasks.first { it.id == "t1" }.deleted, "merge: tombstone survives older update")
    }

    @Test
    fun syncProtocolBetweenTwoStores() {
        val passphrase = "correct horse battery staple"
        val dirA = tempDir("proto-a")
        val dirB = tempDir("proto-b")
        try {
            val storeA = LocalStore(dirA, FakeSecretBox()); storeA.load()
            val storeB = LocalStore(dirB, FakeSecretBox()); storeB.load()
            storeA.state.tasks.add(TaskItem().also { it.id = "a1"; it.title = "From A"; it.status = "open"; it.importance = 3; it.createdAt = 1000; it.updatedAt = 1000 })
            storeB.state.tasks.add(TaskItem().also { it.id = "b1"; it.title = "From B"; it.status = "open"; it.importance = 3; it.createdAt = 900; it.updatedAt = 900 })
            storeB.saveState()

            val request = SyncCodec.encrypt(StateJson.serializeState(storeA.state), passphrase)
            val response = SyncProtocol.processEnvelope(storeB, request, passphrase)
            val mergedFromHost = StateJson.stateFromJson(SyncCodec.decrypt(response, passphrase))
            assertTrue(mergedFromHost.tasks.any { it.id == "a1" } && mergedFromHost.tasks.any { it.id == "b1" }, "protocol: response contains merged state")
            assertTrue(storeB.state.tasks.any { it.id == "a1" } && storeB.state.tasks.any { it.id == "b1" }, "protocol: host merged and kept its own task")
            val storeBReloaded = LocalStore(dirB, FakeSecretBox()); storeBReloaded.load()
            assertEqual(2, storeBReloaded.state.tasks.size, "protocol: host persisted merged state")
            assertThrows<SyncAuthException>("protocol: wrong passphrase rejected") { SyncProtocol.processEnvelope(storeB, request, "wrong") }
            val invalidPayload = SyncCodec.encrypt("this is not json", passphrase)
            assertThrows<SyncAuthException>("protocol: invalid decrypted payload rejected") { SyncProtocol.processEnvelope(storeB, invalidPayload, passphrase) }
            assertEqual(2, storeB.state.tasks.size, "protocol: rejected request leaves state untouched")
        } finally {
            deleteRecursively(dirA)
            deleteRecursively(dirB)
        }
    }

    @Test
    fun syncServerAndClientOverLoopback() {
        val passphrase = "correct horse battery staple"
        val hostDir = tempDir("host")
        val guestDir = tempDir("guest")
        try {
            val host = LocalStore(hostDir, FakeSecretBox()); host.load()
            val guest = LocalStore(guestDir, FakeSecretBox()); guest.load()
            host.state.tasks.add(TaskItem().also { it.id = "h1"; it.title = "Host task"; it.status = "open"; it.importance = 3; it.createdAt = 500; it.updatedAt = 500 })
            guest.state.tasks.add(TaskItem().also { it.id = "g1"; it.title = "Guest task"; it.status = "open"; it.importance = 3; it.createdAt = 600; it.updatedAt = 600 })
            host.saveState()
            guest.saveState()

            val port = freeTcpPort()
            val server = SyncServer("Test PC") { body -> SyncProtocol.processEnvelope(host, body, passphrase) }
            try {
                assertTrue(server.start(port), "server: starts on loopback port (" + server.lastError + ")")
                val connection = URL("http://127.0.0.1:$port/status").openConnection(Proxy.NO_PROXY) as HttpURLConnection
                connection.connectTimeout = 5000
                connection.readTimeout = 5000
                val status = connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
                connection.disconnect()
                assertTrue(status.contains("Test PC") && status.contains("\"protocol\":1"), "server: status endpoint: $status")

                val baseUrl = "http://127.0.0.1:$port"
                // PBKDF2 with 120000 iterations is deliberately slow; the server decrypts the request and
                // encrypts the reply, so allow a generous client timeout.
                val synced = SyncClient.syncWithPeer(baseUrl, guest.state, passphrase, 45000)
                assertTrue(synced.tasks.any { it.id == "h1" } && synced.tasks.any { it.id == "g1" }, "client: merged state returned")
                assertTrue(host.state.tasks.any { it.id == "h1" } && host.state.tasks.any { it.id == "g1" }, "server: host state has both tasks")
                guest.saveState()
                host.saveState()
                assertThrows<SyncAuthException>("client: wrong passphrase rejected") { SyncClient.syncWithPeer(baseUrl, guest.state, "wrong passphrase", 45000) }
            } finally {
                server.stop()
            }
        } finally {
            deleteRecursively(hostDir)
            deleteRecursively(guestDir)
        }
    }

    @Test
    fun storePersistenceSecretsAndBackup() {
        val now = testNow()
        val dir = tempDir("store")
        val restoreDir = tempDir("restore")
        try {
            val store = LocalStore(dir, FakeSecretBox())
            store.load()
            store.state.tasks.add(makeTask("Persisted task", 4, 0, now, 45))
            store.device.voiceName = "Android TTS voice"
            store.device.speakReminders = false
            store.secrets.llmApiKey = "sk-test-secret-value"
            store.saveAll()
            assertTrue(store.statePath.exists(), "store: state.json written")
            assertTrue(store.devicePath.exists(), "store: local.json written")
            assertTrue(store.secretsPath.exists(), "store: secrets.dat written")
            val secretsRaw = String(store.secretsPath.readBytes(), StandardCharsets.ISO_8859_1)
            assertTrue(!secretsRaw.contains("sk-test-secret-value"), "store: secrets are encrypted at rest")
            assertTrue(!store.statePath.readText(StandardCharsets.UTF_8).contains("sk-test-secret-value"), "store: shared state does not contain secrets")

            val reloaded = LocalStore(dir, FakeSecretBox())
            reloaded.load()
            assertEqual(1, reloaded.state.tasks.size, "store: state reloaded")
            assertEqual("Persisted task", reloaded.state.tasks[0].title, "store: task title reloaded")
            assertEqual(45, reloaded.state.tasks[0].estimateMinutes, "store: task estimate reloaded")
            assertEqual(now, reloaded.state.tasks[0].createdAt, "store: timestamps survive JSON roundtrip")
            assertEqual("Android TTS voice", reloaded.device.voiceName, "store: device settings reloaded")
            assertTrue(!reloaded.device.speakReminders, "store: device booleans reloaded")
            assertEqual("sk-test-secret-value", reloaded.secrets.llmApiKey, "store: secret decrypted via SecretBox")

            // ---------- Encrypted backup ----------
            val backup = store.exportBackup("backup-passphrase")
            assertTrue(backup.contains("\"v\":1") && !backup.contains("Persisted task") && !backup.contains("sk-test-secret-value"), "backup: encrypted and excludes secrets")
            val target = LocalStore(restoreDir, FakeSecretBox())
            target.load()
            val targetDeviceId = target.device.deviceId
            target.device.deviceName = "Restored phone"
            target.importBackup(backup, "backup-passphrase")
            assertEqual(1, target.state.tasks.size, "backup: import restores state")
            assertEqual("Persisted task", target.state.tasks[0].title, "backup: import restores task")
            assertEqual("Android TTS voice", target.device.voiceName, "backup: import restores device voice")
            assertEqual("Restored phone", target.device.deviceName, "backup: import keeps this device's name")
            assertEqual(targetDeviceId, target.device.deviceId, "backup: import keeps this device's id")
            assertThrows<SyncAuthException>("backup: wrong passphrase rejected") { target.importBackup(backup, "wrong") }
            val targetReloaded = LocalStore(restoreDir, FakeSecretBox())
            targetReloaded.load()
            assertEqual(1, targetReloaded.state.tasks.size, "backup: imported state persisted")
        } finally {
            deleteRecursively(dir)
            deleteRecursively(restoreDir)
        }
    }

    @Test
    fun legacySharedPreferencesMigration() {
        val dir = tempDir("legacy")
        try {
            val created1 = local(2026, 12, 1, 9, 0)
            val due1 = local(2026, 12, 5, 18, 0)
            val created2 = local(2026, 12, 2, 9, 0)
            val tasksJson = "[{\"id\":\"legacy1\",\"title\":\"Legacy task\",\"createdAt\":$created1,\"dueAt\":$due1,\"reminderSent\":false,\"completed\":false}," +
                "{\"id\":\"legacy2\",\"title\":\"Done legacy\",\"createdAt\":$created2,\"dueAt\":null,\"reminderSent\":false,\"completed\":true}]"
            val voicePrefs = mapOf<String, Any?>(
                "voice" to "Android TTS voice",
                "style" to "Warm",
                "rate" to 1.2f,
                "volume" to 70,
                "quietStart" to "22:00",
                "quietEnd" to "07:00",
                "speakReminders" to true,
                "morningBriefingEnabled" to true,
                "morningBriefingTime" to "08:00",
                "lastBriefingDate" to "2026-12-30"
            )
            val legacy = LegacyImport().also { it.tasksJson = tasksJson; it.voicePrefs = voicePrefs }
            val store = LocalStore(dir, FakeSecretBox())
            store.load(legacy)
            assertTrue(store.legacyMigrated, "legacy: migration flag set")
            assertEqual(2, store.state.tasks.size, "legacy: two tasks migrated")
            val migrated = store.state.tasks.first { it.id == "legacy1" }
            assertEqual("Legacy task", migrated.title, "legacy: title migrated")
            assertEqual(due1, migrated.dueAt, "legacy: due date migrated")
            assertEqual(created1, migrated.createdAt, "legacy: createdAt migrated")
            assertEqual("open", migrated.status, "legacy: open status migrated")
            assertEqual("legacy", migrated.source, "legacy: source tagged")
            val done = store.state.tasks.first { it.id == "legacy2" }
            assertTrue(done.isCompleted, "legacy: completed status migrated")
            assertEqual(created2, done.completedAt, "legacy: completion timestamp migrated")
            assertEqual("Android TTS voice", store.device.voiceName, "legacy: voice migrated")
            assertEqual(2, store.device.speakingRate, "legacy: speaking rate migrated")
            assertEqual(70, store.device.volume, "legacy: volume migrated")
            assertEqual("Warm", store.device.communicationStyle, "legacy: style migrated")
            assertEqual(1320, store.device.quietStartMinute, "legacy: quiet start migrated")
            assertEqual(420, store.device.quietEndMinute, "legacy: quiet end migrated")
            assertEqual("2026-12-30", store.device.lastMorningBriefingDate, "legacy: last briefing date migrated")
            assertTrue(store.state.settings.morningBriefingEnabled, "legacy: morning briefing flag migrated")
            assertEqual(480, store.state.settings.morningBriefingMinute, "legacy: morning briefing minute migrated")
            assertTrue(store.statePath.exists(), "legacy: state.json written on migration")
            assertTrue(store.devicePath.exists(), "legacy: local.json written on migration")

            val reloaded = LocalStore(dir, FakeSecretBox())
            reloaded.load()
            assertTrue(!reloaded.legacyMigrated, "legacy: no flag when nothing migrated")
            assertEqual(2, reloaded.state.tasks.size, "legacy: migrated state persists across reload")

            // Existing state is never overwritten by stale legacy preferences.
            val stale = LegacyImport().also { it.tasksJson = "[{\"id\":\"old\",\"title\":\"Should not appear\",\"createdAt\":1,\"dueAt\":null,\"reminderSent\":false,\"completed\":false}]" }
            val again = LocalStore(dir, FakeSecretBox())
            again.load(stale)
            assertEqual(2, again.state.tasks.size, "legacy: existing state wins over legacy prefs")
            assertTrue(again.state.tasks.none { it.title == "Should not appear" }, "legacy: stale legacy task not imported")
        } finally {
            deleteRecursively(dir)
        }
    }

    @Test
    fun corruptStateRecoveryAndQuarantine() {
        val now = testNow()
        val corruptDir = tempDir("corrupt")
        val brokenDir = tempDir("broken")
        try {
            val healthy = LocalStore(corruptDir, FakeSecretBox())
            healthy.load()
            healthy.state.tasks.add(makeTask("Keep me", 3, 0, now, 30))
            healthy.saveState()
            healthy.state.tasks[0].title = "Second version"
            healthy.state.tasks[0].updatedAt = now + 5
            healthy.saveState()
            healthy.statePath.writeText("{ this is not valid json", StandardCharsets.UTF_8)
            val recovered = LocalStore(corruptDir, FakeSecretBox())
            recovered.load()
            assertEqual(1, recovered.state.tasks.size, "recovery: backup state loaded")
            assertEqual("Keep me", recovered.state.tasks[0].title, "recovery: previous intact version restored from .bak")
            assertEqual(1, corruptDir.listFiles { file -> file.name.startsWith("state.json.corrupt-") }?.size ?: 0, "recovery: corrupt file quarantined")
            assertTrue(recovered.logPath.exists(), "recovery: log file written")

            File(brokenDir, "state.json").writeText("garbage", StandardCharsets.UTF_8)
            File(brokenDir, "local.json").writeText("garbage", StandardCharsets.UTF_8)
            val broken = LocalStore(brokenDir, FakeSecretBox())
            broken.load()
            assertEqual(0, broken.state.tasks.size, "recovery: fresh state when nothing can be recovered")
            assertTrue(broken.state.settings.dailyCapacityMinutes > 0, "recovery: normalized settings present")
            assertEqual(8765, broken.device.syncPort, "recovery: invalid device settings fall back to defaults")
            assertEqual(1, brokenDir.listFiles { file -> file.name.startsWith("state.json.corrupt-") }?.size ?: 0, "recovery: unreadable state quarantined")
        } finally {
            deleteRecursively(corruptDir)
            deleteRecursively(brokenDir)
        }
    }
}
