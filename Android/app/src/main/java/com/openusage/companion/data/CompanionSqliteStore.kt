package com.openusage.companion.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import androidx.core.database.sqlite.transaction
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import org.json.JSONArray
import org.json.JSONObject
import java.time.Duration
import java.time.Instant

data class PersistedCompanionState(
    val isPaired: Boolean = false,
    val demoMode: Boolean = false,
    val hostUrl: String = "",
    val hostId: String = "",
    val bluetoothDeviceAddress: String = "",
    val bluetoothHostLabel: String = "",
    val transportMode: TransportMode = TransportMode.AUTO,
    val lastReachableChannel: ActiveChannel? = null,
    val lastSyncOnline: Boolean = true,
    val lastSyncAt: Instant? = null,
    val lastConnectionIssue: ConnectionIssue? = null,
    val lastSnapshotJson: String? = null,
    val alertsEnabled: Boolean = true,
    val enable5hWindow: Boolean = true,
    val enableWeeklyWindow: Boolean = true,
    val enabledRemainingBands: Set<AlertBand> = AlertBand.entries.toSet(),
    val enableResetNotifications: Boolean = false,
    val favorites: List<FavoriteMetricRef> = emptyList(),
    val windowStates: Map<AlertWindowKey, AlertWindowState> = emptyMap(),
    val alertHistory: List<LocalAlertRecord> = emptyList(),
)

data class AtomicSnapshotCommitResult(
    val mergedSnapshot: SnapshotV1,
    val newAlerts: List<LocalAlertRecord>,
    val alertHistory: List<LocalAlertRecord>,
)

/**
 * SQLite store persisting the last valid snapshot, favorites, alert preferences,
 * per-window alert states (host, accountId, metricId, windowId), and recent history.
 */
