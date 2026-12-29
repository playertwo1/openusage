package com.openusage.companion

import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.preventTemporalRetraction
import com.openusage.companion.model.DEFAULT_SNAPSHOT_TTL
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.MAX_SNAPSHOT_TTL_SECONDS
import com.openusage.companion.model.SnapshotFreshnessTtl
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.widget.CompanionWidgetStateMapper
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Duration
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class SnapshotFreshnessTtlTest {
    private fun buildSnapshotJson(
        ttlProperty: String? = null,
        observedAt: String = "2026-12-01T12:15:00Z",
        usedPercent: Double = 85.0,
        status: String = "current",
    ): String {
        val ttlLine = if (ttlProperty != null) "\"staleTtlSeconds\": $ttlProperty," else ""
        return """
            {
              "schemaVersion": 1,
              "generatedAt": "2026-12-01T12:40:00Z",
              $ttlLine
              "accounts": [
                {
                  "accountId": "acc-1",
                  "provider": "claude",
                  "label": "Conta 1",
                  "limits": [
                    {
                      "metricId": "session",
                      "kind": "session",
                      "label": "Session",
                      "usedPercent": $usedPercent,
                      "observedAt": "$observedAt",
                      "resetsAt": "2026-12-01T16:00:00Z",
                      "windowId": "session:20261201T1600Z",
                      "status": "$status"
                    }
                  ]
                }
              ]
            }
            """.trimIndent()
    }

    @Test
    fun parserAcceptsNumericNullAndOmittedTtlAndClampsExcessiveValues() {
        val numeric = SnapshotParser.parse(buildSnapshotJson(ttlProperty = "2100"))
        assertTrue(numeric is SnapshotParseResult.Success)
        val numericSnap = (numeric as SnapshotParseResult.Success).snapshot
        assertEquals(SnapshotFreshnessTtl.Fixed(Duration.ofSeconds(2100)), numericSnap.freshnessTtl)
        assertEquals(Duration.ofMinutes(35), numericSnap.effectiveTtl())

        val manual = SnapshotParser.parse(buildSnapshotJson(ttlProperty = "null"))
        assertTrue(manual is SnapshotParseResult.Success)
        val manualSnap = (manual as SnapshotParseResult.Success).snapshot
        assertEquals(SnapshotFreshnessTtl.Unlimited, manualSnap.freshnessTtl)
        assertNull(manualSnap.effectiveTtl())

        val omitted = SnapshotParser.parse(buildSnapshotJson(ttlProperty = null))
        assertTrue(omitted is SnapshotParseResult.Success)
        val omittedSnap = (omitted as SnapshotParseResult.Success).snapshot
        assertEquals(SnapshotFreshnessTtl.Default, omittedSnap.freshnessTtl)
        assertEquals(DEFAULT_SNAPSHOT_TTL, omittedSnap.effectiveTtl())

        val huge = SnapshotParser.parse(buildSnapshotJson(ttlProperty = "999999999"))
        assertTrue(huge is SnapshotParseResult.Success)
        val hugeSnap = (huge as SnapshotParseResult.Success).snapshot
        assertEquals(Duration.ofSeconds(MAX_SNAPSHOT_TTL_SECONDS), hugeSnap.effectiveTtl())
    }

    @Test
    fun parserRejectsNegativeZeroAndMalformedTtlValues() {
        for (bad in listOf("0", "-1", "-60", "1200.5", "\"2100\"", "true", "false", "{}", "[]")) {
            val result = SnapshotParser.parse(buildSnapshotJson(ttlProperty = bad))
            assertTrue("Expected Invalid for staleTtlSeconds=$bad", result is SnapshotParseResult.Invalid)
        }
    }

    @Test
    fun serializationAndTemporalRetractionPreserveFreshnessTtl() {
        val thirtyMin =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = "2100"),
                ) as SnapshotParseResult.Success
            ).snapshot
        val reparsedThirty =
            (
                SnapshotParser.parse(
                    SnapshotParser.serialize(thirtyMin),
                ) as SnapshotParseResult.Success
            ).snapshot
        assertEquals(thirtyMin, reparsedThirty)

        val manual =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = "null"),
                ) as SnapshotParseResult.Success
            ).snapshot
        val reparsedManual =
            (
                SnapshotParser.parse(
                    SnapshotParser.serialize(manual),
                ) as SnapshotParseResult.Success
            ).snapshot
        assertEquals(manual, reparsedManual)
        assertNull(reparsedManual.effectiveTtl())

        val omitted =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = null),
                ) as SnapshotParseResult.Success
            ).snapshot
        val serializedOmitted = SnapshotParser.serialize(omitted)
        assertFalse(serializedOmitted.contains("staleTtlSeconds"))
        assertEquals(omitted, (SnapshotParser.parse(serializedOmitted) as SnapshotParseResult.Success).snapshot)

        val merged = preventTemporalRetraction(thirtyMin, manual)
        assertEquals(SnapshotFreshnessTtl.Unlimited, merged.freshnessTtl)
        assertNull(merged.effectiveTtl())
    }

    @Test
    fun effectiveStatusHonorsFixedAndNullTtlWhileEnforcingSafetyChecks() {
        val now = Instant.parse("2026-12-01T12:40:00Z")
        val limit25m =
            LimitSnapshot(
                metricId = "session",
                kind = LimitKind.SESSION,
                label = "Session",
                usedPercent = 85.0,
                observedAt = now.minus(Duration.ofMinutes(25)),
                resetsAt = now.plus(Duration.ofHours(3)),
                windowId = "session:20261201T1540Z",
                status = LimitStatus.CURRENT,
            )

        assertEquals(LimitStatus.STALE, limit25m.effectiveStatus(now, DEFAULT_SNAPSHOT_TTL, connectionOnline = true))
        assertEquals(
            LimitStatus.CURRENT,
            limit25m.effectiveStatus(now, Duration.ofMinutes(35), connectionOnline = true),
        )

        val limit2h = limit25m.copy(observedAt = now.minus(Duration.ofHours(2)))
        assertEquals(LimitStatus.CURRENT, limit2h.effectiveStatus(now, ttl = null, connectionOnline = true))

        // Null TTL must still enforce offline, host STALE, UNAVAILABLE, and >60s future clock skew.
        assertEquals(LimitStatus.STALE, limit2h.effectiveStatus(now, ttl = null, connectionOnline = false))
        assertEquals(
            LimitStatus.STALE,
            limit2h.copy(status = LimitStatus.STALE).effectiveStatus(now, ttl = null, connectionOnline = true),
        )
        assertEquals(
            LimitStatus.UNAVAILABLE,
            limit2h
                .copy(
                    status = LimitStatus.UNAVAILABLE,
                    usedPercent = null,
                    observedAt = null,
                ).effectiveStatus(now, ttl = null, connectionOnline = true),
        )
        assertEquals(
            LimitStatus.STALE,
            limit2h.copy(observedAt = now.plusSeconds(61)).effectiveStatus(now, ttl = null, connectionOnline = true),
        )
    }

    @Test
    fun alertEvaluatorAndWidgetUseSnapshotEffectiveTtlFor30mAndManualModes() {
        val now = Instant.parse("2026-12-01T12:40:00Z")
        val host = "https://pc.tailnet.ts.net"
        val prefs = AlertPreferences(notificationsPermissionGranted = true)
        val favorites = listOf(FavoriteMetricRef("acc-1", "session"))

        // 25-minute reading under 35-minute TTL -> CURRENT, emits REM_20 alert, widget not stale
        val snap35m =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = "2100", observedAt = "2026-12-01T12:15:00Z", usedPercent = 85.0),
                ) as SnapshotParseResult.Success
            ).snapshot
        val alert35m =
            AlertEvaluator.evaluatePure(
                host = host,
                snapshot = snap35m,
                prefs = prefs,
                now = now,
                connectionOnline = true,
                existingStates = emptyMap(),
            )
        assertEquals(1, alert35m.emitted.size)
        assertEquals(AlertBand.REM_20, alert35m.emitted.single().band)
        val widget35m = CompanionWidgetStateMapper.buildEntries(snap35m, favorites, now)
        assertEquals(1, widget35m.size)
        assertFalse(widget35m.single().isStale)

        // 2-hour reading under null manual TTL -> CURRENT, emits REM_20 alert, widget not stale
        val snapManual =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = "null", observedAt = "2026-12-01T10:40:00Z", usedPercent = 85.0),
                ) as SnapshotParseResult.Success
            ).snapshot
        val alertManual =
            AlertEvaluator.evaluatePure(
                host = host,
                snapshot = snapManual,
                prefs = prefs,
                now = now,
                connectionOnline = true,
                existingStates = emptyMap(),
            )
        assertEquals(1, alertManual.emitted.size)
        assertEquals(AlertBand.REM_20, alertManual.emitted.single().band)
        val widgetManual = CompanionWidgetStateMapper.buildEntries(snapManual, favorites, now)
        assertEquals(1, widgetManual.size)
        assertFalse(widgetManual.single().isStale)

        // 25-minute reading with omitted TTL (default 20m) -> STALE, no alert, widget stale
        val snapDefault =
            (
                SnapshotParser.parse(
                    buildSnapshotJson(ttlProperty = null, observedAt = "2026-12-01T12:15:00Z", usedPercent = 85.0),
                ) as SnapshotParseResult.Success
            ).snapshot
        val alertDefault =
            AlertEvaluator.evaluatePure(
                host = host,
                snapshot = snapDefault,
                prefs = prefs,
                now = now,
                connectionOnline = true,
                existingStates = emptyMap(),
            )
        assertTrue(alertDefault.emitted.isEmpty())
        val widgetDefault = CompanionWidgetStateMapper.buildEntries(snapDefault, favorites, now)
        assertTrue(widgetDefault.single().isStale)
    }
}
