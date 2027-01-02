package com.aegis.voice

import org.json.JSONObject
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.InetSocketAddress
import java.net.Proxy
import java.net.ServerSocket
import java.net.Socket
import java.net.URL
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

class SyncAuthException(message: String) : Exception(message)

/**
 * End-to-end encryption for sync and backups. The same format is implemented on Windows:
 * PBKDF2-HMAC-SHA1 (120000 iterations, 64 bytes -> AES key + MAC key),
 * AES-256-CBC/PKCS7 + HMAC-SHA256 over "AEGIS1" || salt || iv || ciphertext (encrypt-then-MAC).
 */
object SyncCodec {
    const val ITERATIONS = 120000
    private const val ALGORITHM_LABEL = "PBKDF2-HMAC-SHA1-120000/AES-256-CBC/HMAC-SHA256"
    private val ASSOCIATED_PREFIX = "AEGIS1".toByteArray(Charsets.US_ASCII)
    private val random = SecureRandom()

    fun encrypt(plaintext: String, passphrase: String): String {
        val salt = ByteArray(16)
        val iv = ByteArray(16)
        random.nextBytes(salt)
        random.nextBytes(iv)
        return encryptWith(plaintext, passphrase, salt, iv)
    }

    fun encryptWith(plaintext: String, passphrase: String, salt: ByteArray, iv: ByteArray): String {
        if (passphrase.isEmpty()) throw IllegalArgumentException("A sync passphrase is required.")
        if (salt.size != 16) throw IllegalArgumentException("Salt must be 16 bytes.")
        if (iv.size != 16) throw IllegalArgumentException("IV must be 16 bytes.")

        val keyMaterial = deriveKeys(passphrase, salt)
        val encKey = keyMaterial.copyOfRange(0, 32)
        val macKey = keyMaterial.copyOfRange(32, 64)
        val ciphertext = try {
            val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(encKey, "AES"), IvParameterSpec(iv))
            cipher.doFinal(plaintext.toByteArray(Charsets.UTF_8))
        } catch (exception: GeneralSecurityException) {
            throw IllegalStateException("AES encryption is unavailable: " + exception.message)
        }
        val mac = computeMac(macKey, salt, iv, ciphertext)
        val encoder = Base64.getEncoder()
        // Field order is fixed so the output matches the cross-language test vector exactly.
        return "{\"v\":1,\"alg\":\"" + ALGORITHM_LABEL + "\",\"salt\":\"" + encoder.encodeToString(salt) +
            "\",\"iv\":\"" + encoder.encodeToString(iv) + "\",\"data\":\"" + encoder.encodeToString(ciphertext) +
            "\",\"mac\":\"" + encoder.encodeToString(mac) + "\"}"
    }

    fun decrypt(envelopeJson: String, passphrase: String): String {
        if (passphrase.isEmpty()) throw SyncAuthException("A sync passphrase is required.")
        val root: JSONObject = try {
            JSONObject(envelopeJson)
        } catch (exception: Exception) {
            throw SyncAuthException("The encrypted bundle is malformed.")
        }
        if (root.intg("v", -1) != 1 || !root.has("salt") || !root.has("iv") || !root.has("data") || !root.has("mac") ||
            root.isNull("salt") || root.isNull("iv") || root.isNull("data") || root.isNull("mac")) {
            throw SyncAuthException("The encrypted bundle is missing required fields.")
        }
        val salt: ByteArray
        val iv: ByteArray
        val ciphertext: ByteArray
        val suppliedMac: ByteArray
        try {
            val decoder = Base64.getDecoder()
            salt = decoder.decode(root.str("salt"))
            iv = decoder.decode(root.str("iv"))
            ciphertext = decoder.decode(root.str("data"))
            suppliedMac = decoder.decode(root.str("mac"))
        } catch (exception: Exception) {
            throw SyncAuthException("The encrypted bundle is malformed.")
        }
        if (salt.size != 16 || iv.size != 16 || suppliedMac.size != 32 || ciphertext.isEmpty() || ciphertext.size % 16 != 0) {
            throw SyncAuthException("The encrypted bundle has invalid parameters.")
        }

        val keyMaterial = deriveKeys(passphrase, salt)
        val encKey = keyMaterial.copyOfRange(0, 32)
        val macKey = keyMaterial.copyOfRange(32, 64)
        val expectedMac = computeMac(macKey, salt, iv, ciphertext)
        if (!MessageDigest.isEqual(expectedMac, suppliedMac)) {
            throw SyncAuthException("Wrong passphrase or the encrypted bundle was modified.")
        }
        return try {
            val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(encKey, "AES"), IvParameterSpec(iv))
            String(cipher.doFinal(ciphertext), Charsets.UTF_8)
        } catch (exception: GeneralSecurityException) {
            throw SyncAuthException("The encrypted bundle could not be decrypted.")
        }
    }

    private fun deriveKeys(passphrase: String, salt: ByteArray): ByteArray {
        val factory = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA1")
        val spec = PBEKeySpec(passphrase.toCharArray(), salt, ITERATIONS, 64 * 8)
        return factory.generateSecret(spec).encoded
    }

    private fun computeMac(macKey: ByteArray, salt: ByteArray, iv: ByteArray, ciphertext: ByteArray): ByteArray {
        val mac = Mac.getInstance("HmacSHA256")
        mac.init(SecretKeySpec(macKey, "HmacSHA256"))
        mac.update(ASSOCIATED_PREFIX)
        mac.update(salt)
        mac.update(iv)
        mac.update(ciphertext)
        return mac.doFinal()
    }
}

