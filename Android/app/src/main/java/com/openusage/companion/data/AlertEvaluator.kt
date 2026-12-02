package com.openusage.companion.data

import com.openusage.companion.model.DEFAULT_SNAPSHOT_TTL
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotV1
import java.time.Duration
import java.time.Instant

enum class AlertBand(val thresholdPercent: Int, val label: String) {
    WARN_80(80, "80% usado"),
    CRIT_95(95, "95% usado"),
}

data class AlertPreferences(
    val enable80: Boolean = true,
    val enable95: Boolean = true,
    val notificationsPermissionGranted: Boolean = true,
)

data class AlertDedupKey(
    val host: String,
    val accountId: String,
    val metricId: String,
    val windowId: String,
    val band: AlertBand,
)

data class LocalAlertRecord(
    val id: String,
    val accountId: String,
    val provider: String,
    val accountLabel: String,
    val metricId: String,
    val metricLabel: String,
    val usedPercent: Double,
    val band: AlertBand,
    val resetsAt: Instant?,
    val emittedAt: Instant,
)

/**
 * Local threshold evaluator enforcing docs/API.md deduplication rules:
 * - Key: (host, accountId, metricId, windowId, band).
 * - First verifiable current reading >= 95 emits only 95% and marks 80% covered for that window.
 * - Never emits on stale/unavailable readings, missing windowId, offline connection, or denied permission.
 */
class AlertEvaluator(private val maxRetainedKeys: Int = 256) {
    private val coveredKeys = LinkedHashSet<AlertDedupKey>()

    fun coveredSnapshot(): Set<AlertDedupKey> = coveredKeys.toSet()

    fun restoreCovered(keys: Collection<AlertDedupKey>) {
        coveredKeys.clear()
        coveredKeys.addAll(keys.take(maxRetainedKeys))
    }

    fun clear() {
        coveredKeys.clear()
    }

    fun evaluate(
        host: String,
        snapshot: SnapshotV1,
        prefs: AlertPreferences,
        now: Instant,
        connectionOnline: Boolean,
        ttl: Duration = DEFAULT_SNAPSHOT_TTL,
    ): List<LocalAlertRecord> {
        if (!prefs.notificationsPermissionGranted || !connectionOnline || host.isBlank()) {
            return emptyList()
        }
        if (!prefs.enable80 && !prefs.enable95) {
            return emptyList()
        }

        val activeWindowPrefixes = HashSet<String>()
        val emitted = mutableListOf<LocalAlertRecord>()

        for (account in snapshot.accounts) {
            for (limit in account.limits) {
                val windowId = limit.windowId ?: continue
                activeWindowPrefixes.add("$host|${account.accountId}|${limit.metricId}|$windowId")
                val effective = limit.effectiveStatus(now, ttl, connectionOnline)
                val percent = limit.usedPercent
                if (effective != LimitStatus.CURRENT || percent == null) continue

                val key80 = AlertDedupKey(host, account.accountId, limit.metricId, windowId, AlertBand.WARN_80)
                val key95 = AlertDedupKey(host, account.accountId, limit.metricId, windowId, AlertBand.CRIT_95)

                when {
                    percent >= 95.0 && prefs.enable95 -> {
                        val alreadyCovered95 = coveredKeys.contains(key95)
                        coveredKeys.add(key80)
                        coveredKeys.add(key95)
                        if (!alreadyCovered95) {
                            emitted.add(
                                LocalAlertRecord(
                                    id = "${account.accountId}:${limit.metricId}:$windowId:95",
                                    accountId = account.accountId,
                                    provider = account.provider,
                                    accountLabel = account.label,
                                    metricId = limit.metricId,
                                    metricLabel = limit.label,
                                    usedPercent = percent,
                                    band = AlertBand.CRIT_95,
                                    resetsAt = limit.resetsAt,
                                    emittedAt = now,
                                ),
                            )
                        }
                    }

                    percent >= 80.0 && prefs.enable80 -> {
                        if (coveredKeys.add(key80)) {
                            emitted.add(
                                LocalAlertRecord(
                                    id = "${account.accountId}:${limit.metricId}:$windowId:80",
                                    accountId = account.accountId,
                                    provider = account.provider,
                                    accountLabel = account.label,
                                    metricId = limit.metricId,
                                    metricLabel = limit.label,
                                    usedPercent = percent,
                                    band = AlertBand.WARN_80,
                                    resetsAt = limit.resetsAt,
                                    emittedAt = now,
                                ),
                            )
                        }
                    }
                }
            }
        }

        pruneRetainedKeys(activeWindowPrefixes)
        return emitted
    }

    private fun pruneRetainedKeys(activeWindowPrefixes: Set<String>) {
        if (coveredKeys.size <= maxRetainedKeys) return
        val iterator = coveredKeys.iterator()
        while (coveredKeys.size > maxRetainedKeys && iterator.hasNext()) {
            val candidate = iterator.next()
            val prefix = "${candidate.host}|${candidate.accountId}|${candidate.metricId}|${candidate.windowId}"
            if (prefix !in activeWindowPrefixes) {
                iterator.remove()
            }
        }
    }
}
