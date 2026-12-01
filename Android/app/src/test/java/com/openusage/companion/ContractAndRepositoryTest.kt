package com.openusage.companion

import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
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
        context.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() }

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

        val invalidRaw = checkNotNull(
            javaClass.classLoader?.getResourceAsStream("fixtures/snapshot-invalid.json"),
        ).bufferedReader(Charsets.UTF_8).use { it.readText() }
        val invalidResult = SnapshotParser.parse(invalidRaw)
        assertTrue(invalidResult is SnapshotParseResult.Invalid)
    }

    @Test
    fun invalidOrFutureSchemaPreservesCachedSnapshotWithoutEmittingAlerts() {
        val repo = SimulatedCompanionRepository.fromContext(context)
        val initialAccounts = repo.state.value.snapshot?.accounts?.size
        assertEquals(6, initialAccounts)

        val invalidRaw = checkNotNull(
            javaClass.classLoader?.getResourceAsStream("fixtures/snapshot-invalid.json"),
        ).bufferedReader(Charsets.UTF_8).use { it.readText() }
        repo.applySnapshotJson(invalidRaw)
        assertEquals(6, repo.state.value.snapshot?.accounts?.size)
        assertNotNull(repo.state.value.schemaWarning)

        val futureVersionJson = """{"schemaVersion":2,"generatedAt":"2026-12-01T12:45:00Z","accounts":[]}"""
        repo.applySnapshotJson(futureVersionJson)
        assertEquals(6, repo.state.value.snapshot?.accounts?.size)
        assertTrue(repo.state.value.schemaWarning.orEmpty().contains("v2"))
    }

    @Test
    fun alertDeduplicationFollows79To84To86To96AndWindowRules() {
        val evaluator = AlertEvaluator()
        val host = "https://pc.tailnet.ts.net"
        val prefs = AlertPreferences(enable80 = true, enable95 = true, notificationsPermissionGranted = true)
        val now = Instant.parse("2026-12-01T12:41:00Z")

        fun snapshotWithPercent(
            percent: Int,
            windowId: String? = "w-1",
            status: String = "current",
        ) = (SnapshotParser.parse(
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
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": "2026-12-01T14:40:00Z",
                      "windowId": ${if (windowId == null) "null" else "\"$windowId\""},
                      "status": "$status"
                    }
                  ]
                }
              ]
            }
            """.trimIndent(),
        ) as SnapshotParseResult.Success).snapshot

        assertTrue(evaluator.evaluate(host, snapshotWithPercent(79), prefs, now, connectionOnline = true).isEmpty())

        val hit84 = evaluator.evaluate(host, snapshotWithPercent(84), prefs, now, connectionOnline = true)
        assertEquals(1, hit84.size)
        assertEquals(AlertBand.WARN_80, hit84.single().band)

        // 84 -> 86 in same window does not emit duplicate 80% alert.
        assertTrue(evaluator.evaluate(host, snapshotWithPercent(86), prefs, now, connectionOnline = true).isEmpty())

        // 86 -> 96 emits 95% alert once.
        val hit96 = evaluator.evaluate(host, snapshotWithPercent(96), prefs, now, connectionOnline = true)
        assertEquals(1, hit96.size)
        assertEquals(AlertBand.CRIT_95, hit96.single().band)
        assertTrue(evaluator.evaluate(host, snapshotWithPercent(98), prefs, now, connectionOnline = true).isEmpty())

        // Stale or null windowId never emits alerts.
        assertTrue(
            evaluator.evaluate(
                host,
                snapshotWithPercent(97, windowId = "w-stale", status = "stale"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )
        assertTrue(
            evaluator.evaluate(
                host,
                snapshotWithPercent(97, windowId = null, status = "current"),
                prefs,
                now,
                connectionOnline = true,
            ).isEmpty(),
        )

        // First verifiable reading already >= 95 in a new window emits ONLY 95% (not 80% + 95%).
        val jumpTo97 = evaluator.evaluate(
            host,
            snapshotWithPercent(97, windowId = "w-2"),
            prefs,
            now,
            connectionOnline = true,
        )
        assertEquals(1, jumpTo97.size)
        assertEquals(AlertBand.CRIT_95, jumpTo97.single().band)
        // Subsequent oscillation to 85% in w-2 must not emit 80% because 80% was marked covered.
        assertTrue(
            evaluator.evaluate(
                host,
                snapshotWithPercent(85, windowId = "w-2"),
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
        assertFalse(repo.state.value.favorites.contains(extra))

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
        assertTrue(repo.state.value.favorites.isEmpty())

        repo.selectScenario(SimulationScenario.OFFLINE_STALE)
        assertFalse(repo.state.value.connectionOnline)
    }
}
