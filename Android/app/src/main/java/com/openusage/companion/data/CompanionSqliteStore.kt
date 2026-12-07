package com.openusage.companion.data

import android.content.ContentValues
import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import org.json.JSONArray
import org.json.JSONObject
import java.time.Instant

data class PersistedCompanionState(
    val isPaired: Boolean = false,
    val demoMode: Boolean = false,
    val hostUrl: String = "",
    val hostId: String = "",
    val bluetoothDeviceAddress: String = "",
    val bluetoothHostLabel: String = "",
    val transportMode: TransportMode = TransportMode.AUTO,
    val lastSnapshotJson: String? = null,
    val enable80: Boolean = true,
    val enable95: Boolean = true,
    val favorites: List<FavoriteMetricRef> = emptyList(),
    val dedupKeys: Set<AlertDedupKey> = emptySet(),
    val alertHistory: List<LocalAlertRecord> = emptyList(),
)

/**
 * SQLite store persisting the last valid snapshot, favorites, alert preferences,
 * alert deduplication keys (host, accountId, metricId, windowId, band), and recent history.
 */
class CompanionSqliteStore(context: Context) : SQLiteOpenHelper(
    context.applicationContext,
    DB_NAME,
    null,
    DB_VERSION,
) {
    override fun onCreate(db: SQLiteDatabase) {
        db.execSQL(
            """
            CREATE TABLE kv_state (
                k TEXT PRIMARY KEY,
                v TEXT NOT NULL
            )
            """.trimIndent(),
        )
        db.execSQL(
            """
            CREATE TABLE alert_dedup (
                host TEXT NOT NULL,
                account_id TEXT NOT NULL,
                metric_id TEXT NOT NULL,
                window_id TEXT NOT NULL,
                band TEXT NOT NULL,
                emitted_at_ms INTEGER NOT NULL,
                PRIMARY KEY (host, account_id, metric_id, window_id, band)
            )
            """.trimIndent(),
        )
        db.execSQL(
            """
            CREATE TABLE alert_history (
                id TEXT PRIMARY KEY,
                account_id TEXT NOT NULL,
                provider TEXT NOT NULL,
                account_label TEXT NOT NULL,
                metric_id TEXT NOT NULL,
                metric_label TEXT NOT NULL,
                used_percent REAL NOT NULL,
                band TEXT NOT NULL,
                resets_at_ms INTEGER,
                emitted_at_ms INTEGER NOT NULL
            )
            """.trimIndent(),
        )
    }

    override fun onUpgrade(db: SQLiteDatabase, oldVersion: Int, newVersion: Int) = Unit

    @Synchronized
    fun load(): PersistedCompanionState {
        val db = readableDatabase
        val kv = HashMap<String, String>()
        db.rawQuery("SELECT k, v FROM kv_state", null).use { c ->
            while (c.moveToNext()) kv[c.getString(0)] = c.getString(1)
        }

        val dedup = LinkedHashSet<AlertDedupKey>()
        db.rawQuery("SELECT host, account_id, metric_id, window_id, band FROM alert_dedup ORDER BY emitted_at_ms ASC", null).use { c ->
            while (c.moveToNext()) {
                val band = runCatching { AlertBand.valueOf(c.getString(4)) }.getOrNull() ?: continue
                dedup.add(AlertDedupKey(c.getString(0), c.getString(1), c.getString(2), c.getString(3), band))
            }
        }

        val history = ArrayList<LocalAlertRecord>()
        db.rawQuery(
            "SELECT id, account_id, provider, account_label, metric_id, metric_label, used_percent, band, resets_at_ms, emitted_at_ms FROM alert_history ORDER BY emitted_at_ms DESC LIMIT 20",
            null,
        ).use { c ->
            while (c.moveToNext()) {
                val band = runCatching { AlertBand.valueOf(c.getString(7)) }.getOrNull() ?: continue
                val resets = if (c.isNull(8)) null else Instant.ofEpochMilli(c.getLong(8))
                history.add(
                    LocalAlertRecord(
                        id = c.getString(0),
                        accountId = c.getString(1),
                        provider = c.getString(2),
                        accountLabel = c.getString(3),
                        metricId = c.getString(4),
                        metricLabel = c.getString(5),
                        usedPercent = c.getDouble(6),
                        band = band,
                        resetsAt = resets,
                        emittedAt = Instant.ofEpochMilli(c.getLong(9)),
                    ),
                )
            }
        }

        val mode = kv[K_TRANSPORT_MODE]
            ?.let { raw -> runCatching { TransportMode.valueOf(raw) }.getOrNull() }
            ?: TransportMode.AUTO
        return PersistedCompanionState(
            isPaired = kv[K_PAIRED] == "1",
            demoMode = kv[K_DEMO] == "1",
            hostUrl = kv[K_HOST].orEmpty(),
            hostId = kv[K_HOST_ID].orEmpty(),
            bluetoothDeviceAddress = kv[K_BLE_ADDRESS].orEmpty(),
            bluetoothHostLabel = kv[K_BLE_LABEL].orEmpty(),
            transportMode = mode,
            lastSnapshotJson = kv[K_SNAPSHOT],
            enable80 = kv[K_ALERT_80] != "0",
            enable95 = kv[K_ALERT_95] != "0",
            favorites = decodeFavorites(kv[K_FAVORITES]),
            dedupKeys = dedup,
            alertHistory = history,
        )
    }

    @Synchronized
    fun saveConfig(
        isPaired: Boolean,
        demoMode: Boolean,
        hostUrl: String,
        enable80: Boolean,
        enable95: Boolean,
        favorites: List<FavoriteMetricRef>,
        hostId: String = "",
        bluetoothDeviceAddress: String = "",
        bluetoothHostLabel: String = "",
        transportMode: TransportMode = TransportMode.AUTO,
    ) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            putKv(db, K_PAIRED, if (isPaired) "1" else "0")
            putKv(db, K_DEMO, if (demoMode) "1" else "0")
            putKv(db, K_HOST, hostUrl)
            putKv(db, K_HOST_ID, hostId)
            putKv(db, K_BLE_ADDRESS, bluetoothDeviceAddress)
            putKv(db, K_BLE_LABEL, bluetoothHostLabel)
            putKv(db, K_TRANSPORT_MODE, transportMode.name)
            putKv(db, K_ALERT_80, if (enable80) "1" else "0")
            putKv(db, K_ALERT_95, if (enable95) "1" else "0")
            putKv(db, K_FAVORITES, encodeFavorites(favorites))
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    @Synchronized
    fun saveSnapshotAndAlerts(
        snapshotJson: String,
        dedupKeys: Set<AlertDedupKey>,
        newAlerts: List<LocalAlertRecord>,
        nowMs: Long = System.currentTimeMillis(),
    ) {
        val db = writableDatabase
        db.beginTransaction()
        try {
            putKv(db, K_SNAPSHOT, snapshotJson)
            db.delete("alert_dedup", null, null)
            for (key in dedupKeys) {
                val cv = ContentValues().apply {
                    put("host", key.host)
                    put("account_id", key.accountId)
                    put("metric_id", key.metricId)
                    put("window_id", key.windowId)
                    put("band", key.band.name)
                    put("emitted_at_ms", nowMs)
                }
                db.insertWithOnConflict("alert_dedup", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
            }
            for (record in newAlerts) {
                val cv = ContentValues().apply {
                    put("id", record.id)
                    put("account_id", record.accountId)
                    put("provider", record.provider)
                    put("account_label", record.accountLabel)
                    put("metric_id", record.metricId)
                    put("metric_label", record.metricLabel)
                    put("used_percent", record.usedPercent)
                    put("band", record.band.name)
                    if (record.resetsAt != null) put("resets_at_ms", record.resetsAt.toEpochMilli()) else putNull("resets_at_ms")
                    put("emitted_at_ms", record.emittedAt.toEpochMilli())
                }
                db.insertWithOnConflict("alert_history", null, cv, SQLiteDatabase.CONFLICT_REPLACE)
            }
            db.execSQL("DELETE FROM alert_history WHERE id NOT IN (SELECT id FROM alert_history ORDER BY emitted_at_ms DESC LIMIT 50)")
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    @Synchronized
    fun wipeAll() {
        val db = writableDatabase
        db.beginTransaction()
        try {
            db.delete("kv_state", null, null)
            db.delete("alert_dedup", null, null)
            db.delete("alert_history", null, null)
            db.setTransactionSuccessful()
        } finally {
            db.endTransaction()
        }
    }

    private fun putKv(db: SQLiteDatabase, key: String, value: String) {
        val cv = ContentValues().apply {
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
        private const val DB_VERSION = 1
        private const val K_PAIRED = "is_paired"
        private const val K_DEMO = "demo_mode"
        private const val K_HOST = "host_url"
        private const val K_HOST_ID = "host_id"
        private const val K_BLE_ADDRESS = "ble_address"
        private const val K_BLE_LABEL = "ble_label"
        private const val K_TRANSPORT_MODE = "transport_mode"
        private const val K_SNAPSHOT = "last_snapshot_json"
        private const val K_ALERT_80 = "alert_80"
        private const val K_ALERT_95 = "alert_95"
        private const val K_FAVORITES = "favorites_json"
    }
}
