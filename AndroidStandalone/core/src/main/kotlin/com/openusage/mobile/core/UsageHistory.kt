package com.openusage.mobile.core

import kotlinx.serialization.Serializable

@Serializable
data class UsageHistoryPoint(
    val atMillis: Long,
    val metrics: List<Metric>,
)

data class WeeklyUsageForecast(
    val dailyUsedPercent: Double?,
    val daysUntilExhausted: Double?,
    val daysUntilReset: Double?,
    val predictedToLast: Boolean?,
    val sampleCount: Int,
    val observationHours: Double,
)

object UsageForecastCalculator {
    private const val WEEK_MILLIS = 7L * 24 * 60 * 60 * 1000
    private const val MIN_OBSERVATION_MILLIS = 2L * 60 * 60 * 1000
    private const val DAY_MILLIS = 24.0 * 60 * 60 * 1000
    private const val RESET_TOLERANCE_MILLIS = 60L * 60 * 1000

    fun calculate(
        history: List<UsageHistoryPoint>,
        metric: Metric,
        now: Long,
    ): WeeklyUsageForecast {
        val floor = now - WEEK_MILLIS
        val points =
            history
                .asSequence()
                .filter { it.atMillis in floor..now }
                .mapNotNull { point ->
                    val observed =
                        point.metrics.firstOrNull { it.label == metric.label && it.unit == metric.unit }
                            ?: return@mapNotNull null
                    val percent = observed.percent?.takeIf { it.isFinite() } ?: return@mapNotNull null
                    if (!sameWindow(metric.resetsAtMillis, observed.resetsAtMillis)) return@mapNotNull null
                    point.atMillis to percent
                }.distinctBy { it.first }
                .sortedBy { it.first }
                .toList()

        val span = if (points.size >= 2) points.last().first - points.first().first else 0L
        val hours = span.toDouble() / 3_600_000.0
        if (points.size < 2 || span < MIN_OBSERVATION_MILLIS) {
            return WeeklyUsageForecast(
                null,
                null,
                metric.resetsAtMillis?.let {
                    (it - now).coerceAtLeast(0L) /
                        DAY_MILLIS
                },
                null,
                points.size,
                hours,
            )
        }

        // Least-squares slope is less sensitive to refresh jitter than comparing only the endpoints.
        val origin = points.first().first
        val xs = points.map { (it.first - origin).toDouble() / DAY_MILLIS }
        val ys = points.map { it.second }
        val meanX = xs.average()
        val meanY = ys.average()
        val denominator = xs.sumOf { (it - meanX) * (it - meanX) }
        val slope =
            if (denominator <=
                0.0
            ) {
                0.0
            } else {
                xs.indices.sumOf { (xs[it] - meanX) * (ys[it] - meanY) } / denominator
            }
        val daily = slope.coerceAtLeast(0.0)
        val latestPercent = metric.percent ?: ys.last()
        val exhausted = if (daily > 0.0) (100.0 - latestPercent).coerceAtLeast(0.0) / daily else null
        val resetDays = metric.resetsAtMillis?.let { (it - now).coerceAtLeast(0L) / DAY_MILLIS }
        val lasts = if (resetDays != null && exhausted != null) exhausted >= resetDays else null
        return WeeklyUsageForecast(daily, exhausted, resetDays, lasts, points.size, hours)
    }

    private fun sameWindow(
        expectedReset: Long?,
        observedReset: Long?,
    ): Boolean =
        when {
            expectedReset == null -> observedReset == null
            observedReset == null -> false
            else -> kotlin.math.abs(expectedReset - observedReset) <= RESET_TOLERANCE_MILLIS
        }
}

internal object UsageHistoryRecorder {
    const val RETENTION_MILLIS = 14L * 24 * 60 * 60 * 1000
    const val MAX_POINTS = 672
    private const val DEDUPE_MILLIS = 10L * 60 * 1000

    fun append(
        history: List<UsageHistoryPoint>,
        snapshot: UsageSnapshot,
        now: Long,
    ): List<UsageHistoryPoint> {
        val kept =
            history
                .filter { it.atMillis >= now - RETENTION_MILLIS && it.atMillis <= now }
                .sortedBy { it.atMillis }
                .toMutableList()
        if (kept.lastOrNull()?.let { now - it.atMillis < DEDUPE_MILLIS } != true) {
            kept += UsageHistoryPoint(now, snapshot.metrics)
        } else {
            // Refreshes within the dedupe interval update the latest reading without creating a duplicate point.
            kept[kept.lastIndex] = UsageHistoryPoint(kept.last().atMillis, snapshot.metrics)
        }
        return kept.takeLast(MAX_POINTS)
    }
}