/** Last-write-wins merge by entity Id and UpdatedAt, with tombstones (Deleted = true). */
object StateMerger {
    fun merge(local: AegisState, incoming: AegisState?): Int {
        if (incoming == null) return 0
        incoming.normalize()
        var changed = 0
        changed += mergeList(local.tasks, incoming.tasks, local.syncConflicts, "task")
        changed += mergeList(local.projects, incoming.projects, local.syncConflicts, "project")
        changed += mergeList(local.goals, incoming.goals, local.syncConflicts, "goal")
        changed += mergeList(local.events, incoming.events, local.syncConflicts, "event", ::calendarEventKey) { item, id ->
            StateJson.eventFromJson(StateJson.eventToJson(item)).apply { this.id = id }
        }
        changed += mergeList(local.memories, incoming.memories, local.syncConflicts, "memory")
        changed += mergeList(local.activities, incoming.activities, null, "activity")
        changed += mergeList(local.workLogs, incoming.workLogs, null, "worklog")
        changed += mergeList(local.decisions, incoming.decisions, null, "decision")
        changed += mergeList(local.recurringSeries, incoming.recurringSeries, local.syncConflicts, "series")
        changed += mergeList(local.contexts, incoming.contexts, null, "context")
        changed += mergeList(local.recommendationOutcomes, incoming.recommendationOutcomes, null, "outcome")
        changed += mergeList(local.syncConflicts, incoming.syncConflicts, null, "conflict")
        if (incoming.settings != null && incoming.settings.updatedAt > local.settings.updatedAt) {
            local.settings = incoming.settings
            changed++
        }
        local.normalize()
        return changed
    }

    private fun calendarEventKey(item: CalendarEvent): String {
        if (item.source != "google" || item.externalId.isEmpty()) return "id:" + item.id
        return "google:${item.calendarId.length}:${item.calendarId}${item.externalId}"
    }

    private fun <T : EntityBase> mergeList(
        local: MutableList<T>, incoming: List<T>, conflicts: MutableList<SyncConflict>?, entityType: String,
        identity: (T) -> String = { it.id }, withLocalId: ((T, String) -> T)? = null,
    ): Int {
        var changed = 0
        val index = HashMap<String, Int>()
        for (i in local.indices) {
            if (local[i].id.isNotEmpty()) index[identity(local[i])] = i
        }
        for (item in incoming) {
            if (item.id.isEmpty()) continue
            val key = identity(item)
            val existingIndex = index[key]
            if (existingIndex == null) {
                index[key] = local.size
                local.add(item)
                changed++
            } else if (item.updatedAt > local[existingIndex].updatedAt) {
                val existing = local[existingIndex]
                if (conflicts != null && existing.deleted != item.deleted && Math.abs(item.updatedAt - existing.updatedAt) <= 600000L) {
                    conflicts.add(SyncConflict().apply {
                        this.entityType = entityType
                        this.entityId = existing.id
                        this.title = "Concurrent delete/edit on $entityType"
                        this.summary = "Newer change (${if (item.deleted) "deleted" else "updated"}) won over simultaneous ${if (existing.deleted) "delete" else "edit"}."
                        this.createdAt = TimeUtil.now()
                        this.updatedAt = TimeUtil.now()
                    })
                }
                local[existingIndex] = if (item.id != existing.id && withLocalId != null) withLocalId(item, existing.id) else item
                changed++
            }
        }
        return changed
    }
}

