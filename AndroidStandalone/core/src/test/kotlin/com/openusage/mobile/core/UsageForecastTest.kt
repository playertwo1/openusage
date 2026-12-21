package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class UsageForecastTest {
    private val hour = 3_600_000L
    private val day = 24L * hour
    private val now = 10L * day

    private fun point(atMillis: Long, usedPercent: Double, resetsAtMillis: Long? = now + 5 * day) =
        UsageHistoryPoint(atMillis, listOf(Metric("Weekly", usedPercent, resetsAtMillis = resetsAtMillis)))

    @Test
    fun insufficientHistoryReturnsEmptyForecast() {
        val reset = now + 5 * day
        val metric = Metric("Weekly", 20.0, resetsAtMillis = reset)

        assertEquals(WeeklyUsageForecast(null, null, null), UsageForecastCalculator.calculate(emptyList(), metric, now))
        assertEquals(
            WeeklyUsageForecast(null, null, null),
            UsageForecastCalculator.calculate(listOf(point(now - day, 10.0, reset)), metric, now),
        )
        assertEquals(
            WeeklyUsageForecast(null, null, null),
            UsageForecastCalculator.calculate(
                listOf(point(now - hour, 10.0, reset), point(now, 20.0, reset)),
                metric,
                now,
            ),
        )
    }

    @Test
    fun zeroOrDecreasingSlopeHasNoExhaustionOrPrediction() {
        val reset = now + 4 * day
        val flatMetric = Metric("Weekly", 25.0, resetsAtMillis = reset)
        val flatHistory = listOf(
            point(now - 2 * day, 25.0, reset),
            point(now - day, 25.0, reset),
            point(now, 25.0, reset),
        )
        val flat = UsageForecastCalculator.calculate(flatHistory, flatMetric, now)
        assertEquals(0.0, flat.dailyUsedPercent!!, 1e-9)
        assertNull(flat.daysUntilExhausted)
        assertNull(flat.predictedToLast)

        val decreasingMetric = Metric("Weekly", 15.0, resetsAtMillis = reset)
        val decreasingHistory = listOf(
            point(now - day, 30.0, reset),
            point(now, 15.0, reset),
        )
        val decreasing = UsageForecastCalculator.calculate(decreasingHistory, decreasingMetric, now)
        assertEquals(0.0, decreasing.dailyUsedPercent!!, 1e-9)
        assertNull(decreasing.daysUntilExhausted)
        assertNull(decreasing.predictedToLast)
    }

    @Test
    fun quotaLastingUntilResetPredictsTrue() {
        val reset = now + 5 * day
        val metric = Metric("Weekly", 20.0, resetsAtMillis = reset)
        val history = listOf(
            point(now - 2 * day, 0.0, reset),
            point(now - day, 10.0, reset),
            point(now, 20.0, reset),
        )

        val forecast = UsageForecastCalculator.calculate(history, metric, now)
        assertEquals(10.0, forecast.dailyUsedPercent!!, 1e-9)
        assertEquals(8.0, forecast.daysUntilExhausted!!, 1e-9)
        assertTrue(forecast.predictedToLast!!)
    }

    @Test
    fun quotaExhaustingBeforeResetPredictsFalse() {
        val reset = now + 4 * day
        val metric = Metric("Weekly", 50.0, resetsAtMillis = reset)
        val history = listOf(
            point(now - 2 * day, 0.0, reset),
            point(now - day, 25.0, reset),
            point(now, 50.0, reset),
        )

        val forecast = UsageForecastCalculator.calculate(history, metric, now)
        assertEquals(25.0, forecast.dailyUsedPercent!!, 1e-9)
        assertEquals(2.0, forecast.daysUntilExhausted!!, 1e-9)
        assertFalse(forecast.predictedToLast!!)
    }

    @Test
    fun missingResetTimeLeavesPredictedToLastNull() {
        val metric = Metric("Weekly", 40.0, resetsAtMillis = null)
        val history = listOf(
            point(now - 2 * day, 0.0, resetsAtMillis = null),
            point(now - day, 20.0, resetsAtMillis = null),
            point(now, 40.0, resetsAtMillis = null),
        )

        val forecast = UsageForecastCalculator.calculate(history, metric, now)
        assertEquals(20.0, forecast.dailyUsedPercent!!, 1e-9)
        assertEquals(3.0, forecast.daysUntilExhausted!!, 1e-9)
        assertNull(forecast.predictedToLast)
    }

    @Test
    fun ignoresDifferentResetWindowsAndToleratesSmallResetDrift() {
        val reset = now + 5 * day
        val metric = Metric("Weekly", 20.0, resetsAtMillis = reset)
        val history = listOf(
            point(now - 3 * day, 90.0, resetsAtMillis = reset - 7 * day),
            point(now - day, 10.0, resetsAtMillis = reset + 30 * 60_000L),
            point(now, 20.0, resetsAtMillis = reset),
        )

        val forecast = UsageForecastCalculator.calculate(history, metric, now)
        assertEquals(10.0, forecast.dailyUsedPercent!!, 1e-9)
        assertEquals(8.0, forecast.daysUntilExhausted!!, 1e-9)
        assertTrue(forecast.predictedToLast!!)
    }
}