class CompanionSqliteStore(
    context: Context,
    dbName: String = DB_NAME,
) : SQLiteOpenHelper(
        context.applicationContext,
        dbName,
        null,
        DB_VERSION,
    ) {
    @Volatile
    private var closed = false

    @Synchronized
    override fun close() {
        if (closed) return
        closed = true
        super.close()
    }

    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE kv_state (
                k TEXT PRIMARY KEY,
                v TEXT NOT NULL
            )
            """.trimIndent(),
        )
        createWindowStateTable(db)
        db.execSQL(
            """
            CREATE TABLE alert_history (
                id TEXT PRIMARY KEY,
                account_id TEXT NOT NULL,
                provider TEXT NOT NULL,
                account_label TEXT NOT NULL,
                metric_id TEXT NOT NULL,
                metric_label TEXT NOT NULL,
                window_type TEXT NOT NULL DEFAULT '5h',
                remaining_percent REAL NOT NULL DEFAULT 0,
                used_percent REAL NOT NULL,
                band TEXT NOT NULL,
                resets_at_ms INTEGER,
                emitted_at_ms INTEGER NOT NULL
            )
            """.trimIndent(),
        )
    }

    override fun onUpgrade(
        db: SQLiteDatabase,
        oldVersion: Int,
        newVersion: Int,
    ) {
        if (oldVersion < 2) {
            migrateV1ToV2(db)
        }
        if (oldVersion < 3) {
            migrateV2ToV3(db)
        }
    }

    private fun createWindowStateTable(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE IF NOT EXISTS alert_window_state (
                host TEXT NOT NULL,
                account_id TEXT NOT NULL,
                metric_id TEXT NOT NULL,
                window_id TEXT NOT NULL,
                last_level INTEGER NOT NULL,
                last_observed_at_ms INTEGER,
                resets_at_ms INTEGER,
                last_remaining_percent REAL,
                updated_at_ms INTEGER NOT NULL,
                PRIMARY KEY (host, account_id, metric_id, window_id)
            )
            """.trimIndent(),
        )
    }

    private fun migrateV2ToV3(db: SQLiteDatabase) {
        if (!hasColumn(db, "alert_window_state", "last_remaining_percent")) {
            db.execSQL("ALTER TABLE alert_window_state ADD COLUMN last_remaining_percent REAL")
        }
    }

    private fun migrateV1ToV2(db: SQLiteDatabase) {
        createWindowStateTable(db)

        // Ensure new columns exist on alert_history before migrating rows.
        if (!hasColumn(db, "alert_history", "window_type")) {
            db.execSQL("ALTER TABLE alert_history ADD COLUMN window_type TEXT NOT NULL DEFAULT '5h'")
        }
        if (!hasColumn(db, "alert_history", "remaining_percent")) {
            db.execSQL("ALTER TABLE alert_history ADD COLUMN remaining_percent REAL NOT NULL DEFAULT 0")
        }

        // Migrate legacy alert_dedup rows into alert_window_state without alert burst.
        if (tableExists(db, "alert_dedup")) {
            val migrated = LinkedHashMap<AlertWindowKey, Pair<Int, Long>>()
            db
                .rawQuery(
                    "SELECT host, account_id, metric_id, window_id, band, emitted_at_ms FROM alert_dedup",
                    null,
                ).use { c ->
                    while (c.moveToNext()) {
                        val key =
                            AlertWindowKey(
                                host = c.getString(0),
                                accountId = c.getString(1),
                                metricId = c.getString(2),
                                windowId = c.getString(3),
                            )
                        val level =
                            when (c.getString(4)) {
                                "CRIT_95" -> AlertBand.REM_10.remainingPercent
                                "WARN_80" -> AlertBand.REM_20.remainingPercent
                                else -> continue
                            }
                        val emittedMs = c.getLong(5)
                        val existing = migrated[key]
                        if (existing == null || level < existing.first) {
                            migrated[key] = level to maxOf(existing?.second ?: 0L, emittedMs)
                        }
                    }
                }
            for ((key, value) in migrated) {
                val cv =
                    ContentValues().apply {
                        put("host", key.host)
                        put("account_id", key.accountId)
                        put("metric_id", key.metricId)
                        put("window_id", key.windowId)
                        put("last_level", value.first)
                        putNull("last_observed_at_ms")
                        putNull("resets_at_ms")
                        put("updated_at_ms", value.second)
                    }
                db.insertWithOnConflict("alert_window_state", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
            }
        }

        // Migrate legacy alert_history rows to remaining percent and new band names.
        db.execSQL(
            """
            UPDATE alert_history
            SET remaining_percent = MAX(0.0, MIN(100.0, 100.0 - used_percent)),
                band = CASE band
                    WHEN 'WARN_80' THEN 'REM_20'
                    WHEN 'CRIT_95' THEN 'REM_10'
                    ELSE band
                END,
                window_type = CASE
                    WHEN metric_id IN ('weekly', 'gemini-weekly', '3p-weekly') THEN 'weekly'
                    ELSE '5h'
                END
            WHERE band IN ('WARN_80', 'CRIT_95')
            """.trimIndent(),
        )

        // Migrate legacy 80/95 preferences.
        val kv = loadKvMap(db)
        if (kv[K_ALERT_MIGRATED_V2] != "1") {
            val hasLegacy80 = kv.containsKey(K_ALERT_80)
            val hasLegacy95 = kv.containsKey(K_ALERT_95)
            if (hasLegacy80 || hasLegacy95) {
                val legacy80 = kv[K_ALERT_80] != "0"
                val legacy95 = kv[K_ALERT_95] != "0"
                val alertsEnabled = legacy80 || legacy95
                val bands =
                    if (legacy80) {
                        AlertBand.entries.toSet()
                    } else {
                        AlertBand.entries.toSet() - AlertBand.REM_20
                    }
                putKv(db, K_ALERTS_ENABLED, if (alertsEnabled) "1" else "0")
                putKv(db, K_ALERT_WINDOW_5H, "1")
                putKv(db, K_ALERT_WINDOW_WEEKLY, "1")
                putKv(db, K_ALERT_BANDS, encodeBands(bands))
            }
            putKv(db, K_ALERT_MIGRATED_V2, "1")
        }
    }

    @Synchronized
    fun load(
        includeWindowStates: Boolean = true,
        includeAlertHistory: Boolean = true,
    ): PersistedCompanionState {
        if (closed) return PersistedCompanionState()
        val db = readableDatabase
        val kv = loadKvMap(db)
        val windowStates =
            if (includeWindowStates) {
                loadWindowStates(db, hostFilter = null)
            } else {
                emptyMap()
            }
        val history =
            if (includeAlertHistory) {
                loadAlertHistory(db)
            } else {
                emptyList()
            }
        val prefs = decodePreferences(kv, notificationsPermissionGranted = true)

        val mode =
            kv[K_TRANSPORT_MODE]
                ?.let { raw -> runCatching { TransportMode.valueOf(raw) }.getOrNull() }
                ?: TransportMode.AUTO
        val lastReachableChannel = decodeReachableChannel(kv[K_LAST_REACHABLE_CHANNEL])
        val lastSyncOnline = kv[K_LAST_SYNC_ONLINE] != "0"
        val lastSyncAt = kv[K_LAST_SYNC_AT]?.toLongOrNull()?.let(Instant::ofEpochMilli)
        val lastConnectionIssue = decodeConnectionIssue(kv[K_LAST_CONNECTION_ISSUE])

        return PersistedCompanionState(
            isPaired = kv[K_PAIRED] == "1",
            demoMode = kv[K_DEMO] == "1",
            hostUrl = kv[K_HOST].orEmpty(),
            hostId = kv[K_HOST_ID].orEmpty(),
            bluetoothDeviceAddress = kv[K_BLE_ADDRESS].orEmpty(),
            bluetoothHostLabel = kv[K_BLE_LABEL].orEmpty(),
            transportMode = mode,
            lastReachableChannel = lastReachableChannel,
            lastSyncOnline = lastSyncOnline,
            lastSyncAt = lastSyncAt,
            lastConnectionIssue = lastConnectionIssue,
            lastSnapshotJson = kv[K_SNAPSHOT],
            alertsEnabled = prefs.alertsEnabled,
            enable5hWindow = prefs.enable5hWindow,
            enableWeeklyWindow = prefs.enableWeeklyWindow,
            enabledRemainingBands = prefs.enabledRemainingBands,
            enableResetNotifications = prefs.enableResetNotifications,
            favorites = decodeFavorites(kv[K_FAVORITES]),
            windowStates = windowStates,
            alertHistory = history,
        )
    }

    @Synchronized
    fun saveConfig(
        isPaired: Boolean,
        demoMode: Boolean,
        hostUrl: String,
        alertsEnabled: Boolean = true,
        enable5hWindow: Boolean = true,
        enableWeeklyWindow: Boolean = true,
        enabledRemainingBands: Set<AlertBand> = AlertBand.entries.toSet(),
        enableResetNotifications: Boolean = false,
        favorites: List<FavoriteMetricRef>,
        hostId: String = "",
        bluetoothDeviceAddress: String = "",
        bluetoothHostLabel: String = "",
        transportMode: TransportMode = TransportMode.AUTO,
    ) {
        if (closed) return
        val db = writableDatabase
        db.transaction {
            putKv(db, K_PAIRED, if (isPaired) "1" else "0")
            putKv(db, K_DEMO, if (demoMode) "1" else "0")
            putKv(db, K_HOST, hostUrl)
            putKv(db, K_HOST_ID, hostId)
            putKv(db, K_BLE_ADDRESS, bluetoothDeviceAddress)
            putKv(db, K_BLE_LABEL, bluetoothHostLabel)
            putKv(db, K_TRANSPORT_MODE, transportMode.name)
            putKv(db, K_ALERTS_ENABLED, if (alertsEnabled) "1" else "0")
            putKv(db, K_ALERT_WINDOW_5H, if (enable5hWindow) "1" else "0")
            putKv(db, K_ALERT_WINDOW_WEEKLY, if (enableWeeklyWindow) "1" else "0")
            putKv(db, K_ALERT_BANDS, encodeBands(enabledRemainingBands))
            putKv(db, K_ALERT_RESET_ENABLED, if (enableResetNotifications) "1" else "0")
            putKv(db, K_ALERT_MIGRATED_V2, "1")
            putKv(db, K_FAVORITES, encodeFavorites(favorites))
        }
    }

    /**
     * Atomically reads the previous snapshot and window states, applies temporal retraction,
     * evaluates remaining-quota alerts, persists only affected window states, and inserts
     * emitted alerts into alert_history inside a single SQLite transaction.
     */
    @Synchronized
    fun evaluateAndCommitSnapshot(
        host: String,
        incomingSnapshot: SnapshotV1,
        now: Instant,
        connectionOnline: Boolean,
        ttl: Duration? = incomingSnapshot.effectiveTtl(),
        notificationsPermissionGranted: Boolean,
        includeAlertHistory: Boolean = true,
    ): AtomicSnapshotCommitResult {
        if (closed) {
            return AtomicSnapshotCommitResult(
                mergedSnapshot = incomingSnapshot,
                newAlerts = emptyList(),
                alertHistory = emptyList(),
            )
        }
        val db = writableDatabase
        return db.transaction {
            val kv = loadKvMap(db)
            val previousSnapshot =
                kv[K_SNAPSHOT]
                    ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
                    ?.snapshot
            val merged = preventTemporalRetraction(previousSnapshot, incomingSnapshot)
            val prefs = decodePreferences(kv, notificationsPermissionGranted)
            val existingStates = loadWindowStates(db, hostFilter = host)

            val evaluation =
                AlertEvaluator.evaluatePure(
                    host = host,
                    snapshot = merged,
                    prefs = prefs,
                    now = now,
                    connectionOnline = connectionOnline,
                    ttl = ttl,
                    existingStates = existingStates,
                )

            val nowMs = now.toEpochMilli()
            putKv(db, K_SNAPSHOT, SnapshotParser.serialize(merged))
            putKv(db, K_LAST_SYNC_ONLINE, if (connectionOnline) "1" else "0")
            putKv(db, K_LAST_SYNC_AT, nowMs.toString())
            db.delete("kv_state", "k = ?", arrayOf(K_LAST_CONNECTION_ISSUE))
            for ((key, state) in evaluation.updatedStates) {
                val cv =
                    ContentValues().apply {
                        put("host", key.host)
                        put("account_id", key.accountId)
                        put("metric_id", key.metricId)
                        put("window_id", key.windowId)
                        put("last_level", state.lastLevel)
                        if (state.lastObservedAt != null) {
                            put("last_observed_at_ms", state.lastObservedAt.toEpochMilli())
                        } else {
                            putNull("last_observed_at_ms")
                        }
                        if (state.resetsAt != null) {
                            put("resets_at_ms", state.resetsAt.toEpochMilli())
                        } else {
                            putNull("resets_at_ms")
                        }
                        if (state.lastRemainingPercent != null) {
                            put("last_remaining_percent", state.lastRemainingPercent)
                        } else {
                            putNull("last_remaining_percent")
                        }
                        put("updated_at_ms", nowMs)
                    }
                db.insertWithOnConflict("alert_window_state", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
            }
            db.execSQL(
                "DELETE FROM alert_window_state WHERE (resets_at_ms IS NOT NULL AND resets_at_ms < ?) OR (resets_at_ms IS NULL AND updated_at_ms < ?)",
                arrayOf<Any>(
                    nowMs - EXPIRED_WINDOW_GRACE_MS,
                    nowMs - NULL_RESET_WINDOW_RETENTION_MS,
                ),
            )

            for (record in evaluation.emitted) {
                val cv =
                    ContentValues().apply {
                        put("id", record.id)
                        put("account_id", record.accountId)
                        put("provider", record.provider)
                        put("account_label", record.accountLabel)
                        put("metric_id", record.metricId)
                        put("metric_label", record.metricLabel)
                        put("window_type", record.window.wireId)
                        put("remaining_percent", record.remainingPercent)
                        put("used_percent", record.usedPercent)
                        put("band", if (record.isReset) RESET_BAND_WIRE else record.band?.name ?: RESET_BAND_WIRE)
                        if (record.resetsAt != null) {
                            put("resets_at_ms", record.resetsAt.toEpochMilli())
                        } else {
                            putNull("resets_at_ms")
                        }
                        put("emitted_at_ms", record.emittedAt.toEpochMilli())
                    }
                db.insertWithOnConflict("alert_history", null, cv, SQLiteDatabase.CONFLICT_IGNORE)
            }
            db.execSQL("DELETE FROM alert_history WHERE id NOT IN (SELECT id FROM alert_history ORDER BY emitted_at_ms DESC LIMIT 50)")

            val history = if (includeAlertHistory) loadAlertHistory(db) else emptyList()
            AtomicSnapshotCommitResult(
                mergedSnapshot = merged,
                newAlerts = evaluation.emitted,
                alertHistory = history,
            )
        }
    }

    @Synchronized
    fun saveSyncHealth(
        online: Boolean,
        syncedAt: Instant,
        issue: ConnectionIssue? = null,
    ) {
        if (closed) return
        val db = writableDatabase
        db.transaction {
            putKv(db, K_LAST_SYNC_ONLINE, if (online) "1" else "0")
            putKv(db, K_LAST_SYNC_AT, syncedAt.toEpochMilli().toString())
            if (online || issue == null) {
                db.delete("kv_state", "k = ?", arrayOf(K_LAST_CONNECTION_ISSUE))
            } else {
                putKv(db, K_LAST_CONNECTION_ISSUE, encodeConnectionIssue(issue))
            }
        }
    }

    @Synchronized
    fun loadLastReachableChannel(): ActiveChannel? {
        if (closed) return null
        val db = readableDatabase
        db
            .rawQuery(
                "SELECT v FROM kv_state WHERE k = ?",
                arrayOf(K_LAST_REACHABLE_CHANNEL),
            ).use { c ->
                if (!c.moveToFirst()) return null
                return decodeReachableChannel(c.getString(0))
            }
    }

    @Synchronized
    fun saveLastReachableChannel(channel: ActiveChannel?) {
        if (closed) return
        val db = writableDatabase
        db.transaction {
            if (channel == null || channel == ActiveChannel.LAST_READING) {
                db.delete("kv_state", "k = ?", arrayOf(K_LAST_REACHABLE_CHANNEL))
            } else {
                putKv(db, K_LAST_REACHABLE_CHANNEL, channel.name)
            }
        }
    }

    @Synchronized
    fun loadLastLanHostAddress(hostId: String): String? {
        if (closed || hostId.isBlank()) return null
        val db = readableDatabase
        db
            .rawQuery(
                "SELECT v FROM kv_state WHERE k = ?",
                arrayOf(lanHostAddressKey(hostId)),
            ).use { c ->
                if (!c.moveToFirst()) return null
                return c.getString(0)?.trim()?.takeIf { it.isNotEmpty() }
            }
    }

    @Synchronized
    fun saveLastLanHostAddress(
        hostId: String,
        address: String?,
    ) {
        if (closed || hostId.isBlank()) return
        val db = writableDatabase
        db.transaction {
            val trimmed = address?.trim().orEmpty()
            if (trimmed.isEmpty()) {
                db.delete("kv_state", "k = ?", arrayOf(lanHostAddressKey(hostId)))
            } else {
                putKv(db, lanHostAddressKey(hostId), trimmed)
            }
        }
    }

    @Synchronized
    fun clearWindowStatesForHost(host: String) {
        if (closed) return
        val db = writableDatabase
        db.transaction {
            db.delete("alert_window_state", "host = ?", arrayOf(host))
        }
    }

    @Synchronized
    fun wipeAll() {
        if (closed) return
        val db = writableDatabase
        db.transaction {
            db.delete("kv_state", null, null)
            db.delete("alert_window_state", null, null)
            db.delete("alert_history", null, null)
        }
    }

    private fun loadKvMap(db: SQLiteDatabase): HashMap<String, String> {
        val kv = HashMap<String, String>()
        db.rawQuery("SELECT k, v FROM kv_state", null).use { c ->
            while (c.moveToNext()) kv[c.getString(0)] = c.getString(1)
        }
        return kv
    }

    private fun loadWindowStates(
        db: SQLiteDatabase,
        hostFilter: String?,
    ): LinkedHashMap<AlertWindowKey, AlertWindowState> {
        val states = LinkedHashMap<AlertWindowKey, AlertWindowState>()
        val sql =
            if (hostFilter != null) {
                "SELECT host, account_id, metric_id, window_id, last_level, last_observed_at_ms, resets_at_ms, last_remaining_percent FROM alert_window_state WHERE host = ?"
            } else {
                "SELECT host, account_id, metric_id, window_id, last_level, last_observed_at_ms, resets_at_ms, last_remaining_percent FROM alert_window_state"
            }
        val args = if (hostFilter != null) arrayOf(hostFilter) else null
        db.rawQuery(sql, args).use { c ->
            while (c.moveToNext()) {
                val key =
                    AlertWindowKey(
                        host = c.getString(0),
                        accountId = c.getString(1),
                        metricId = c.getString(2),
                        windowId = c.getString(3),
                    )
                val obs = if (c.isNull(5)) null else Instant.ofEpochMilli(c.getLong(5))
                val reset = if (c.isNull(6)) null else Instant.ofEpochMilli(c.getLong(6))
                val lastRemaining = if (c.isNull(7)) null else c.getDouble(7)
                states[key] =
                    AlertWindowState(
                        lastLevel = c.getInt(4),
                        lastObservedAt = obs,
                        resetsAt = reset,
                        lastRemainingPercent = lastRemaining,
                    )
            }
        }
        return states
    }

    private fun loadAlertHistory(db: SQLiteDatabase): List<LocalAlertRecord> {
        val history = ArrayList<LocalAlertRecord>()
        db
            .rawQuery(
                "SELECT id, account_id, provider, account_label, metric_id, metric_label, window_type, remaining_percent, used_percent, band, resets_at_ms, emitted_at_ms FROM alert_history ORDER BY emitted_at_ms DESC LIMIT 20",
                null,
            ).use { c ->
                while (c.moveToNext()) {
                    val rawBand = c.getString(9)
                    val isReset = rawBand == RESET_BAND_WIRE
                    val band = if (isReset) null else parseBand(rawBand) ?: continue
                    val window = AlertWindow.fromWireId(c.getString(6)) ?: AlertWindow.FIVE_HOURS
                    val resets = if (c.isNull(10)) null else Instant.ofEpochMilli(c.getLong(10))
                    history.add(
                        LocalAlertRecord(
                            id = c.getString(0),
                            accountId = c.getString(1),
                            provider = c.getString(2),
                            accountLabel = c.getString(3),
                            metricId = c.getString(4),
                            metricLabel = c.getString(5),
                            window = window,
                            remainingPercent = c.getDouble(7),
                            usedPercent = c.getDouble(8),
                            band = band,
                            resetsAt = resets,
                            emittedAt = Instant.ofEpochMilli(c.getLong(11)),
                            isReset = isReset,
                        ),
                    )
                }
            }
        return history
    }

    private fun decodeReachableChannel(raw: String?): ActiveChannel? =
        raw
            ?.let { runCatching { ActiveChannel.valueOf(it) }.getOrNull() }
            ?.takeIf { it != ActiveChannel.LAST_READING }

    private fun encodeConnectionIssue(issue: ConnectionIssue): String =
        when (issue) {
            ConnectionIssue.MissingCredentials ->
                JSONObject()
                    .put("type", ISSUE_TYPE_MISSING_CREDENTIALS)
                    .toString()

            is ConnectionIssue.Revoked ->
                JSONObject()
                    .put("type", ISSUE_TYPE_REVOKED)
                    .put("channel", issue.channel.name)
                    .toString()

            is ConnectionIssue.UnpairedTransportMode ->
                JSONObject()
                    .put("type", ISSUE_TYPE_UNPAIRED_TRANSPORT_MODE)
                    .put("mode", issue.mode.name)
                    .toString()

            is ConnectionIssue.TransportError ->
                JSONObject()
                    .put("type", ISSUE_TYPE_TRANSPORT_ERROR)
                    .put("channel", issue.channel.name)
                    .put("message", issue.message)
                    .toString()
        }

    private fun decodeConnectionIssue(raw: String?): ConnectionIssue? {
        if (raw.isNullOrBlank()) return null
        return runCatching {
            val obj = JSONObject(raw)
            when (obj.optString("type")) {
                ISSUE_TYPE_MISSING_CREDENTIALS -> ConnectionIssue.MissingCredentials
                ISSUE_TYPE_REVOKED -> {
                    val channel = ActiveChannel.valueOf(obj.getString("channel"))
                    ConnectionIssue.Revoked(channel)
                }
                ISSUE_TYPE_UNPAIRED_TRANSPORT_MODE -> {
                    val mode = TransportMode.valueOf(obj.getString("mode"))
                    ConnectionIssue.UnpairedTransportMode(mode)
                }
                ISSUE_TYPE_TRANSPORT_ERROR -> {
                    val channel = ActiveChannel.valueOf(obj.getString("channel"))
                    val message = obj.optString("message", "")
                    ConnectionIssue.TransportError(channel, message)
                }
                else -> null
            }
        }.getOrNull()
    }

    private fun parseBand(raw: String): AlertBand? =
        when (raw) {
            "WARN_80" -> AlertBand.REM_20
            "CRIT_95" -> AlertBand.REM_10
            else -> runCatching { AlertBand.valueOf(raw) }.getOrNull()
        }

    private fun decodePreferences(
        kv: Map<String, String>,
        notificationsPermissionGranted: Boolean,
    ): AlertPreferences {
        val alertsEnabled = kv[K_ALERTS_ENABLED] != "0"
        val enable5h = kv[K_ALERT_WINDOW_5H] != "0"
        val enableWeekly = kv[K_ALERT_WINDOW_WEEKLY] != "0"
        val bands = kv[K_ALERT_BANDS]?.let(::decodeBands) ?: AlertBand.entries.toSet()
        val enableReset = kv[K_ALERT_RESET_ENABLED] == "1"
        return AlertPreferences(
            alertsEnabled = alertsEnabled,
            enable5hWindow = enable5h,
            enableWeeklyWindow = enableWeekly,
            enabledRemainingBands = bands,
            enableResetNotifications = enableReset,
            notificationsPermissionGranted = notificationsPermissionGranted,
        )
    }

    private fun encodeBands(bands: Set<AlertBand>): String = bands.sortedByDescending { it.remainingPercent }.joinToString(",") { it.remainingPercent.toString() }

    private fun decodeBands(raw: String): Set<AlertBand> {
        if (raw.isBlank()) return emptySet()
        return raw
            .split(',')
            .mapNotNull { it.trim().toIntOrNull()?.let(AlertBand::fromRemainingPercent) }
            .toSet()
    }

    private fun tableExists(
        db: SQLiteDatabase,
        table: String,
    ): Boolean {
        db
            .rawQuery(
                "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = ?",
                arrayOf(table),
            ).use { return it.moveToFirst() }
    }

    private fun hasColumn(
        db: SQLiteDatabase,
        table: String,
        column: String,
    ): Boolean {
        db.rawQuery("PRAGMA table_info($table)", null).use { c ->
            val nameIdx = c.getColumnIndex("name")
            while (c.moveToNext()) {
                if (nameIdx >= 0 && c.getString(nameIdx) == column) return true
            }
        }
        return false
    }

    private fun putKv(
        db: SQLiteDatabase,
        key: String,
        value: String,
    ) {
        val cv =
            ContentValues().apply {
                put("k", key)
                put("v", value)
            }
        db.insertWithOnConflict("kv_state", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
    }

    private fun encodeFavorites(favorites: List<FavoriteMetricRef>): String {
        val arr = JSONArray()
        for (fav in favorites) {
            arr.put(JSONObject().put("accountId", fav.accountId).put("metricId", fav.metricId))
        }
        return arr.toString()
    }

    private fun decodeFavorites(raw: String?): List<FavoriteMetricRef> {
        if (raw.isNullOrBlank()) return emptyList()
        return runCatching {
            val arr = JSONArray(raw)
            buildList {
                for (i in 0 until arr.length()) {
                    val obj = arr.optJSONObject(i) ?: continue
                    val acc = obj.optString("accountId", "")
                    val met = obj.optString("metricId", "")
                    if (acc.isNotBlank() && met.isNotBlank()) add(FavoriteMetricRef(acc, met))
                }
            }
        }.getOrDefault(emptyList())
    }

    companion object {
        private const val DB_NAME = "openusage_companion.db"
        private const val DB_VERSION = 3
        private const val EXPIRED_WINDOW_GRACE_MS = 24L * 60 * 60 * 1000
        private const val NULL_RESET_WINDOW_RETENTION_MS = 14L * 24 * 60 * 60 * 1000
        private const val K_PAIRED = "is_paired"
        private const val K_DEMO = "demo_mode"
        private const val K_HOST = "host_url"
        private const val K_HOST_ID = "host_id"
        private const val K_BLE_ADDRESS = "ble_address"
        private const val K_BLE_LABEL = "ble_label"
        private const val K_TRANSPORT_MODE = "transport_mode"
        private const val K_LAST_REACHABLE_CHANNEL = "last_reachable_channel"
        private const val K_LAST_SYNC_ONLINE = "last_sync_online"
        private const val K_LAST_SYNC_AT = "last_sync_at_ms"
        private const val K_LAST_CONNECTION_ISSUE = "last_connection_issue_json"
        private const val K_LAST_LAN_HOST_ADDRESS_PREFIX = "last_lan_host_address:"
        private const val K_SNAPSHOT = "last_snapshot_json"

        private const val ISSUE_TYPE_MISSING_CREDENTIALS = "missing_credentials"
        private const val ISSUE_TYPE_REVOKED = "revoked"
        private const val ISSUE_TYPE_UNPAIRED_TRANSPORT_MODE = "unpaired_transport_mode"
        private const val ISSUE_TYPE_TRANSPORT_ERROR = "transport_error"

        private fun lanHostAddressKey(hostId: String): String = "$K_LAST_LAN_HOST_ADDRESS_PREFIX$hostId"

        private const val K_ALERT_80 = "alert_80"
        private const val K_ALERT_95 = "alert_95"
        private const val K_ALERTS_ENABLED = "alerts_enabled"
        private const val K_ALERT_WINDOW_5H = "alert_window_5h"
        private const val K_ALERT_WINDOW_WEEKLY = "alert_window_weekly"
        private const val K_ALERT_BANDS = "alert_bands"
        private const val K_ALERT_RESET_ENABLED = "alert_reset_enabled"
        private const val K_ALERT_MIGRATED_V2 = "alert_migrated_v2"
        private const val K_FAVORITES = "favorites_json"
        private const val RESET_BAND_WIRE = "RESET"
    }
}
