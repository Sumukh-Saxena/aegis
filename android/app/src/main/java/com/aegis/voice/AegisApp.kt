package com.aegis.voice

import android.app.Application
import android.content.Context
import android.os.Build
import java.net.Inet4Address
import java.net.NetworkInterface

/**
 * Shared application state container so the Activity, BroadcastReceivers, TileService and LAN SyncServer
 * all operate against the exact same [LocalStore] instance under a single lock ([stateGate]).
 */
class AegisApp : Application() {
    lateinit var store: LocalStore
        private set
    val stateGate = Any()
    @Volatile var syncServer: SyncServer? = null
        private set
    @Volatile private var syncPassphrase: String = ""
    @Volatile var lastSyncStatus: String = "Sync server stopped."
        private set
    @Volatile var syncBusy: Boolean = false
    @Volatile private var nextAutoSyncAt: Long = 0L
    @Volatile private var autoSyncBackoffSeconds: Int = 60
    var onSyncStatusChanged: ((String) -> Unit)? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        PlatformDefaults.deviceName = buildDeviceName()
        store = LocalStore(filesDir, AndroidSecretBox(this))
        synchronized(stateGate) {
            val legacy = loadLegacyImportIfNeeded()
            store.load(legacy)
            if (store.device.deviceName.isBlank() || store.device.deviceName == "Android device") {
                store.device.deviceName = buildDeviceName()
                try { store.saveDevice() } catch (exception: Exception) { }
            }
        }
        updateSyncServer()
        rescheduleAll()
    }

    private fun buildDeviceName(): String {
        val model = (Build.MODEL ?: "").trim()
        val manufacturer = (Build.MANUFACTURER ?: "").trim()
        return when {
            model.isEmpty() -> "Android device"
            manufacturer.isNotEmpty() && !model.startsWith(manufacturer, ignoreCase = true) ->
                manufacturer.replaceFirstChar { it.titlecase() } + " " + model
            else -> model
        }
    }

    private fun loadLegacyImportIfNeeded(): LegacyImport? {
        if (store.statePath.exists() || store.stateBackupPath.exists()) return null
        val tasksPrefs = getSharedPreferences("aegis_local", Context.MODE_PRIVATE)
        val voicePrefs = getSharedPreferences("aegis_voice", Context.MODE_PRIVATE)
        val tasksJson = tasksPrefs.getString("tasks", null)
        val voiceMap = voicePrefs.all
        if (tasksJson == null && voiceMap.isEmpty()) return null
        val legacy = LegacyImport()
        legacy.tasksJson = tasksJson
        if (voiceMap.isNotEmpty()) {
            legacy.voicePrefs = HashMap(voiceMap)
            val quickEnabled = voicePrefs.getBoolean("quickVoiceEnabled", false)
            if (quickEnabled) uiPrefs.edit().putBoolean(KEY_QUICK_VOICE, true).apply()
        }
        return legacy
    }

    val uiPrefs by lazy { getSharedPreferences("aegis_ui", Context.MODE_PRIVATE) }

    var quickVoiceEnabled: Boolean
        get() = uiPrefs.getBoolean(KEY_QUICK_VOICE, false)
        set(value) = uiPrefs.edit().putBoolean(KEY_QUICK_VOICE, value).apply()

    var lastDistractionAlertHour: Long
        get() = uiPrefs.getLong(KEY_LAST_DISTRACTION_HOUR, 0L)
        set(value) = uiPrefs.edit().putLong(KEY_LAST_DISTRACTION_HOUR, value).apply()

    var lastProactiveDate: String
        get() = uiPrefs.getString(KEY_LAST_PROACTIVE_DATE, "") ?: ""
        set(value) = uiPrefs.edit().putString(KEY_LAST_PROACTIVE_DATE, value).apply()

    inline fun <T> withState(block: (LocalStore) -> T): T = synchronized(stateGate) { block(store) }

    fun saveStateAndReschedule() {
        synchronized(stateGate) {
            store.saveState()
        }
        rescheduleAll()
    }

    fun rescheduleAll() {
        try {
            ReminderScheduler.rescheduleAll(this)
            BriefingScheduler.schedule(this)
            ActivityCheckScheduler.schedule(this)
        } catch (exception: Exception) {
            store.log("Alarm reschedule failed: " + (exception.message ?: exception.javaClass.simpleName))
        }
    }

    fun updateSyncServer() {
        val want: Boolean
        val port: Int
        val pass: String
        val deviceName: String
        synchronized(stateGate) {
            pass = store.secrets.syncPassphrase
            want = store.device.syncServerEnabled && pass.isNotEmpty()
            port = store.device.syncPort
            deviceName = store.device.deviceName
        }
        val current = syncServer
        if (want && current != null && current.running && current.port == port && syncPassphrase == pass) {
            return
        }
        current?.stop()
        syncServer = null
        syncPassphrase = pass
        if (!want) {
            val status = synchronized(stateGate) {
                if (store.device.syncServerEnabled && pass.isEmpty())
                    "Sync server enabled, waiting for passphrase."
                else "Sync server stopped."
            }
            reportSyncStatus(status)
            return
        }
        val server = SyncServer(deviceName) { envelope ->
            val currentPass = synchronized(stateGate) { store.secrets.syncPassphrase }
            if (currentPass.isEmpty()) throw SyncAuthException("Sync is not configured on this device.")
            val response = SyncProtocol.processEnvelope(store, envelope, currentPass, stateGate)
            rescheduleAll()
            response
        }
        server.onActivity = { message ->
            store.log(message)
            reportSyncStatus(message)
        }
        if (server.start(port)) {
            syncServer = server
            val ips = localIpAddresses()
            val hint = if (ips.isNotEmpty()) "http://${ips.first()}:$port" else "port $port"
            reportSyncStatus("Sync server listening on $hint")
        } else {
            reportSyncStatus("Sync server failed on port $port: ${server.lastError}")
        }
    }

    private fun reportSyncStatus(message: String) {
        lastSyncStatus = message
        try { onSyncStatusChanged?.invoke(message) } catch (exception: Exception) { }
    }

    fun runAutoSyncIfDue() {
        if (syncBusy) return
        val now = TimeUtil.now()
        if (now < nextAutoSyncAt) return
        val cfg = withState { store ->
            arrayOf<Any>(
                store.device.autoSyncEnabled,
                store.device.syncPeerUrl.trim(),
                store.secrets.syncPassphrase,
                store.device.syncIntervalMinutes,
            )
        }
        val enabled = cfg[0] as Boolean
        val url = cfg[1] as String
        val pass = cfg[2] as String
        val intervalMin = cfg[3] as Int
        if (!enabled || url.isEmpty() || pass.isEmpty()) return
        nextAutoSyncAt = now + Math.max(60, intervalMin * 60) * 1000L
        syncBusy = true
        val snapshot = snapshotState()
        Thread {
            try {
                val merged = SyncClient.syncWithPeer(url, snapshot, pass, 120000)
                withState { store ->
                    StateMerger.merge(store.state, merged)
                    store.device.lastSyncAt = TimeUtil.now()
                    store.device.lastSyncError = ""
                    store.saveState()
                    store.saveDevice()
                }
                autoSyncBackoffSeconds = 60
                rescheduleAll()
                reportSyncStatus("Auto-sync completed with $url")
            } catch (e: Exception) {
                val msg = e.message ?: e.javaClass.simpleName
                withState { store ->
                    store.device.lastSyncError = msg
                    store.saveDevice()
                }
                nextAutoSyncAt = TimeUtil.now() + Math.min(3600, autoSyncBackoffSeconds) * 1000L
                autoSyncBackoffSeconds = Math.min(3600, autoSyncBackoffSeconds * 2)
                reportSyncStatus("Auto-sync deferred: $msg")
            } finally {
                syncBusy = false
            }
        }.start()
    }

    fun snapshotState(): AegisState = synchronized(stateGate) {
        StateJson.stateFromJson(StateJson.serializeState(store.state))
    }

    companion object {
        @Volatile
        lateinit var instance: AegisApp
            private set

        private const val KEY_QUICK_VOICE = "quick_voice_enabled"
        private const val KEY_LAST_DISTRACTION_HOUR = "last_distraction_hour"
        private const val KEY_LAST_PROACTIVE_DATE = "last_proactive_date"

        fun get(context: Context): AegisApp = context.applicationContext as AegisApp

        fun isQuietHours(now: Long, device: DeviceSettings): Boolean {
            val minute = TimeUtil.minuteOfDay(now)
            val start = device.quietStartMinute
            val end = device.quietEndMinute
            if (start == end) return false
            return if (start < end) minute >= start && minute < end else minute >= start || minute < end
        }

        fun localIpAddresses(): List<String> {
            val result = mutableListOf<String>()
            try {
                val interfaces = NetworkInterface.getNetworkInterfaces() ?: return result
                for (iface in interfaces) {
                    if (!iface.isUp || iface.isLoopback) continue
                    for (address in iface.inetAddresses) {
                        if (address is Inet4Address && !address.isLoopbackAddress) {
                            result.add(address.hostAddress ?: continue)
                        }
                    }
                }
            } catch (exception: Exception) { }
            return result
        }
    }
}
