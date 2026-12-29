package com.openusage.companion

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class ContractAndRepositoryTest {
    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    private fun readBundledAsset(path: String): String =
        context.assets
            .open(path)
            .bufferedReader(Charsets.UTF_8)
            .use { it.readText() }

    @Test
    fun bundledFixturesMatchContractAndInvalidFixtureIsRejected() {
        val validResult = SnapshotParser.parse(readBundledAsset("fixtures/snapshot-valid.json"))
        assertTrue(validResult is SnapshotParseResult.Success)
        val valid = (validResult as SnapshotParseResult.Success).snapshot
        assertEquals(6, valid.accounts.size)

        val groups = valid.groupedByProvider()
        assertEquals(listOf("codex", "claude", "antigravity"), groups.map { it.provider })
        assertEquals(listOf(1, 2, 3), groups.map { it.accounts.size })

        val staleResult = SnapshotParser.parse(readBundledAsset("fixtures/snapshot-stale.json"))
        assertTrue(staleResult is SnapshotParseResult.Success)

        val emptyResult = SnapshotParser.parse(readBundledAsset("fixtures/snapshot-empty.json"))
        assertTrue(emptyResult is SnapshotParseResult.Success)
        assertTrue((emptyResult as SnapshotParseResult.Success).snapshot.accounts.isEmpty())

        val invalidRaw =
            checkNotNull(
                javaClass.classLoader?.getResourceAsStream("fixtures/snapshot-invalid.json"),
            ).bufferedReader(Charsets.UTF_8).use { it.readText() }
        val invalidResult = SnapshotParser.parse(invalidRaw)
        assertTrue(invalidResult is SnapshotParseResult.Invalid)
    }

    @Test
    fun invalidOrFutureSchemaPreservesCachedSnapshotWithoutEmittingAlerts() {
        val repo = SimulatedCompanionRepository.fromContext(context)
        val initialAccounts =
            repo.state.value.snapshot
                ?.accounts
                ?.size
        assertEquals(6, initialAccounts)

        val invalidRaw =
            checkNotNull(
                javaClass.classLoader?.getResourceAsStream("fixtures/snapshot-invalid.json"),
            ).bufferedReader(Charsets.UTF_8).use { it.readText() }
        repo.applySnapshotJson(invalidRaw)
        assertEquals(
            6,
            repo.state.value.snapshot
                ?.accounts
                ?.size,
        )
        assertNotNull(repo.state.value.schemaWarning)

        val futureVersionJson = """{"schemaVersion":2,"generatedAt":"2026-12-01T12:45:00Z","accounts":[]}"""
        repo.applySnapshotJson(futureVersionJson)
        assertEquals(
            6,
            repo.state.value.snapshot
                ?.accounts
                ?.size,
        )
        assertTrue(
            repo.state.value.schemaWarning
                .orEmpty()
                .contains("v2"),
        )
    }

    @Test
    fun alertDeduplicationFollowsRemainingBandsAndWindowRules() {
        val windowStates =
            LinkedHashMap<com.openusage.companion.data.AlertWindowKey, com.openusage.companion.data.AlertWindowState>()

        fun evaluate(
            host: String,
            snapshot: com.openusage.companion.model.SnapshotV1,
            prefs: AlertPreferences,
            now: Instant,
            connectionOnline: Boolean,
        ) = AlertEvaluator
            .evaluatePure(
                host = host,
                snapshot = snapshot,
                prefs = prefs,
                now = now,
                connectionOnline = connectionOnline,
                existingStates = windowStates,
            ).also { windowStates.putAll(it.updatedStates) }
            .emitted
        val host = "https://pc.tailnet.ts.net"
        val prefs = AlertPreferences(notificationsPermissionGranted = true)
        val now = Instant.parse("2026-12-01T12:41:00Z")

        fun snapshotWithPercent(
            percent: Int,
            windowId: String? = "w-1",
            status: String = "current",
            observedAt: String = "2026-12-01T12:40:00Z",
        ) = (
            SnapshotParser.parse(
                """
                {
                  "schemaVersion": 1,
                  "generatedAt": "2026-12-01T12:41:00Z",
                  "accounts": [
                    {
                      "accountId": "acc-1",
                      "provider": "claude",
                      "label": "Conta 1",
                      "limits": [
                        {
                          "metricId": "5h",
                          "kind": "session",
                          "label": "Janela de 5 h",
                          "usedPercent": $percent,
                          "observedAt": "$observedAt",
                          "resetsAt": "2026-12-01T14:40:00Z",
                          "windowId": ${if (windowId == null) "null" else "\"$windowId\""},
                          "status": "$status"
                        }
                      ]
                    }
                  ]
                }
                """.trimIndent(),
            ) as SnapshotParseResult.Success
        ).snapshot

        assertTrue(evaluate(host, snapshotWithPercent(49), prefs, now, connectionOnline = true).isEmpty())

        // 84% used = 16% remaining -> emits REM_20 once.
        val hit84 =
            evaluate(
                host,
                snapshotWithPercent(84, observedAt = "2026-12-01T12:40:10Z"),
                prefs,
                now,
                connectionOnline = true,
            )
        assertEquals(1, hit84.size)
        assertEquals(AlertBand.REM_20, hit84.single().band)

        // 84 -> 86 (14% remaining) in same window does not emit duplicate 20% alert.
        assertTrue(
            evaluate(
                host,
                snapshotWithPercent(86, observedAt = "2026-12-01T12:40:20Z"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )

        // 86 -> 91 (9% remaining) emits 10% alert once.
        val hit91 =
            evaluate(
                host,
                snapshotWithPercent(91, observedAt = "2026-12-01T12:40:30Z"),
                prefs,
                now,
                connectionOnline = true,
            )
        assertEquals(1, hit91.size)
        assertEquals(AlertBand.REM_10, hit91.single().band)
        assertTrue(
            evaluate(
                host,
                snapshotWithPercent(98, observedAt = "2026-12-01T12:40:40Z"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )

        // Stale or null windowId never emits alerts.
        assertTrue(
            evaluate(
                host,
                snapshotWithPercent(97, windowId = "w-stale", status = "stale"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )
        assertTrue(
            evaluate(
                host,
                snapshotWithPercent(97, windowId = null, status = "current"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )

        // First verifiable reading already at 97% used (3% remaining) in a new window emits ONLY 10% (not 50/40/30/20/10).
        val jumpTo97 =
            evaluate(
                host,
                snapshotWithPercent(97, windowId = "w-2"),
                prefs,
                now,
                connectionOnline = true,
            )
        assertEquals(1, jumpTo97.size)
        assertEquals(AlertBand.REM_10, jumpTo97.single().band)
        // Subsequent reading at 92% used (8% remaining) in w-2 must not emit because REM_10 is already covered.
        assertTrue(
            evaluate(
                host,
                snapshotWithPercent(92, windowId = "w-2", observedAt = "2026-12-01T12:40:50Z"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )
    }

    @Test
    fun pairingAndFavoritesEnforceConstraints() {
        val repo = SimulatedCompanionRepository.fromContext(context)
        assertFalse(repo.pairWithHost("http://insecure.local", "123456"))
        assertNotNull(repo.state.value.pairingError)
        assertFalse(repo.pairWithHost("https://user:secret@pc.ts.net", "123456"))

        assertTrue(repo.pairWithHost("https://desktop.minha-rede.ts.net", "938471"))
        assertNull(repo.state.value.pairingError)
        assertEquals("https://desktop.minha-rede.ts.net", repo.state.value.hostUrl)

        assertEquals(3, repo.state.value.favorites.size)
        val extra = FavoriteMetricRef("test-cl-2", "5h")
        // Adding without replaceIndex when full keeps size at 3.
        repo.addOrReplaceFavorite(extra)
        assertEquals(3, repo.state.value.favorites.size)
        assertFalse(
            repo.state.value.favorites
                .contains(extra),
        )

        // Replacing slot 1 swaps that exact position.
        repo.addOrReplaceFavorite(extra, replaceIndex = 1)
        assertEquals(extra, repo.state.value.favorites[1])

        // Reordering moves item explicitly.
        repo.moveFavorite(fromIndex = 1, toIndex = 0)
        assertEquals(extra, repo.state.value.favorites[0])

        // Disconnect wipes local snapshot, favorites, and alerts.
        repo.disconnectAndClearLocalData()
        assertFalse(repo.state.value.isPaired)
        assertNull(repo.state.value.snapshot)
        assertTrue(
            repo.state.value.favorites
                .isEmpty(),
        )

        repo.selectScenario(SimulationScenario.OFFLINE_STALE)
        assertFalse(repo.state.value.connectionOnline)
    }

    @Test
    fun serializeRoundTripsStrictV1WithCurrentStaleAndUnavailableLimits() {
        val original =
            SnapshotV1(
                schemaVersion = 1,
                generatedAt = Instant.parse("2026-12-01T12:41:00Z"),
                accounts =
                    listOf(
                        AccountSnapshot(
                            accountId = "acc-1",
                            provider = "claude",
                            label = "Conta Principal",
                            limits =
                                listOf(
                                    LimitSnapshot(
                                        metricId = "5h",
                                        kind = LimitKind.SESSION,
                                        label = "Janela de 5 h",
                                        usedPercent = 72.5,
                                        observedAt = Instant.parse("2026-12-01T12:40:00Z"),
                                        resetsAt = Instant.parse("2026-12-01T17:40:00Z"),
                                        windowId = "win-5h-1",
                                        status = LimitStatus.CURRENT,
                                    ),
                                    LimitSnapshot(
                                        metricId = "weekly",
                                        kind = LimitKind.WEEKLY,
                                        label = "Semanal",
                                        usedPercent = 40.0,
                                        observedAt = Instant.parse("2026-12-01T12:00:00Z"),
                                        resetsAt = null,
                                        windowId = null,
                                        status = LimitStatus.STALE,
                                    ),
                                    LimitSnapshot(
                                        metricId = "extra",
                                        kind = LimitKind.OTHER,
                                        label = "Extra",
                                        usedPercent = null,
                                        observedAt = null,
                                        resetsAt = null,
                                        windowId = null,
                                        status = LimitStatus.UNAVAILABLE,
                                    ),
                                ),
                        ),
                    ),
            )

        val serialized = SnapshotParser.serialize(original)
        val parsed = SnapshotParser.parse(serialized, strictFields = true)
        assertTrue("Serialized snapshot must parse strictly: $parsed", parsed is SnapshotParseResult.Success)
        assertEquals(original, (parsed as SnapshotParseResult.Success).snapshot)
    }
}