object SyncProtocol {
    /**
     * Processes an encrypted sync request against the server's local state, saves the merged state and
     * returns an encrypted copy of the merged state. Throws SyncAuthException for a wrong passphrase.
     * Decryption and encryption (the expensive PBKDF2 work) happen outside [stateGate].
     */
    fun processEnvelope(store: LocalStore, envelopeJson: String, passphrase: String, stateGate: Any? = null): String {
        val plain = SyncCodec.decrypt(envelopeJson, passphrase)
        val incoming: AegisState = try {
            StateJson.stateFromJson(plain)
        } catch (exception: Exception) {
            throw SyncAuthException("The decrypted sync payload is not valid Aegis state.")
        }
        incoming.normalize()
        val mergedJson: String
        synchronized(stateGate ?: store) {
            StateMerger.merge(store.state, incoming)
            store.saveState()
            mergedJson = StateJson.serializeState(store.state)
        }
        return SyncCodec.encrypt(mergedJson, passphrase)
    }
}

/**
 * Minimal LAN HTTP server (raw ServerSocket so it works without any special Android permission).
 * Only /status (unauthenticated metadata) and /sync (passphrase-authenticated, end-to-end encrypted) exist.
 */
class SyncServer(private val deviceName: String, private val processEnvelope: (String) -> String) {
    @Volatile var port: Int = 0
        private set
    @Volatile var running: Boolean = false
        private set
    @Volatile var lastError: String = ""
        private set
    var onActivity: ((String) -> Unit)? = null
    private var listener: ServerSocket? = null
    private var acceptThread: Thread? = null

    fun start(port: Int): Boolean {
        if (running) return true
        if (port <= 0 || port > 65535) throw IllegalArgumentException("port")
        return try {
            val socket = ServerSocket()
            socket.reuseAddress = true
            socket.bind(InetSocketAddress(port))
            listener = socket
            this.port = port
            running = true
            lastError = ""
            val thread = Thread({ acceptLoop(socket) }, "AegisSyncServer")
            thread.isDaemon = true
            acceptThread = thread
            thread.start()
            raise("Sync server listening on port " + port + ".")
            true
        } catch (exception: Exception) {
            lastError = exception.message ?: exception.javaClass.simpleName
            listener = null
            running = false
            raise("Sync server could not start on port " + port + ": " + lastError)
            false
        }
    }

    fun stop() {
        running = false
        try { listener?.close() } catch (exception: Exception) { }
        listener = null
        raise("Sync server stopped.")
    }

    private fun acceptLoop(server: ServerSocket) {
        while (running) {
            val client: Socket = try {
                server.accept()
            } catch (exception: Exception) {
                break
            }
            val handler = Thread({ handleClient(client) }, "AegisSyncClient")
            handler.isDaemon = true
            handler.start()
        }
    }

    private fun handleClient(client: Socket) {
        try {
            client.use { socket ->
                socket.soTimeout = 15000
                val input = BufferedInputStream(socket.getInputStream())
                val output = socket.getOutputStream()
                val headerText = readHeaders(input) ?: return
                val lines = headerText.split("\r\n").filter { it.isNotEmpty() }
                if (lines.isEmpty()) return
                val requestLine = lines[0].split(" ")
                if (requestLine.size < 2) {
                    writeResponse(output, 400, "{\"error\":\"Bad request\"}")
                    return
                }
                val method = requestLine[0]
                val path = requestLine[1].split("?")[0]
                var contentLength = 0
                var expectContinue = false
                for (i in 1 until lines.size) {
                    val colon = lines[i].indexOf(':')
                    if (colon <= 0) continue
                    val name = lines[i].substring(0, colon).trim()
                    val value = lines[i].substring(colon + 1).trim()
                    if (name.equals("Content-Length", true)) contentLength = value.toIntOrNull() ?: 0
                    if (name.equals("Expect", true) && value.contains("100-continue", true)) expectContinue = true
                }

                if (method == "GET" && path == "/status") {
                    writeResponse(output, 200, "{\"name\":\"Aegis\",\"protocol\":1,\"device\":" + JSONObject.quote(deviceName) + "}")
                    return
                }
                if (method == "POST" && path == "/sync") {
                    if (contentLength <= 0 || contentLength > MAX_BODY_BYTES) {
                        writeResponse(output, 413, "{\"error\":\"Payload missing or too large\"}")
                        return
                    }
                    if (expectContinue) {
                        output.write("HTTP/1.1 100 Continue\r\n\r\n".toByteArray(Charsets.US_ASCII))
                        output.flush()
                    }
                    val bodyBytes = readExact(input, contentLength)
                    if (bodyBytes == null) {
                        writeResponse(output, 400, "{\"error\":\"Incomplete request body\"}")
                        return
                    }
                    val body = String(bodyBytes, Charsets.UTF_8)
                    try {
                        val response = processEnvelope(body)
                        writeResponse(output, 200, response)
                        raise("Sync completed with " + (socket.inetAddress?.hostAddress ?: "peer") + ".")
                    } catch (exception: SyncAuthException) {
                        writeResponse(output, 401, "{\"error\":" + JSONObject.quote(exception.message ?: "Authentication failed") + "}")
                        raise("Rejected sync request: authentication failed.")
                    } catch (exception: Exception) {
                        lastError = exception.message ?: exception.javaClass.simpleName
                        writeResponse(output, 500, "{\"error\":\"Sync failed on the host\"}")
                        raise("Sync request failed: " + lastError)
                    }
                    return
                }
                writeResponse(output, 404, "{\"error\":\"Not found\"}")
            }
        } catch (exception: Exception) {
            lastError = exception.message ?: exception.javaClass.simpleName
        }
    }

