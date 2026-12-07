package com.openusage.companion.data

import com.openusage.companion.model.DEFAULT_SNAPSHOT_TTL
import com.openusage.companion.model.LimitKind
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotV1
import java.time.Duration
import java.time.Instant
import kotlin.math.abs

enum class AlertBand(val remainingPercent: Int, val label: String) {
    REM_50(50, "50% restante"),
    REM_40(40, "40% restante"),
    REM_30(30, "30% restante"),
    REM_20(20, "20% restante"),
    REM_10(10, "10% restante");

    companion object {
        fun fromRemainingPercent(value: Int): AlertBand? =
            entries.firstOrNull { it.remainingPercent == value }
    }
}

enum class AlertWindow(val wireId: String, val labelPtBr: String) {
    FIVE_HOURS("5h", "Janela de 5 h"),
    WEEKLY("weekly", "Semanal");

    companion object {
        fun fromWireId(value: String): AlertWindow? =
            entries.firstOrNull { it.wireId == value }
    }
}

data class AlertPreferences(
    val alertsEnabled: Boolean = true,
    val enable5hWindow: Boolean = true,
    val enableWeeklyWindow: Boolean = true,
    val enabledRemainingBands: Set<AlertBand> = AlertBand.entries.toSet(),
    val notificationsPermissionGranted: Boolean = true,
) {
    fun isWindowEnabled(window: AlertWindow): Boolean = when (window) {
        AlertWindow.FIVE_HOURS -> enable5hWindow
        AlertWindow.WEEKLY -> enableWeeklyWindow
    }
}

data class AlertWindowKey(
    val host: String,
    val accountId: String,
    val metricId: String,
    val windowId: String,
)

data class AlertWindowState(
    val lastLevel: Int,
    val lastObservedAt: Instant?,
    val resetsAt: Instant?,
)

data class LocalAlertRecord(
    val id: String,
    val accountId: String,
    val provider: String,
    val accountLabel: String,
    val metricId: String,
    val metricLabel: String,
    val window: AlertWindow,
    val remainingPercent: Double,
    val usedPercent: Double,
    val band: AlertBand,
    val resetsAt: Instant?,
    val emittedAt: Instant,
)

data class AlertEvaluationResult(
    val emitted: List<LocalAlertRecord>,
    val updatedStates: Map<AlertWindowKey, AlertWindowState>,
)

/**
 * Canonical window resolution matching Windows UsageAlertTracker:
 * - session -> 5h
 * - weekly -> weekly
 * - group (antigravity only) -> exact gemini-5h / 3p-5h (5h) and gemini-weekly / 3p-weekly (weekly)
 * Never infers window type from display labels; unknown group IDs return null.
 */
fun resolveAlertWindow(provider: String, limit: LimitSnapshot): AlertWindow? = when (limit.kind) {
    LimitKind.SESSION -> AlertWindow.FIVE_HOURS
    LimitKind.WEEKLY -> AlertWindow.WEEKLY
    LimitKind.GROUP -> if (provider == "antigravity") {
        when (limit.metricId) {
            "gemini-5h", "3p-5h" -> AlertWindow.FIVE_HOURS
            "gemini-weekly", "3p-weekly" -> AlertWindow.WEEKLY
            else -> null
        }
    } else {
        null
    }
    LimitKind.OTHER -> null
}

/**
 * Evaluates 50/40/30/20/10% remaining quota alerts per (host, account, metric, windowId),
 * matching Windows UsageAlertTracker parity:
 * - Uses remaining = 100.0 - usedPercent without rounding to decide threshold.
 * - Crossing multiple bands emits only the most critical reached and covers higher bands.
 * - Recovers when a newer verifiable reading rises into a higher band (e.g. 29% -> 34% -> 29%).
 * - Recalculates on a new windowId or confirmed resetsAt shift (> 5 minutes).
 * - Skips stale, unavailable, offline, out-of-order, undefined window, or missing windowId.
 */
class AlertEvaluator {
    private val windowStates = LinkedHashMap<AlertWindowKey, AlertWindowState>()

    fun stateSnapshot(): Map<AlertWindowKey, AlertWindowState> = windowStates.toMap()

    fun restoreStates(states: Map<AlertWindowKey, AlertWindowState>) {
        windowStates.clear()
        windowStates.putAll(states)
    }

    fun clear() {
        windowStates.clear()
    }

