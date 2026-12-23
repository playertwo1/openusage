package com.openusage.companion.data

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
    val enableResetNotifications: Boolean = false,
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
    val lastRemainingPercent: Double? = null,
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
    val band: AlertBand?,
    val resetsAt: Instant?,
    val emittedAt: Instant,
    val isReset: Boolean = false,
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
        ttl: Duration? = snapshot.effectiveTtl(),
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
            ttl: Duration? = snapshot.effectiveTtl(),
            existingStates: Map<AlertWindowKey, AlertWindowState>,
        ): AlertEvaluationResult {
            val remainingActive = prefs.alertsEnabled && prefs.enabledRemainingBands.isNotEmpty()
            val resetActive = prefs.enableResetNotifications
            if (!prefs.notificationsPermissionGranted ||
                (!remainingActive && !resetActive) ||
                !connectionOnline ||
                host.isBlank() ||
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
                    val matchedBand = if (prefs.alertsEnabled) {
                        enabledBandsAscending.firstOrNull {
                            remaining <= it.remainingPercent.toDouble()
                        }
                    } else {
                        null
                    }
                    val level = matchedBand?.remainingPercent ?: 100
                    val key = AlertWindowKey(
                        host = host,
                        accountId = account.accountId,
                        metricId = limit.metricId,
                        windowId = windowId,
                    )
                    val priorForKey = updatedStates[key] ?: existingStates[key]
                    val latestMetricPrior = findLatestMetricState(
                        host = host,
                        accountId = account.accountId,
                        metricId = limit.metricId,
                        existingStates = existingStates,
                        updatedStates = updatedStates,
                    )
                    val windowIdChanged = priorForKey == null && latestMetricPrior != null
                    val effectivePrior = priorForKey ?: latestMetricPrior

                    val resetChanged = priorForKey != null &&
                        limit.resetsAt != null &&
                        priorForKey.resetsAt != null &&
                        abs(Duration.between(priorForKey.resetsAt, limit.resetsAt).toMillis()) > RESET_SHIFT_TOLERANCE_MS

                    if (priorForKey != null &&
                        !resetChanged &&
                        priorForKey.lastObservedAt != null &&
                        !observedAt.isAfter(priorForKey.lastObservedAt)
                    ) {
                        continue
                    }

                    val isNewerThanLatestMetric = latestMetricPrior?.lastObservedAt == null ||
                        observedAt.isAfter(latestMetricPrior.lastObservedAt)
                    val resetAtShiftedForward = effectivePrior != null &&
                        limit.resetsAt != null &&
                        effectivePrior.resetsAt != null &&
                        Duration.between(effectivePrior.resetsAt, limit.resetsAt).toMillis() > RESET_SHIFT_TOLERANCE_MS

                    val previousLevel = if (priorForKey != null && !resetChanged) priorForKey.lastLevel else 100
                    val nextResetsAt = limit.resetsAt ?: if (resetChanged) null else priorForKey?.resetsAt
                    updatedStates[key] = AlertWindowState(
                        lastLevel = level,
                        lastObservedAt = observedAt,
                        resetsAt = nextResetsAt,
                        lastRemainingPercent = remaining,
                    )

                    val priorRemaining = effectivePrior?.lastRemainingPercent
                    if (prefs.enableResetNotifications &&
                        priorRemaining != null &&
                        isNewerThanLatestMetric
                    ) {
                        val restoredFromDepletion = priorRemaining <= 0.0 && remaining > 0.0
                        val resetIncreasedQuota = (windowIdChanged || resetAtShiftedForward) && remaining > priorRemaining
                        if (restoredFromDepletion || resetIncreasedQuota) {
                            emitted.add(
                                LocalAlertRecord(
                                    id = "$host:${account.accountId}:${limit.metricId}:$windowId:reset:${observedAt.toEpochMilli()}",
                                    accountId = account.accountId,
                                    provider = account.provider,
                                    accountLabel = account.label,
                                    metricId = limit.metricId,
                                    metricLabel = limit.label,
                                    window = window,
                                    remainingPercent = remaining.coerceIn(0.0, 100.0),
                                    usedPercent = usedPercent,
                                    band = null,
                                    resetsAt = limit.resetsAt,
                                    emittedAt = now,
                                    isReset = true,
                                ),
                            )
                        }
                    }

                    if (prefs.alertsEnabled && matchedBand != null && level < previousLevel) {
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

        private fun findLatestMetricState(
            host: String,
            accountId: String,
            metricId: String,
            existingStates: Map<AlertWindowKey, AlertWindowState>,
            updatedStates: Map<AlertWindowKey, AlertWindowState>,
        ): AlertWindowState? {
            var best: AlertWindowState? = null
            var bestObs: Instant? = null
            var bestReset: Instant? = null

            fun consider(state: AlertWindowState) {
                val obs = state.lastObservedAt
                val reset = state.resetsAt
                val isBetter = when {
                    best == null -> true
                    obs != null && bestObs != null -> obs.isAfter(bestObs)
                    obs != null && bestObs == null -> true
                    obs == null && bestObs == null && reset != null && bestReset != null -> reset.isAfter(bestReset)
                    obs == null && bestObs == null && reset != null && bestReset == null -> true
                    else -> false
                }
                if (isBetter) {
                    best = state
                    bestObs = obs
                    bestReset = reset
                }
            }

            for ((k, v) in existingStates) {
                if (k.host == host && k.accountId == accountId && k.metricId == metricId && !updatedStates.containsKey(k)) {
                    consider(v)
                }
            }
            for ((k, v) in updatedStates) {
                if (k.host == host && k.accountId == accountId && k.metricId == metricId) {
                    consider(v)
                }
            }
            return best
        }
    }
}
