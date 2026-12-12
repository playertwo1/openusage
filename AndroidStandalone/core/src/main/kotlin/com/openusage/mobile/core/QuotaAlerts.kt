package com.openusage.mobile.core

import kotlinx.serialization.Serializable
import kotlin.math.abs

/** The highest alert threshold already sent for one metric window. */
@Serializable
data class AlertMark(val threshold: Int, val resetsAtMillis: Long? = null)

data class QuotaAlert(val metric: Metric, val threshold: Int)

/**
 * Decides which usage windows just crossed 80% or 95% used. Each threshold fires once per window: a new reset
 * time (more than an hour from the marked one), or usage falling back under 50%, starts a new window.
 */
object QuotaAlerts {
    val thresholds = listOf(80, 95)

    fun evaluate(
        marks: Map<String, AlertMark>,
        snapshot: UsageSnapshot,
        notify: Boolean = true,
    ): Pair<Map<String, AlertMark>, List<QuotaAlert>> {
        val next = mutableMapOf<String, AlertMark>()
        val alerts = mutableListOf<QuotaAlert>()
        snapshot.metrics.filter { it.unit == "percent" }.forEach { metric ->
            val percent = metric.percent ?: return@forEach
            var mark = marks[metric.label]
            if (mark != null && newWindow(mark, metric, percent)) mark = null
            val crossed = thresholds.filter { percent >= it }.maxOrNull()
            if (crossed != null && (mark == null || crossed > mark.threshold)) {
                if (notify) alerts += QuotaAlert(metric, crossed)
                mark = AlertMark(crossed, metric.resetsAtMillis)
            }
            if (mark != null) next[metric.label] = mark
        }
        return next to alerts
    }

    private fun newWindow(mark: AlertMark, metric: Metric, percent: Double): Boolean {
        if (percent < 50) return true
        val before = mark.resetsAtMillis ?: return false
        val now = metric.resetsAtMillis ?: return false
        return abs(now - before) > 3_600_000
    }
}
