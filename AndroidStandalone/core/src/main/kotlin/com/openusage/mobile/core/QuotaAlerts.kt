package com.openusage.mobile.core

import kotlinx.serialization.Serializable
import kotlin.math.abs

/** The lowest remaining percentage already notified for one metric window. */
@Serializable
data class AlertMark(
    val threshold: Int,
    val resetsAtMillis: Long? = null,
)

data class QuotaAlert(
    val metric: Metric,
    val threshold: Int,
)

object QuotaAlerts {
    /** Remaining quota percentages. */
    val thresholds = listOf(50, 40, 30, 20, 10)

    fun evaluate(
        marks: Map<String, AlertMark>,
        snapshot: UsageSnapshot,
        notify: Boolean = true,
    ): Pair<Map<String, AlertMark>, List<QuotaAlert>> {
        val next = mutableMapOf<String, AlertMark>()
        val alerts = mutableListOf<QuotaAlert>()
        snapshot.metrics.filter { it.unit == "percent" }.forEach { metric ->
            val used = metric.percent ?: return@forEach
            val remaining = (100.0 - used).coerceIn(0.0, 100.0)
            var mark = marks[metric.label]?.migrateLegacy()
            if (mark != null && newWindow(mark, metric, used)) mark = null
            val crossed = thresholds.filter { remaining <= it }.minOrNull()
            if (crossed != null && (mark == null || crossed < mark.threshold)) {
                if (notify) alerts += QuotaAlert(metric, crossed)
                mark = AlertMark(crossed, metric.resetsAtMillis)
            }
            if (mark != null) next[metric.label] = mark
        }
        return next to alerts
    }

    private fun AlertMark.migrateLegacy(): AlertMark =
        when (threshold) {
            80 -> copy(threshold = 20)
            95 -> copy(threshold = 10)
            else -> this
        }

    private fun newWindow(
        mark: AlertMark,
        metric: Metric,
        used: Double,
    ): Boolean {
        if (used < 50) return true
        val before = mark.resetsAtMillis ?: return false
        val now = metric.resetsAtMillis ?: return false
        return abs(now - before) > 3_600_000
    }
}

@Serializable
data class WeeklyRenewalMark(
    val resetsAtMillis: Long,
    val notifiedLeadHours: Set<Int> = emptySet(),
)

@Serializable
data class WeeklyRenewalReminder(
    val metric: Metric,
    val hoursBeforeReset: Int,
    val resetsAtMillis: Long,
)

object WeeklyRenewals {
    private val weeklyLabels = setOf("weekly", "spark weekly", "sonnet", "fable", "gemini", "argon", "claude weekly")
    val leadHours = listOf(48, 24)
    private const val SAME_RESET_TOLERANCE_MS = 3_600_000L

    /** True for quota windows that renew weekly; every other percent window counts as a 5-hour window. */
    fun isWeekly(label: String): Boolean = label.trim().lowercase() in weeklyLabels

    fun evaluate(
        marks: Map<String, WeeklyRenewalMark>,
        snapshot: UsageSnapshot,
        now: Long,
        notify: Boolean = true,
    ): Pair<Map<String, WeeklyRenewalMark>, List<WeeklyRenewalReminder>> {
        val next = mutableMapOf<String, WeeklyRenewalMark>()
        val reminders = mutableListOf<WeeklyRenewalReminder>()
        snapshot.metrics.filter { isWeekly(it.label) }.forEach { metric ->
            val reset = metric.resetsAtMillis ?: return@forEach
            if (reset <= now) return@forEach
            // Providers report the same reset a few seconds apart on each read; only a move of over an hour is a new week.
            val prior = marks[metric.label]?.takeIf { abs(it.resetsAtMillis - reset) <= SAME_RESET_TOLERANCE_MS }
            val sent = prior?.notifiedLeadHours.orEmpty().toMutableSet()
            val remainingHours = (reset - now).toDouble() / 3_600_000.0
            leadHours.forEach { lead ->
                if (remainingHours <= lead && lead !in sent) {
                    // If checks resume inside the final day, consume the missed 48h mark without emitting both alerts.
                    val shouldNotify = lead == 24 || remainingHours > 24.0
                    if (notify && shouldNotify) reminders += WeeklyRenewalReminder(metric, lead, reset)
                    sent += lead
                }
            }
            next[metric.label] = WeeklyRenewalMark(reset, sent)
        }
        return next to reminders
    }
}
