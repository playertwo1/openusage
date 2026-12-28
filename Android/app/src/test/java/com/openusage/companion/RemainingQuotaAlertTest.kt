package com.openusage.companion

import android.content.Context
import android.database.sqlite.SQLiteDatabase
import android.database.sqlite.SQLiteOpenHelper
import androidx.core.app.NotificationCompat
import androidx.test.core.app.ApplicationProvider
import androidx.work.ListenableWorker
import androidx.work.testing.TestListenableWorkerBuilder
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.AlertWindowKey
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.data.TransportMode
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.SecretVault
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.time.Duration
import java.time.Instant
import java.time.ZoneId
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class RemainingQuotaAlertTest {
    private lateinit var context: Context

    @Before
    fun setUp() {
        context = ApplicationProvider.getApplicationContext()
        CompanionSqliteStore(context).wipeAll()
    }

    private fun limit(
        metricId: String,
        kind: LimitKind,
        label: String,
        usedPercent: Double?,
        observedAt: Instant? = Instant.parse("2026-12-01T12:40:00Z"),
        resetsAt: Instant? = Instant.parse("2026-12-01T15:00:00Z"),
        windowId: String? = "w-$metricId-1",
        status: LimitStatus = LimitStatus.CURRENT,
    ) = LimitSnapshot(
        metricId = metricId,
        kind = kind,
        label = label,
        usedPercent = usedPercent,
        observedAt = observedAt,
        resetsAt = resetsAt,
        windowId = windowId,
        status = status,
    )

    private fun fiveAccountFixture(
        cl1Used5h: Double = 20.0,
        cl1UsedWeekly: Double = 20.0,
        cl2Used5h: Double = 20.0,
        cl2UsedWeekly: Double = 20.0,
        ag1Gem5h: Double = 20.0,
        ag1GemWeekly: Double = 20.0,
        ag1ThreeP5h: Double = 20.0,
        ag1ThreePWeekly: Double = 20.0,
        ag2Gem5h: Double = 20.0,
        ag3ThreePWeekly: Double = 20.0,
        observedAt: Instant = Instant.parse("2026-12-01T12:40:00Z"),
        windowSuffix: String = "1",
    ): SnapshotV1 =
        SnapshotV1(
            schemaVersion = 1,
            generatedAt = observedAt.plusSeconds(30),
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "cl-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", cl1Used5h, observedAt, windowId = "w-cl1-5h-$windowSuffix"),
                                limit("weekly", LimitKind.WEEKLY, "Semanal", cl1UsedWeekly, observedAt, windowId = "w-cl1-wk-$windowSuffix"),
                            ),
                    ),
                    AccountSnapshot(
                        accountId = "cl-2",
                        provider = "claude",
                        label = "Conta 2",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", cl2Used5h, observedAt, windowId = "w-cl2-5h-$windowSuffix"),
                                limit("weekly", LimitKind.WEEKLY, "Semanal", cl2UsedWeekly, observedAt, windowId = "w-cl2-wk-$windowSuffix"),
                            ),
                    ),
                    AccountSnapshot(
                        accountId = "ag-1",
                        provider = "antigravity",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("gemini-5h", LimitKind.GROUP, "Gemini 5h", ag1Gem5h, observedAt, windowId = "w-ag1-g5-$windowSuffix"),
                                limit("gemini-weekly", LimitKind.GROUP, "Gemini", ag1GemWeekly, observedAt, windowId = "w-ag1-gw-$windowSuffix"),
                                limit("3p-5h", LimitKind.GROUP, "Claude 5h", ag1ThreeP5h, observedAt, windowId = "w-ag1-3p5-$windowSuffix"),
                                limit("3p-weekly", LimitKind.GROUP, "Claude Weekly", ag1ThreePWeekly, observedAt, windowId = "w-ag1-3pw-$windowSuffix"),
                                limit("unknown-group", LimitKind.GROUP, "Desconhecido", 95.0, observedAt, windowId = "w-ag1-unk-$windowSuffix"),
                            ),
                    ),
                    AccountSnapshot(
                        accountId = "ag-2",
                        provider = "antigravity",
                        label = "Conta 2",
                        limits =
                            listOf(
                                limit("gemini-5h", LimitKind.GROUP, "Gemini 5h", ag2Gem5h, observedAt, windowId = "w-ag2-g5-$windowSuffix"),
                                limit("gemini-weekly", LimitKind.GROUP, "Gemini", 10.0, observedAt, windowId = "w-ag2-gw-$windowSuffix"),
                                limit("3p-5h", LimitKind.GROUP, "Claude 5h", 10.0, observedAt, windowId = "w-ag2-3p5-$windowSuffix"),
                                limit("3p-weekly", LimitKind.GROUP, "Claude Weekly", 10.0, observedAt, windowId = "w-ag2-3pw-$windowSuffix"),
                            ),
                    ),
                    AccountSnapshot(
                        accountId = "ag-3",
                        provider = "antigravity",
                        label = "Conta 3",
                        limits =
                            listOf(
                                limit("gemini-5h", LimitKind.GROUP, "Gemini 5h", 10.0, observedAt, windowId = "w-ag3-g5-$windowSuffix"),
                                limit("gemini-weekly", LimitKind.GROUP, "Gemini", 10.0, observedAt, windowId = "w-ag3-gw-$windowSuffix"),
                                limit("3p-5h", LimitKind.GROUP, "Claude 5h", 10.0, observedAt, windowId = "w-ag3-3p5-$windowSuffix"),
                                limit("3p-weekly", LimitKind.GROUP, "Claude Weekly", ag3ThreePWeekly, observedAt, windowId = "w-ag3-3pw-$windowSuffix"),
                            ),
                    ),
                ),
        )

    @Test
    fun exactEqualityOnFiveThresholdsWithoutRoundingAndIndependentAccountsWindows() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-notebook-1"
        val prefs = AlertPreferences()
        val t0 = Instant.parse("2026-12-01T12:40:00Z")

        // 49.99% used = 50.01% remaining -> must NOT round to 50% and must NOT emit.
        val justAbove50 = fiveAccountFixture(cl1Used5h = 49.99, observedAt = t0)
        assertTrue(evaluator.evaluate(host, justAbove50, prefs, t0.plusSeconds(10), true).isEmpty())

        // Exact 50, 40, 30, 20, 10 remaining across 2 Claude + 3 Antigravity accounts simultaneously.
        val exactHits =
            evaluator.evaluate(
                host = host,
                snapshot =
                    fiveAccountFixture(
                        cl1Used5h = 50.0, // 50% remaining
                        cl1UsedWeekly = 60.0, // 40% remaining
                        cl2Used5h = 70.0, // 30% remaining
                        ag1Gem5h = 80.0, // 20% remaining
                        ag1ThreePWeekly = 90.0, // 10% remaining
                        ag2Gem5h = 79.6, // 20.4% remaining -> REM_30 (not rounded to 20%)
                        ag3ThreePWeekly = 90.0, // 10% remaining
                        observedAt = t0.plusSeconds(20),
                    ),
                prefs = prefs,
                now = t0.plusSeconds(30),
                connectionOnline = true,
            )

        assertEquals(7, exactHits.size)
        val byKey = exactHits.associateBy { "${it.accountId}:${it.metricId}" }
        assertEquals(AlertBand.REM_50, byKey["cl-1:5h"]?.band)
        assertEquals(AlertBand.REM_40, byKey["cl-1:weekly"]?.band)
        assertEquals(AlertBand.REM_30, byKey["cl-2:5h"]?.band)
        assertEquals(AlertBand.REM_20, byKey["ag-1:gemini-5h"]?.band)
        assertEquals(AlertBand.REM_10, byKey["ag-1:3p-weekly"]?.band)
        assertEquals(AlertBand.REM_30, byKey["ag-2:gemini-5h"]?.band)
        assertEquals(AlertBand.REM_10, byKey["ag-3:3p-weekly"]?.band)
        // Unknown Antigravity group ID at 95% used must never emit.
        assertFalse(byKey.containsKey("ag-1:unknown-group"))
    }

    @Test
    fun jump63To18To9AndFirstLowSnapshotEmitOnlyMostCritical() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-1"
        val prefs = AlertPreferences()
        val t0 = Instant.parse("2026-12-01T12:00:00Z")

        // 63% remaining (37% used) -> no alert.
        assertTrue(
            evaluator
                .evaluate(host, fiveAccountFixture(cl2Used5h = 37.0, observedAt = t0), prefs, t0.plusSeconds(5), true)
                .isEmpty(),
        )

        // Jump 63% -> 18% remaining (82% used) -> emits ONLY 20% band with "restam 18%".
        val at18 =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl2Used5h = 82.0, observedAt = t0.plusSeconds(60)),
                prefs,
                t0.plusSeconds(65),
                true,
            )
        assertEquals(1, at18.size)
        assertEquals(AlertBand.REM_20, at18.single().band)
        val copy18 = CompanionNotificationHelper.formatNotificationCopy(at18.single(), t0.plusSeconds(65), ZoneId.of("UTC"))
        assertTrue(copy18.summaryLine.contains("restam 18%"))

        // Jump 18% -> 9% remaining (91% used) -> emits ONLY 10% band with "restam 9%".
        val at9 =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl2Used5h = 91.0, observedAt = t0.plusSeconds(120)),
                prefs,
                t0.plusSeconds(125),
                true,
            )
        assertEquals(1, at9.size)
        assertEquals(AlertBand.REM_10, at9.single().band)
        val copy9 = CompanionNotificationHelper.formatNotificationCopy(at9.single(), t0.plusSeconds(125), ZoneId.of("UTC"))
        assertTrue(copy9.summaryLine.contains("restam 9%"))

        // First reading in a new cycle already at 18% remaining -> emits ONLY REM_20 and covers 50/40/30/20.
        val firstLow =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl1Used5h = 82.0, observedAt = t0.plusSeconds(180), windowSuffix = "2"),
                prefs,
                t0.plusSeconds(185),
                true,
            )
        assertEquals(1, firstLow.size)
        assertEquals(AlertBand.REM_20, firstLow.single().band)
    }

    @Test
    fun recovery29To34To29ReAlertsWhileOutOfOrderAndDuplicatesDoNot() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-1"
        val prefs = AlertPreferences()
        val t0 = Instant.parse("2026-12-01T12:00:00Z")

        // 29% remaining (71% used) -> emits REM_30.
        val first29 =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl1Used5h = 71.0, observedAt = t0),
                prefs,
                t0.plusSeconds(5),
                true,
            )
        assertEquals(1, first29.size)
        assertEquals(AlertBand.REM_30, first29.single().band)

        // Repeating 29% with newer timestamp -> NO re-alert.
        assertTrue(
            evaluator
                .evaluate(
                    host,
                    fiveAccountFixture(cl1Used5h = 71.0, observedAt = t0.plusSeconds(30)),
                    prefs,
                    t0.plusSeconds(35),
                    true,
                ).isEmpty(),
        )

        // Out-of-order reading at 34% with OLDER timestamp -> ignored, must NOT recover.
        assertTrue(
            evaluator
                .evaluate(
                    host,
                    fiveAccountFixture(cl1Used5h = 66.0, observedAt = t0.minusSeconds(10)),
                    prefs,
                    t0.plusSeconds(40),
                    true,
                ).isEmpty(),
        )

        // Valid newer reading at 34% remaining (66% used) -> recovers to level 40 without emitting.
        assertTrue(
            evaluator
                .evaluate(
                    host,
                    fiveAccountFixture(cl1Used5h = 66.0, observedAt = t0.plusSeconds(60)),
                    prefs,
                    t0.plusSeconds(65),
                    true,
                ).isEmpty(),
        )

        // Drops back to 29% remaining (71% used) -> re-emits REM_30.
        val second29 =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl1Used5h = 71.0, observedAt = t0.plusSeconds(90)),
                prefs,
                t0.plusSeconds(95),
                true,
            )
        assertEquals(1, second29.size)
        assertEquals(AlertBand.REM_30, second29.single().band)

        // Confirmed reset (new windowId) -> recalculates and emits again.
        val resetHit =
            evaluator.evaluate(
                host,
                fiveAccountFixture(cl1Used5h = 71.0, observedAt = t0.plusSeconds(120), windowSuffix = "2"),
                prefs,
                t0.plusSeconds(125),
                true,
            )
        assertEquals(1, resetHit.size)
        assertEquals(AlertBand.REM_30, resetHit.single().band)
    }

    @Test
    fun rejectsStaleOfflineUndefinedWindowAndMissingWindowId() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-1"
        val prefs = AlertPreferences()
        val now = Instant.parse("2026-12-01T12:40:00Z")

        val badSnapshot =
            SnapshotV1(
                schemaVersion = 1,
                generatedAt = now,
                accounts =
                    listOf(
                        AccountSnapshot(
                            accountId = "cl-1",
                            provider = "claude",
                            label = "Conta 1",
                            limits =
                                listOf(
                                    limit("5h", LimitKind.SESSION, "Janela de 5 h", 95.0, observedAt = now.minusSeconds(3600), status = LimitStatus.CURRENT),
                                    limit("weekly", LimitKind.WEEKLY, "Semanal", 95.0, observedAt = now, windowId = null),
                                    limit("other-5h", LimitKind.OTHER, "Janela de 5 h", 95.0, observedAt = now, windowId = "w-oth"),
                                    limit("unavail", LimitKind.SESSION, "Janela de 5 h", 95.0, observedAt = now, status = LimitStatus.UNAVAILABLE),
                                ),
                        ),
                    ),
            )

        assertTrue(evaluator.evaluate(host, badSnapshot, prefs, now, connectionOnline = true).isEmpty())
        assertTrue(evaluator.evaluate(host, fiveAccountFixture(cl1Used5h = 90.0, observedAt = now), prefs, now, connectionOnline = false).isEmpty())
    }

    @Test
    fun concurrentManualAndWorkerEvaluationsEmitOnlyOnceAtomically() =
        runBlocking {
            val store = CompanionSqliteStore(context)
            val host = "host-concurrent"
            val now = Instant.parse("2026-12-01T12:41:00Z")
            val snap = fiveAccountFixture(cl1Used5h = 82.0, observedAt = Instant.parse("2026-12-01T12:40:00Z"))
            store.saveConfig(isPaired = true, demoMode = false, hostUrl = "https://pc.ts.net", favorites = emptyList(), hostId = host)

            val pool = Executors.newFixedThreadPool(2)
            val ready = CountDownLatch(2)
            val go = CountDownLatch(1)

            val results =
                (1..2).map {
                    async(Dispatchers.IO) {
                        val future =
                            pool.submit<List<LocalAlertRecord>> {
                                ready.countDown()
                                go.await()
                                store
                                    .evaluateAndCommitSnapshot(
                                        host = host,
                                        incomingSnapshot = snap,
                                        now = now,
                                        connectionOnline = true,
                                        notificationsPermissionGranted = true,
                                    ).newAlerts
                            }
                        future.get()
                    }
                }
            ready.await()
            go.countDown()
            val allEmitted = results.awaitAll().flatten()
            pool.shutdown()

            assertEquals("Only one concurrent caller may win the emission", 1, allEmitted.size)
            assertEquals(AlertBand.REM_20, allEmitted.single().band)
        }

    @Test
    fun sqliteMigratesV1PreferencesWith80DisabledAndDedupWithoutAlertBurst() {
        val dbName = "test_migration_v1_80_disabled.db"
        context.deleteDatabase(dbName)

        // Create a v1 database with alert_80 = "0" (disabled), alert_95 = "1", and existing dedup key.
        object : SQLiteOpenHelper(context, dbName, null, 1) {
            override fun onCreate(db: SQLiteDatabase) {
                db.execSQL("CREATE TABLE kv_state (k TEXT PRIMARY KEY, v TEXT NOT NULL)")
                db.execSQL("CREATE TABLE alert_dedup (host TEXT NOT NULL, account_id TEXT NOT NULL, metric_id TEXT NOT NULL, window_id TEXT NOT NULL, band TEXT NOT NULL, emitted_at_ms INTEGER NOT NULL, PRIMARY KEY (host, account_id, metric_id, window_id, band))")
                db.execSQL("CREATE TABLE alert_history (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, provider TEXT NOT NULL, account_label TEXT NOT NULL, metric_id TEXT NOT NULL, metric_label TEXT NOT NULL, used_percent REAL NOT NULL, band TEXT NOT NULL, resets_at_ms INTEGER, emitted_at_ms INTEGER NOT NULL)")
                db.execSQL("INSERT INTO kv_state (k, v) VALUES ('is_paired', '1'), ('host_id', 'host-v1'), ('alert_80', '0'), ('alert_95', '1')")
                db.execSQL("INSERT INTO alert_dedup VALUES ('host-v1', 'cl-1', '5h', 'w-cl1-5h-1', 'WARN_80', 1764592800000)")
                db.execSQL("INSERT INTO alert_history VALUES ('old-1', 'cl-1', 'claude', 'Conta 1', '5h', 'Janela de 5 h', 82.0, 'WARN_80', NULL, 1764592800000)")
            }

            override fun onUpgrade(
                db: SQLiteDatabase,
                oldVersion: Int,
                newVersion: Int,
            ) = Unit
        }.use { it.writableDatabase }

        val store = CompanionSqliteStore(context, dbName = dbName)
        val loaded = store.load()
        assertTrue(loaded.alertsEnabled)
        assertFalse("Legacy disabled 80% used must disable 20% remaining", AlertBand.REM_20 in loaded.enabledRemainingBands)
        assertTrue(AlertBand.REM_50 in loaded.enabledRemainingBands)
        assertTrue(AlertBand.REM_10 in loaded.enabledRemainingBands)
        assertEquals(1, loaded.alertHistory.size)
        assertEquals(AlertBand.REM_20, loaded.alertHistory.single().band)

        // Evaluating at 82% used (18% remaining) must NOT emit a burst for 50/40/30/20!
        val now = Instant.parse("2026-12-01T12:41:00Z")
        val commit =
            store.evaluateAndCommitSnapshot(
                host = "host-v1",
                incomingSnapshot = fiveAccountFixture(cl1Used5h = 82.0, observedAt = Instant.parse("2026-12-01T12:40:00Z")),
                now = now,
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertTrue("Migrated dedup must prevent alert burst", commit.newAlerts.isEmpty())
    }

    @Test
    fun sqliteMigrationPreservesMasterDisabledWhenBothLegacyAlertsWereDisabled() {
        val dbName = "test_migration_v1_both_disabled.db"
        context.deleteDatabase(dbName)

        object : SQLiteOpenHelper(context, dbName, null, 1) {
            override fun onCreate(db: SQLiteDatabase) {
                db.execSQL("CREATE TABLE kv_state (k TEXT PRIMARY KEY, v TEXT NOT NULL)")
                db.execSQL("CREATE TABLE alert_dedup (host TEXT NOT NULL, account_id TEXT NOT NULL, metric_id TEXT NOT NULL, window_id TEXT NOT NULL, band TEXT NOT NULL, emitted_at_ms INTEGER NOT NULL, PRIMARY KEY (host, account_id, metric_id, window_id, band))")
                db.execSQL("CREATE TABLE alert_history (id TEXT PRIMARY KEY, account_id TEXT NOT NULL, provider TEXT NOT NULL, account_label TEXT NOT NULL, metric_id TEXT NOT NULL, metric_label TEXT NOT NULL, used_percent REAL NOT NULL, band TEXT NOT NULL, resets_at_ms INTEGER, emitted_at_ms INTEGER NOT NULL)")
                db.execSQL("INSERT INTO kv_state (k, v) VALUES ('alert_80', '0'), ('alert_95', '0')")
            }

            override fun onUpgrade(
                db: SQLiteDatabase,
                oldVersion: Int,
                newVersion: Int,
            ) = Unit
        }.use { it.writableDatabase }

        val loaded = CompanionSqliteStore(context, dbName = dbName).load()
        assertFalse(loaded.alertsEnabled)
    }

    @Test
    fun ptBrNotificationCopyIntentAndLockScreenPrivacy() {
        val resetInstant = Instant.parse("2026-12-01T15:00:00Z")
        val now = Instant.parse("2026-12-01T12:40:00Z")
        val zone = ZoneId.of("America/Sao_Paulo")

        val claudeNoReset =
            LocalAlertRecord(
                id = "id-1",
                accountId = "cl-2",
                provider = "claude",
                accountLabel = "Conta 2",
                metricId = "5h",
                metricLabel = "Janela de 5 h",
                window = AlertWindow.FIVE_HOURS,
                remainingPercent = 30.0,
                usedPercent = 70.0,
                band = AlertBand.REM_30,
                resetsAt = null,
                emittedAt = now,
            )
        val copyNoReset = CompanionNotificationHelper.formatNotificationCopy(claudeNoReset, now, zone)
        assertEquals("Claude · Conta 2: restam 30% da cota de 5 h", copyNoReset.summaryLine)
        assertFalse(copyNoReset.summaryLine.contains("renova"))

        val agWithReset =
            claudeNoReset.copy(
                accountId = "ag-1",
                provider = "antigravity",
                accountLabel = "Conta 1",
                metricId = "3p-weekly",
                metricLabel = "Claude Weekly",
                window = AlertWindow.WEEKLY,
                remainingPercent = 18.0,
                usedPercent = 82.0,
                band = AlertBand.REM_20,
                resetsAt = resetInstant,
            )
        val copyAg = CompanionNotificationHelper.formatNotificationCopy(agWithReset, now, zone)
        assertTrue(copyAg.summaryLine.startsWith("Antigravity · Conta 1: restam 18% da cota Claude (3P) semanal"))
        assertTrue(copyAg.summaryLine.contains("renova"))

        val intent = CompanionNotificationHelper.buildAccountDetailIntent(context, "cl-2")
        assertEquals("cl-2", intent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID))

        val notification = CompanionNotificationHelper.buildNotification(context, claudeNoReset, now, zone)
        assertEquals(NotificationCompat.VISIBILITY_PRIVATE, notification.visibility)
        assertNotNull(notification.publicVersion)
        assertEquals(NotificationCompat.VISIBILITY_PUBLIC, notification.publicVersion.visibility)
    }

    @Test
    fun transportSwitchBleToTailscalePreservesDedupAcrossRestart() =
        runBlocking {
            val store = CompanionSqliteStore(context)
            val hostId = "host-ble-ts"
            val now = Instant.parse("2026-12-01T12:41:00Z")
            val json =
                """
                {
                  "schemaVersion": 1,
                  "generatedAt": "2026-12-01T12:41:00Z",
                  "accounts": [
                    {
                      "accountId": "cl-2",
                      "provider": "claude",
                      "label": "Conta 2",
                      "limits": [
                        {
                          "metricId": "5h",
                          "kind": "session",
                          "label": "Janela de 5 h",
                          "usedPercent": 70,
                          "observedAt": "2026-12-01T12:40:00Z",
                          "resetsAt": "2026-12-01T15:00:00Z",
                          "windowId": "w-cl2-5h-1",
                          "status": "current"
                        }
                      ]
                    }
                  ]
                }
                """.trimIndent()

            val vault =
                object : SecretVault {
                    var tsToken: String? = "ts-token"
                    var bleToken: String? = "ble-token"

                    override fun saveToken(token: String) {
                        tsToken = token
                    }

                    override fun readToken(): String? = tsToken

                    override fun saveBluetoothToken(token: String) {
                        bleToken = token
                    }

                    override fun readBluetoothToken(): String? = bleToken

                    override fun clearBluetoothToken() {
                        bleToken = null
                    }

                    override fun clear() {
                        tsToken = null
                        bleToken = null
                    }
                }
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                hostId = hostId,
                bluetoothDeviceAddress = "11:22:33:44:55:66",
                bluetoothHostLabel = "Notebook",
                transportMode = TransportMode.AUTO,
                favorites = emptyList(),
            )

            val api =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ) = HttpResponseData(200, json)
                    },
                )
            val jsonBytes = json.toByteArray(Charsets.UTF_8)
            val sha256 =
                MessageDigest
                    .getInstance("SHA-256")
                    .digest(jsonBytes)
                    .joinToString("") { "%02x".format(it) }
            val singleFrame =
                ByteBuffer
                    .allocate(12 + jsonBytes.size)
                    .order(ByteOrder.LITTLE_ENDIAN)
                    .putInt(1)
                    .putShort(0)
                    .putShort(1)
                    .putInt(jsonBytes.size)
                    .put(jsonBytes)
                    .array()
            val bleClient =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            val manifest =
                                JSONObject()
                                    .put("ok", true)
                                    .put("op", "snapshot")
                                    .put("hostId", hostId)
                                    .put("version", 1)
                                    .put("totalBytes", jsonBytes.size)
                                    .put("chunkSize", jsonBytes.size)
                                    .put("totalChunks", 1)
                                    .put("sha256", sha256)
                                    .toString()
                                    .toByteArray(Charsets.UTF_8)
                            return BluetoothControlExchange(controlPayload = manifest, dataFrames = listOf(singleFrame))
                        }
                    },
                )

            val emitted = mutableListOf<LocalAlertRecord>()
            val repo1 =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = api,
                    fixtureReader = { "" },
                    bluetoothClient = bleClient,
                    clock = { now },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = { emitted.addAll(it) },
                    updateWidgets = {},
                )
            repo1.updateNotificationPermission(true)
            repo1.refreshNowForTest()
            assertEquals(ActiveChannel.BLUETOOTH, repo1.state.value.activeChannel)
            assertEquals(1, emitted.size)

            // Switch to Tailscale in a fresh repository instance (simulating restart + transport switch).
            val repo2 =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = CompanionSqliteStore(context),
                    vault = vault,
                    api = api,
                    fixtureReader = { "" },
                    bluetoothClient = bleClient,
                    clock = { now.plusSeconds(60) },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = { emitted.addAll(it) },
                    updateWidgets = {},
                )
            repo2.setTransportMode(TransportMode.TAILSCALE)
            repo2.refreshNowForTest()
            assertEquals(ActiveChannel.TAILSCALE, repo2.state.value.activeChannel)
            assertEquals("Transport switch + restart must not duplicate alert", 1, emitted.size)
        }

    @Test
    fun workManagerSkipsWhenMasterAlertsDisabled() =
        runBlocking {
            val store = CompanionSqliteStore(context)
            store.saveConfig(
                isPaired = true,
                demoMode = false,
                hostUrl = "https://pc.tailnet.ts.net",
                alertsEnabled = false,
                favorites = emptyList(),
                hostId = "host-wm",
            )
            val worker = TestListenableWorkerBuilder<CompanionRefreshWorker>(context).build()
            val result = worker.doWork()
            assertEquals(ListenableWorker.Result.success(), result)
            assertFalse(store.load().alertsEnabled)
        }

    @Test
    fun evaluateAndCommitSnapshotPrunesExpiredAndStaleNullResetWindowsWhileKeepingActive() {
        val dbName = "test_prune_expired_windows.db"
        context.deleteDatabase(dbName)
        val store = CompanionSqliteStore(context, dbName = dbName)
        val host = "host-prune"
        val now = Instant.parse("2026-12-20T12:00:00Z")

        store.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = "https://pc.tailnet.ts.net",
            favorites = emptyList(),
            hostId = host,
        )

        val expiredResetMs = now.minus(Duration.ofHours(25)).toEpochMilli()
        val graceResetMs = now.minus(Duration.ofHours(12)).toEpochMilli()
        val staleNullUpdatedMs = now.minus(Duration.ofDays(15)).toEpochMilli()
        val recentNullUpdatedMs = now.minus(Duration.ofDays(10)).toEpochMilli()

        val db = store.writableDatabase
        db.execSQL(
            """
            INSERT INTO alert_window_state
                (host, account_id, metric_id, window_id, last_level, last_observed_at_ms, resets_at_ms, updated_at_ms)
            VALUES
                (?, 'cl-1', '5h', 'w-expired', 20, ?, ?, ?),
                (?, 'cl-1', '5h', 'w-grace', 30, ?, ?, ?),
                (?, 'cl-1', 'weekly', 'w-null-stale', 20, NULL, NULL, ?),
                (?, 'cl-1', 'weekly', 'w-null-recent', 30, NULL, NULL, ?)
            """.trimIndent(),
            arrayOf<Any>(
                host,
                expiredResetMs,
                expiredResetMs,
                expiredResetMs,
                host,
                graceResetMs,
                graceResetMs,
                graceResetMs,
                host,
                staleNullUpdatedMs,
                host,
                recentNullUpdatedMs,
            ),
        )

        val activeSnapshot =
            SnapshotV1(
                schemaVersion = 1,
                generatedAt = now,
                accounts =
                    listOf(
                        AccountSnapshot(
                            accountId = "cl-1",
                            provider = "claude",
                            label = "Conta 1",
                            limits =
                                listOf(
                                    limit(
                                        metricId = "5h",
                                        kind = LimitKind.SESSION,
                                        label = "Janela de 5 h",
                                        usedPercent = 82.0,
                                        observedAt = now.minusSeconds(30),
                                        resetsAt = now.plus(Duration.ofHours(3)),
                                        windowId = "w-active",
                                    ),
                                ),
                        ),
                    ),
            )

        store.evaluateAndCommitSnapshot(
            host = host,
            incomingSnapshot = activeSnapshot,
            now = now,
            connectionOnline = true,
            notificationsPermissionGranted = true,
        )

        val remainingKeys = store.load().windowStates.keys
        assertFalse("Window past 24h reset grace period must be pruned", AlertWindowKey(host, "cl-1", "5h", "w-expired") in remainingKeys)
        assertFalse("Null-reset window older than 14 days must be pruned", AlertWindowKey(host, "cl-1", "weekly", "w-null-stale") in remainingKeys)
        assertTrue("Window within 24h reset grace period must be kept", AlertWindowKey(host, "cl-1", "5h", "w-grace") in remainingKeys)
        assertTrue("Null-reset window within 14 days must be kept", AlertWindowKey(host, "cl-1", "weekly", "w-null-recent") in remainingKeys)
        assertTrue("Active window must be kept", AlertWindowKey(host, "cl-1", "5h", "w-active") in remainingKeys)
        assertEquals(3, remainingKeys.size)
        store.close()
    }

    @Test
    fun lightweightLoadSkipsAlertTablesWhilePreservingWidgetFields() {
        val dbName = "test_lightweight_load.db"
        context.deleteDatabase(dbName)
        val store = CompanionSqliteStore(context, dbName = dbName)
        val host = "host-widget"
        val now = Instant.parse("2026-12-01T12:41:00Z")
        val favorites = listOf(FavoriteMetricRef("cl-1", "5h"))
        store.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = "https://pc.tailnet.ts.net",
            favorites = favorites,
            hostId = host,
        )
        store.evaluateAndCommitSnapshot(
            host = host,
            incomingSnapshot = fiveAccountFixture(cl1Used5h = 82.0, observedAt = Instant.parse("2026-12-01T12:40:00Z")),
            now = now,
            connectionOnline = true,
            notificationsPermissionGranted = true,
        )

        val full = store.load()
        assertTrue(full.windowStates.isNotEmpty())
        assertTrue(full.alertHistory.isNotEmpty())
        assertTrue(!full.lastSnapshotJson.isNullOrBlank())

        val withoutWindows = store.load(includeWindowStates = false)
        assertTrue(withoutWindows.windowStates.isEmpty())
        assertEquals(full.alertHistory, withoutWindows.alertHistory)
        assertEquals(true, withoutWindows.isPaired)
        assertEquals(false, withoutWindows.demoMode)
        assertEquals(full.lastSnapshotJson, withoutWindows.lastSnapshotJson)
        assertEquals(favorites, withoutWindows.favorites)

        val widgetOnly = store.load(includeWindowStates = false, includeAlertHistory = false)
        assertTrue(widgetOnly.windowStates.isEmpty())
        assertTrue(widgetOnly.alertHistory.isEmpty())
        assertEquals(true, widgetOnly.isPaired)
        assertEquals(false, widgetOnly.demoMode)
        assertEquals(full.lastSnapshotJson, widgetOnly.lastSnapshotJson)
        assertEquals(favorites, widgetOnly.favorites)
        assertEquals(host, widgetOnly.hostId)
        assertEquals("https://pc.tailnet.ts.net", widgetOnly.hostUrl)
        store.close()
    }

    @Test
    fun resetNotificationsDepletedToRestoredAndOptInToggleEvenWithBandsOff() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-reset-1"
        val t0 = Instant.parse("2026-12-01T12:00:00Z")
        val reset1 = Instant.parse("2026-12-01T15:00:00Z")

        // Opt-in defaults to false.
        val defaultPrefs = AlertPreferences()
        assertFalse(defaultPrefs.enableResetNotifications)

        // Reset notifications must work even when all low-usage bands are disabled.
        val resetOnlyPrefs =
            AlertPreferences(
                alertsEnabled = true,
                enable5hWindow = true,
                enableWeeklyWindow = true,
                enabledRemainingBands = emptySet(),
                enableResetNotifications = true,
                notificationsPermissionGranted = true,
            )

        fun snapshotOf(
            used: Double,
            observedAt: Instant,
            resetsAt: Instant = reset1,
            windowId: String = "w-5h-1",
        ) = SnapshotV1(
            schemaVersion = 1,
            generatedAt = observedAt.plusSeconds(5),
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "cl-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", used, observedAt, resetsAt, windowId),
                            ),
                    ),
                ),
        )

        // First-ever reading must never emit a reset alert.
        assertTrue(evaluator.evaluate(host, snapshotOf(0.0, t0), resetOnlyPrefs, t0.plusSeconds(10), true).isEmpty())

        // Exhaust quota (100% used -> 0% remaining) -> no reset alert.
        assertTrue(evaluator.evaluate(host, snapshotOf(100.0, t0.plusSeconds(60)), resetOnlyPrefs, t0.plusSeconds(65), true).isEmpty())

        // Restore quota (0% used -> 100% remaining) with same windowId/resetsAt -> emits reset alert.
        val restored = evaluator.evaluate(host, snapshotOf(0.0, t0.plusSeconds(120)), resetOnlyPrefs, t0.plusSeconds(125), true)
        assertEquals(1, restored.size)
        assertTrue(restored.single().isReset)
        assertEquals(null, restored.single().band)
        assertEquals(100.0, restored.single().remainingPercent, 0.001)

        // Repeated poll in same window deduplicates.
        assertTrue(evaluator.evaluate(host, snapshotOf(0.0, t0.plusSeconds(180)), resetOnlyPrefs, t0.plusSeconds(185), true).isEmpty())

        // Disabled toggle suppresses reset alerts (even though defaultPrefs still emits low-usage alerts on depletion).
        val depletionAlerts = evaluator.evaluate(host, snapshotOf(100.0, t0.plusSeconds(240)), defaultPrefs, t0.plusSeconds(245), true)
        assertTrue(depletionAlerts.none { it.isReset })
        assertTrue(evaluator.evaluate(host, snapshotOf(0.0, t0.plusSeconds(300)), defaultPrefs, t0.plusSeconds(305), true).isEmpty())
    }

    @Test
    fun resetNotificationsWindowShiftJitterSuppressionAndStaleRejection() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-reset-shift"
        val prefs =
            AlertPreferences(
                enabledRemainingBands = emptySet(),
                enableResetNotifications = true,
            )
        val t0 = Instant.parse("2026-12-01T12:00:00Z")
        val reset1 = Instant.parse("2026-12-01T15:00:00Z")

        fun snap(
            used: Double,
            observedAt: Instant,
            resetsAt: Instant,
            windowId: String = "w-1",
            status: LimitStatus = LimitStatus.CURRENT,
        ) = SnapshotV1(
            schemaVersion = 1,
            generatedAt = observedAt.plusSeconds(5),
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "cl-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", used, observedAt, resetsAt, windowId, status),
                            ),
                    ),
                ),
        )

        // Initial used state (60% used -> 40% remaining).
        assertTrue(evaluator.evaluate(host, snap(60.0, t0, reset1), prefs, t0.plusSeconds(10), true).isEmpty())

        // Jitter <= 5 minutes with higher remaining quota must remain suppressed.
        assertTrue(
            evaluator
                .evaluate(host, snap(20.0, t0.plusSeconds(60), reset1.plusSeconds(180)), prefs, t0.plusSeconds(65), true)
                .isEmpty(),
        )

        // Stale or offline or out-of-order reset reading must remain suppressed.
        assertTrue(
            evaluator
                .evaluate(host, snap(0.0, t0.plusSeconds(120), reset1.plusSeconds(5 * 3600), windowId = "w-2"), prefs, t0.plusSeconds(125), connectionOnline = false)
                .isEmpty(),
        )
        assertTrue(
            evaluator
                .evaluate(host, snap(0.0, t0.minusSeconds(10), reset1.plusSeconds(5 * 3600), windowId = "w-2"), prefs, t0.plusSeconds(130), connectionOnline = true)
                .isEmpty(),
        )
        assertTrue(
            evaluator
                .evaluate(host, snap(0.0, t0.minusSeconds(3600), reset1.plusSeconds(5 * 3600), windowId = "w-2"), prefs, t0.plusSeconds(135), connectionOnline = true)
                .isEmpty(),
        )

        // Confirmed resetsAt shift (>5 minutes) on same windowId with higher remaining quota emits once.
        val shiftReset = reset1.plusSeconds(5 * 3600)
        val emitted = evaluator.evaluate(host, snap(0.0, t0.plusSeconds(180), shiftReset), prefs, t0.plusSeconds(185), true)
        assertEquals(1, emitted.size)
        assertTrue(emitted.single().isReset)

        // Subsequent poll deduplicates.
        assertTrue(evaluator.evaluate(host, snap(0.0, t0.plusSeconds(240), shiftReset), prefs, t0.plusSeconds(245), true).isEmpty())
    }

    @Test
    fun resetNotificationsWindowIdRolloverPersistsAndDeduplicatesAcrossRestart() {
        val dbName = "test_reset_rollover_restart.db"
        context.deleteDatabase(dbName)
        val host = "host-rollover"
        val t0 = Instant.parse("2026-12-01T12:00:00Z")
        val reset1 = Instant.parse("2026-12-01T15:00:00Z")
        val reset2 = Instant.parse("2026-12-01T20:00:00Z")

        val store1 = CompanionSqliteStore(context, dbName = dbName)
        store1.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = "https://pc.tailnet.ts.net",
            hostId = host,
            enabledRemainingBands = emptySet(),
            enableResetNotifications = true,
            favorites = emptyList(),
        )

        fun snap(
            used: Double,
            observedAt: Instant,
            resetsAt: Instant,
            windowId: String,
        ) = SnapshotV1(
            schemaVersion = 1,
            generatedAt = observedAt.plusSeconds(5),
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "cl-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", used, observedAt, resetsAt, windowId),
                            ),
                    ),
                ),
        )

        // Record used window w-1 (70% used -> 30% remaining).
        val first =
            store1.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = snap(70.0, t0, reset1, "w-1"),
                now = t0.plusSeconds(10),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertTrue(first.newAlerts.isEmpty())
        store1.close()

        // Restart store and rollover to w-2 with 0% used (100% remaining) -> detects prior w-1 and emits reset alert.
        val store2 = CompanionSqliteStore(context, dbName = dbName)
        assertTrue(store2.load().enableResetNotifications)
        val rollover =
            store2.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = snap(0.0, t0.plusSeconds(120), reset2, "w-2"),
                now = t0.plusSeconds(125),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertEquals(1, rollover.newAlerts.size)
        assertTrue(rollover.newAlerts.single().isReset)
        assertEquals(1, rollover.alertHistory.size)
        assertTrue(rollover.alertHistory.single().isReset)
        store2.close()

        // Restart store again and poll w-2 -> deduplicates.
        val store3 = CompanionSqliteStore(context, dbName = dbName)
        val repeat =
            store3.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = snap(0.0, t0.plusSeconds(240), reset2, "w-2"),
                now = t0.plusSeconds(245),
                connectionOnline = true,
                notificationsPermissionGranted = true,
            )
        assertTrue("Repeated poll of w-2 after restart must deduplicate", repeat.newAlerts.isEmpty())
        assertEquals(1, store3.load().alertHistory.size)
        assertTrue(
            store3
                .load()
                .alertHistory
                .single()
                .isReset,
        )
        store3.close()
    }

    @Test
    fun sqliteMigratesV2ToV3WithResetNotificationsDefaultFalse() {
        val dbName = "test_migration_v2_to_v3.db"
        context.deleteDatabase(dbName)

        object : SQLiteOpenHelper(context, dbName, null, 2) {
            override fun onCreate(db: SQLiteDatabase) {
                db.execSQL("CREATE TABLE kv_state (k TEXT PRIMARY KEY, v TEXT NOT NULL)")
                db.execSQL(
                    """
                    CREATE TABLE alert_window_state (
                        host TEXT NOT NULL,
                        account_id TEXT NOT NULL,
                        metric_id TEXT NOT NULL,
                        window_id TEXT NOT NULL,
                        last_level INTEGER NOT NULL,
                        last_observed_at_ms INTEGER,
                        resets_at_ms INTEGER,
                        updated_at_ms INTEGER NOT NULL,
                        PRIMARY KEY (host, account_id, metric_id, window_id)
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
                        window_type TEXT NOT NULL DEFAULT '5h',
                        remaining_percent REAL NOT NULL DEFAULT 0,
                        used_percent REAL NOT NULL,
                        band TEXT NOT NULL,
                        resets_at_ms INTEGER,
                        emitted_at_ms INTEGER NOT NULL
                    )
                    """.trimIndent(),
                )
                db.execSQL("INSERT INTO kv_state (k, v) VALUES ('is_paired', '1'), ('host_id', 'host-v2'), ('alerts_enabled', '1')")
                db.execSQL("INSERT INTO alert_window_state VALUES ('host-v2', 'cl-1', '5h', 'w-1', 20, 1764592800000, 1764603600000, 1764592800000)")
            }

            override fun onUpgrade(
                db: SQLiteDatabase,
                oldVersion: Int,
                newVersion: Int,
            ) = Unit
        }.use { it.writableDatabase }

        val store = CompanionSqliteStore(context, dbName = dbName)
        val loaded = store.load()
        assertTrue(loaded.alertsEnabled)
        assertFalse("Upgraded v2 database must default enableResetNotifications to false", loaded.enableResetNotifications)
        val state = loaded.windowStates[AlertWindowKey("host-v2", "cl-1", "5h", "w-1")]
        assertNotNull(state)
        assertEquals(20, state?.lastLevel)
        assertEquals(null, state?.lastRemainingPercent)
        store.close()
    }

    @Test
    fun evaluateAndCommitSnapshotSkipsAlertHistoryReadWhenRequestedWhilePersistingAlerts() {
        val dbName = "test_commit_without_history.db"
        context.deleteDatabase(dbName)
        val store = CompanionSqliteStore(context, dbName = dbName)
        val host = "host-bg-commit"
        val now = Instant.parse("2026-12-01T12:41:00Z")

        store.saveConfig(
            isPaired = true,
            demoMode = false,
            hostUrl = "https://pc.tailnet.ts.net",
            favorites = emptyList(),
            hostId = host,
        )

        val commit =
            store.evaluateAndCommitSnapshot(
                host = host,
                incomingSnapshot = fiveAccountFixture(cl1Used5h = 82.0, observedAt = Instant.parse("2026-12-01T12:40:00Z")),
                now = now,
                connectionOnline = true,
                notificationsPermissionGranted = true,
                includeAlertHistory = false,
            )

        assertEquals(1, commit.newAlerts.size)
        assertEquals(AlertBand.REM_20, commit.newAlerts.single().band)
        assertTrue("includeAlertHistory = false must skip alert_history read", commit.alertHistory.isEmpty())

        // Persisted alert_history still contains the emitted alert for foreground reads.
        val loadedHistory = store.load().alertHistory
        assertEquals(1, loadedHistory.size)
        assertEquals(commit.newAlerts.single().id, loadedHistory.single().id)
        store.close()
    }

    @Test
    fun resetNotificationCopyAndDefaultPriority() {
        val now = Instant.parse("2026-12-01T15:00:00Z")
        val nextReset = Instant.parse("2026-12-01T20:00:00Z")
        val zone = ZoneId.of("America/Sao_Paulo")

        val resetRecord =
            LocalAlertRecord(
                id = "id-reset-1",
                accountId = "cl-1",
                provider = "claude",
                accountLabel = "Conta 1",
                metricId = "5h",
                metricLabel = "Janela de 5 h",
                window = AlertWindow.FIVE_HOURS,
                remainingPercent = 100.0,
                usedPercent = 0.0,
                band = null,
                resetsAt = nextReset,
                emittedAt = now,
                isReset = true,
            )
        val copy = CompanionNotificationHelper.formatNotificationCopy(resetRecord, now, zone)
        assertEquals("Claude · Conta 1", copy.title)
        assertTrue(copy.body.startsWith("Reinício da cota de 5 h · restam 100%"))
        assertTrue(copy.summaryLine.startsWith("Claude · Conta 1: reinício da cota de 5 h · restam 100%"))

        val notification = CompanionNotificationHelper.buildNotification(context, resetRecord, now, zone)
        @Suppress("DEPRECATION")
        assertEquals(NotificationCompat.PRIORITY_DEFAULT, notification.priority)
        assertEquals(NotificationCompat.VISIBILITY_PRIVATE, notification.visibility)
    }

    @Test
    fun sqliteStorePersistsEvictsAndWipesLastLanHostAddress() {
        val dbName = "test_lan_host_address.db"
        context.deleteDatabase(dbName)
        val store = CompanionSqliteStore(context, dbName = dbName)

        assertEquals(null, store.loadLastLanHostAddress("host-a"))
        store.saveLastLanHostAddress("host-a", "192.168.18.10")
        assertEquals("192.168.18.10", store.loadLastLanHostAddress("host-a"))
        assertEquals(null, store.loadLastLanHostAddress("host-b"))

        store.saveLastLanHostAddress("host-a", "192.168.18.25")
        assertEquals("192.168.18.25", store.loadLastLanHostAddress("host-a"))

        store.saveLastLanHostAddress("host-a", null)
        assertEquals(null, store.loadLastLanHostAddress("host-a"))

        store.saveLastLanHostAddress("host-a", "192.168.18.30")
        store.wipeAll()
        assertEquals(null, store.loadLastLanHostAddress("host-a"))
        store.close()
    }

    @Test
    fun resetNotificationsEmitWhenRemainingAlertsDisabledAndSuppressWhenBothDisabled() {
        val evaluator = StatefulAlertEvaluator()
        val host = "host-reset-decoupled"
        val t0 = Instant.parse("2026-12-01T12:00:00Z")
        val reset1 = Instant.parse("2026-12-01T15:00:00Z")

        val resetOnlyMasterOffPrefs =
            AlertPreferences(
                alertsEnabled = false,
                enable5hWindow = true,
                enableWeeklyWindow = true,
                enabledRemainingBands = AlertBand.entries.toSet(),
                enableResetNotifications = true,
                notificationsPermissionGranted = true,
            )
        val bothOffPrefs = resetOnlyMasterOffPrefs.copy(enableResetNotifications = false)

        fun snapshotOf(
            used: Double,
            observedAt: Instant,
            windowId: String = "w-5h-decoupled",
        ) = SnapshotV1(
            schemaVersion = 1,
            generatedAt = observedAt.plusSeconds(5),
            accounts =
                listOf(
                    AccountSnapshot(
                        accountId = "cl-1",
                        provider = "claude",
                        label = "Conta 1",
                        limits =
                            listOf(
                                limit("5h", LimitKind.SESSION, "Janela de 5 h", used, observedAt, reset1, windowId),
                            ),
                    ),
                ),
        )

        // Baseline reading -> no alert.
        assertTrue(evaluator.evaluate(host, snapshotOf(10.0, t0), resetOnlyMasterOffPrefs, t0.plusSeconds(10), true).isEmpty())

        // Exhaust quota (100% used) with alertsEnabled=false -> threshold band alerts MUST be suppressed.
        assertTrue(
            "Threshold alerts must be suppressed when alertsEnabled=false",
            evaluator.evaluate(host, snapshotOf(100.0, t0.plusSeconds(60)), resetOnlyMasterOffPrefs, t0.plusSeconds(65), true).isEmpty(),
        )

        // Restore quota (0% used) with enableResetNotifications=true -> reset alert MUST still emit.
        val restored = evaluator.evaluate(host, snapshotOf(0.0, t0.plusSeconds(120)), resetOnlyMasterOffPrefs, t0.plusSeconds(125), true)
        assertEquals(1, restored.size)
        assertTrue(restored.single().isReset)
        assertEquals(null, restored.single().band)

        // With both alertsEnabled=false and enableResetNotifications=false -> both threshold and reset are suppressed.
        val evaluator2 = StatefulAlertEvaluator()
        assertTrue(evaluator2.evaluate(host, snapshotOf(10.0, t0), bothOffPrefs, t0.plusSeconds(10), true).isEmpty())
        assertTrue(evaluator2.evaluate(host, snapshotOf(100.0, t0.plusSeconds(60)), bothOffPrefs, t0.plusSeconds(65), true).isEmpty())
        assertTrue(evaluator2.evaluate(host, snapshotOf(0.0, t0.plusSeconds(120)), bothOffPrefs, t0.plusSeconds(125), true).isEmpty())
    }

    private class StatefulAlertEvaluator {
        private val states = LinkedHashMap<com.openusage.companion.data.AlertWindowKey, com.openusage.companion.data.AlertWindowState>()

        fun evaluate(
            host: String,
            snapshot: SnapshotV1,
            prefs: AlertPreferences,
            now: Instant,
            connectionOnline: Boolean,
            ttl: Duration? = snapshot.effectiveTtl(),
        ): List<com.openusage.companion.data.LocalAlertRecord> {
            val result =
                AlertEvaluator.evaluatePure(
                    host = host,
                    snapshot = snapshot,
                    prefs = prefs,
                    now = now,
                    connectionOnline = connectionOnline,
                    ttl = ttl,
                    existingStates = states,
                )
            states.putAll(result.updatedStates)
            return result.emitted
        }
    }
}
