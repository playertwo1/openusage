package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class QuotaAlertsTest {
    private fun snapshot(percent: Double, reset: Long? = 10_000_000L) =
        UsageSnapshot(null, listOf(Metric("Weekly", percent, resetsAtMillis = reset), Metric("Extra Usage", 99.0, unit = "usd")))

    @Test
    fun firesEachThresholdOncePerWindow() {
        var (marks, alerts) = QuotaAlerts.evaluate(emptyMap(), snapshot(70.0))
        assertTrue(alerts.isEmpty())
        QuotaAlerts.evaluate(marks, snapshot(82.0)).let { marks = it.first; alerts = it.second }
        assertEquals(listOf(80), alerts.map { it.threshold })
        QuotaAlerts.evaluate(marks, snapshot(85.0)).let { marks = it.first; alerts = it.second }
        assertTrue("80% already sent for this window", alerts.isEmpty())
        QuotaAlerts.evaluate(marks, snapshot(97.0)).let { marks = it.first; alerts = it.second }
        assertEquals(listOf(95), alerts.map { it.threshold })
        assertEquals(setOf("Weekly"), marks.keys)
    }

    @Test
    fun aNewResetTimeStartsANewWindow() {
        val (marks, _) = QuotaAlerts.evaluate(emptyMap(), snapshot(96.0))
        val (_, again) = QuotaAlerts.evaluate(marks, snapshot(96.0, reset = 10_000_000L + 30 * 60_000))
        assertTrue("A small reset drift is the same window", again.isEmpty())
        val (_, next) = QuotaAlerts.evaluate(marks, snapshot(83.0, reset = 10_000_000L + 7 * 86_400_000L))
        assertEquals(listOf(80), next.map { it.threshold })
    }

    @Test
    fun usageFallingUnderHalfClearsTheMark() {
        val (marks, _) = QuotaAlerts.evaluate(emptyMap(), snapshot(90.0, reset = null))
        val (cleared, _) = QuotaAlerts.evaluate(marks, snapshot(10.0, reset = null))
        assertTrue(cleared.isEmpty())
    }

    @Test
    fun theFirstReadOnlySetsMarks() {
        val (marks, alerts) = QuotaAlerts.evaluate(emptyMap(), snapshot(99.0), notify = false)
        assertTrue(alerts.isEmpty())
        assertEquals(95, marks.getValue("Weekly").threshold)
    }
}