    private fun readHeaders(input: InputStream): String? {
        val buffer = ByteArrayOutputStream()
        while (buffer.size() < 16384) {
            val value = input.read()
            if (value < 0) return null
            buffer.write(value)
            val data = buffer.toByteArray()
            val length = data.size
            if (length >= 4 && data[length - 4] == 13.toByte() && data[length - 3] == 10.toByte() &&
                data[length - 2] == 13.toByte() && data[length - 1] == 10.toByte()) {
                return String(data, 0, length - 4, Charsets.US_ASCII)
            }
        }
        return null
    }

    private fun readExact(input: InputStream, length: Int): ByteArray? {
        val data = ByteArray(length)
        var offset = 0
        while (offset < length) {
            val read = input.read(data, offset, length - offset)
            if (read <= 0) return null
            offset += read
        }
        return data
    }

    private fun writeResponse(output: java.io.OutputStream, statusCode: Int, json: String) {
        val reason = when (statusCode) {
            200 -> "OK"
            400 -> "Bad Request"
            401 -> "Unauthorized"
            404 -> "Not Found"
            413 -> "Payload Too Large"
            else -> "Internal Server Error"
        }
        val body = json.toByteArray(Charsets.UTF_8)
        val headers = "HTTP/1.1 $statusCode $reason\r\n" +
            "Content-Type: application/json; charset=utf-8\r\n" +
            "Content-Length: ${body.size}\r\n" +
            "Cache-Control: no-store\r\n" +
            "Connection: close\r\n\r\n"
        output.write(headers.toByteArray(Charsets.US_ASCII))
        output.write(body)
        output.flush()
    }

    private fun raise(message: String) {
        try { onActivity?.invoke(message) } catch (exception: Exception) { }
    }

    companion object {
        private const val MAX_BODY_BYTES = 16 * 1024 * 1024
    }
}

object SyncClient {
    /** Pushes local state to a peer and returns the peer's merged state (also merged locally). */
    fun syncWithPeer(peerUrl: String, local: AegisState, passphrase: String, timeoutMs: Int): AegisState {
        if (peerUrl.isBlank()) throw IllegalStateException("Enter the peer's sync URL, for example http://192.168.1.10:8765")
        val url = URL(peerUrl.trim().trimEnd('/') + "/sync")
        val envelope = SyncCodec.encrypt(StateJson.serializeState(local), passphrase)
        val connection = url.openConnection(Proxy.NO_PROXY) as HttpURLConnection
        connection.requestMethod = "POST"
        connection.doOutput = true
        connection.useCaches = false
        connection.instanceFollowRedirects = false
        connection.connectTimeout = timeoutMs
        connection.readTimeout = timeoutMs
        connection.setRequestProperty("Content-Type", "application/json; charset=utf-8")
        connection.setRequestProperty("Accept", "application/json")
        connection.setRequestProperty("Connection", "close")

        val body = envelope.toByteArray(Charsets.UTF_8)
        connection.setFixedLengthStreamingMode(body.size)
        val responseText: String
        try {
            connection.outputStream.use { it.write(body) }
            val status = connection.responseCode
            if (status == 401) {
                try { connection.errorStream?.close() } catch (exception: Exception) { }
                throw SyncAuthException("The peer rejected the passphrase (or the network reply was altered).")
            }
            if (status != 200) {
                try { connection.errorStream?.close() } catch (exception: Exception) { }
                throw IllegalStateException("Peer returned HTTP $status.")
            }
            responseText = connection.inputStream.use { it.readBytes().toString(Charsets.UTF_8) }
        } catch (exception: SyncAuthException) {
            throw exception
        } catch (exception: IllegalStateException) {
            throw exception
        } catch (exception: IOException) {
            throw IllegalStateException("Could not reach the peer: " + (exception.message ?: exception.javaClass.simpleName))
        } finally {
            connection.disconnect()
        }

        val mergedPlain = SyncCodec.decrypt(responseText, passphrase)
        val remoteMerged: AegisState = try {
            StateJson.stateFromJson(mergedPlain)
        } catch (exception: Exception) {
            throw IllegalStateException("The peer returned invalid state.")
        }
        remoteMerged.normalize()
        StateMerger.merge(local, remoteMerged)
        return local
    }
}