    fun evaluate(
        host: String,
        snapshot: SnapshotV1,
        prefs: AlertPreferences,
        now: Instant,
        connectionOnline: Boolean,
        ttl: Duration = DEFAULT_SNAPSHOT_TTL,
    ): List<LocalAlertRecord> {
        val result = evaluatePure(
            host = host,
            snapshot = snapshot,
            prefs = prefs,
            now = now,
            connectionOnline = connectionOnline,
            ttl = ttl,
            existingStates = windowStates,
        )
        windowStates.putAll(result.updatedStates)
        return result.emitted
    }

    companion object {
        private const val RESET_SHIFT_TOLERANCE_MS = 5 * 60_000L

        fun evaluatePure(
            host: String,
            snapshot: SnapshotV1,
            prefs: AlertPreferences,
            now: Instant,
            connectionOnline: Boolean,
            ttl: Duration = DEFAULT_SNAPSHOT_TTL,
            existingStates: Map<AlertWindowKey, AlertWindowState>,
        ): AlertEvaluationResult {
            if (!prefs.notificationsPermissionGranted ||
                !prefs.alertsEnabled ||
                !connectionOnline ||
                host.isBlank() ||
                prefs.enabledRemainingBands.isEmpty() ||
                (!prefs.enable5hWindow && !prefs.enableWeeklyWindow)
            ) {
                return AlertEvaluationResult(emptyList(), emptyMap())
            }

            val enabledBandsAscending = prefs.enabledRemainingBands.sortedBy { it.remainingPercent }
            val emitted = mutableListOf<LocalAlertRecord>()
            val updatedStates = LinkedHashMap<AlertWindowKey, AlertWindowState>()

            for (account in snapshot.accounts) {
                for (limit in account.limits) {
                    val window = resolveAlertWindow(account.provider, limit) ?: continue
                    if (!prefs.isWindowEnabled(window)) continue
                    val windowId = limit.windowId?.takeIf { it.isNotBlank() } ?: continue
                    val effective = limit.effectiveStatus(now, ttl, connectionOnline)
                    val usedPercent = limit.usedPercent
                    val observedAt = limit.observedAt
                    if (effective != LimitStatus.CURRENT ||
                        usedPercent == null ||
                        !usedPercent.isFinite() ||
                        observedAt == null
                    ) {
                        continue
                    }

                    val remaining = 100.0 - usedPercent
                    val matchedBand = enabledBandsAscending.firstOrNull {
                        remaining <= it.remainingPercent.toDouble()
                    }
                    val level = matchedBand?.remainingPercent ?: 100
                    val key = AlertWindowKey(
                        host = host,
                        accountId = account.accountId,
                        metricId = limit.metricId,
                        windowId = windowId,
                    )
                    val prior = updatedStates[key] ?: existingStates[key]
                    val resetChanged = prior != null &&
                        limit.resetsAt != null &&
                        prior.resetsAt != null &&
                        abs(Duration.between(prior.resetsAt, limit.resetsAt).toMillis()) > RESET_SHIFT_TOLERANCE_MS

                    if (prior != null &&
                        !resetChanged &&
                        prior.lastObservedAt != null &&
                        !observedAt.isAfter(prior.lastObservedAt)
                    ) {
                        continue
                    }

                    val previousLevel = if (prior != null && !resetChanged) prior.lastLevel else 100
                    val nextResetsAt = limit.resetsAt ?: if (resetChanged) null else prior?.resetsAt
                    updatedStates[key] = AlertWindowState(
                        lastLevel = level,
                        lastObservedAt = observedAt,
                        resetsAt = nextResetsAt,
                    )

                    if (matchedBand != null && level < previousLevel) {
                        emitted.add(
                            LocalAlertRecord(
                                id = "$host:${account.accountId}:${limit.metricId}:$windowId:${matchedBand.remainingPercent}:${observedAt.toEpochMilli()}",
                                accountId = account.accountId,
                                provider = account.provider,
                                accountLabel = account.label,
                                metricId = limit.metricId,
                                metricLabel = limit.label,
                                window = window,
                                remainingPercent = remaining.coerceIn(0.0, 100.0),
                                usedPercent = usedPercent,
                                band = matchedBand,
                                resetsAt = limit.resetsAt,
                                emittedAt = now,
                            ),
                        )
                    }
                }
            }

            return AlertEvaluationResult(emitted = emitted, updatedStates = updatedStates)
        }
    }
}
