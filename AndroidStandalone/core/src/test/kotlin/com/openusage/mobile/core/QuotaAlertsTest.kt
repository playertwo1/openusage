package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class QuotaAlertsTest {
    private fun snapshot(
        used: Double,
        reset: Long? = 10_000_000L,
    ) = UsageSnapshot(
        null,
        listOf(Metric("Weekly", used, resetsAtMillis = reset), Metric("Extra Usage", 99.0, unit = "usd")),
    )

    @Test
    fun firesEachRemainingThresholdOncePerWindow() {
        var (marks, alerts) = QuotaAlerts.evaluate(emptyMap(), snapshot(40.0))
        assertTrue("60% remaining is above every threshold", alerts.isEmpty())
        QuotaAlerts.evaluate(marks, snapshot(55.0)).let {
            marks = it.first
            alerts = it.second
        }
        assertEquals(listOf(50), alerts.map { it.threshold })
        QuotaAlerts.evaluate(marks, snapshot(58.0)).let {
            marks = it.first
            alerts = it.second
        }
        assertTrue("50% remaining was already sent for this window", alerts.isEmpty())
        QuotaAlerts.evaluate(marks, snapshot(92.0)).let {
            marks = it.first
            alerts = it.second
        }
        assertEquals("A jump sends only the lowest threshold crossed", listOf(10), alerts.map { it.threshold })
        assertEquals(setOf("Weekly"), marks.keys)
    }

    @Test
    fun aNewResetTimeStartsANewWindow() {
        val (marks, _) = QuotaAlerts.evaluate(emptyMap(), snapshot(96.0))
        val (_, again) = QuotaAlerts.evaluate(marks, snapshot(96.0, reset = 10_000_000L + 30 * 60_000))
        assertTrue("A small reset drift is the same window", again.isEmpty())
        val (_, next) = QuotaAlerts.evaluate(marks, snapshot(83.0, reset = 10_000_000L + 7 * 86_400_000L))
        assertEquals(listOf(20), next.map { it.threshold })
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
        assertEquals(10, marks.getValue("Weekly").threshold)
    }

    @Test
    fun marksSavedBeforeTheRemainingThresholdsAreMigrated() {
        // 0.1.0 stored "80% used" and "95% used" marks; they mean 20% and 10% remaining now.
        val legacy = mapOf("Weekly" to AlertMark(95, 10_000_000L))
        val (_, alerts) = QuotaAlerts.evaluate(legacy, snapshot(93.0))
        assertTrue("10% remaining was already sent as the old 95% mark", alerts.isEmpty())
    }

    @Test
    fun weeklyRenewalRemindsAt48And24HoursOnce() {
        val hour = 3_600_000L
        val reset = 100 * hour
        val weekly =
            UsageSnapshot(
                null,
                listOf(Metric("Weekly", 30.0, resetsAtMillis = reset), Metric("Session", 10.0, resetsAtMillis = reset)),
            )
        var (marks, reminders) = WeeklyRenewals.evaluate(emptyMap(), weekly, now = reset - 50 * hour)
        assertTrue(reminders.isEmpty())
        WeeklyRenewals.evaluate(marks, weekly, now = reset - 47 * hour).let {
            marks = it.first
            reminders = it.second
        }
        assertEquals(listOf(48), reminders.map { it.hoursBeforeReset })
        assertEquals("Only weekly windows get renewal reminders", listOf("Weekly"), reminders.map { it.metric.label })
        WeeklyRenewals.evaluate(marks, weekly, now = reset - 30 * hour).let {
            marks = it.first
            reminders = it.second
        }
        assertTrue(reminders.isEmpty())
        WeeklyRenewals.evaluate(marks, weekly, now = reset - 23 * hour).let {
            marks = it.first
            reminders = it.second
        }
        assertEquals(listOf(24), reminders.map { it.hoursBeforeReset })
    }

    @Test
    fun weeklyRenewalSkipsAMissed48HourReminderInsideTheLastDay() {
        val hour = 3_600_000L
        val weekly = UsageSnapshot(null, listOf(Metric("Weekly", 30.0, resetsAtMillis = 100 * hour)))
        val (_, reminders) = WeeklyRenewals.evaluate(emptyMap(), weekly, now = 90 * hour)
        assertEquals(listOf(24), reminders.map { it.hoursBeforeReset })
    }

    @Test
    fun weeklyRenewalIgnoresAResetTimeThatDriftsBetweenReads() {
        val hour = 3_600_000L
        val reset = 100 * hour

        fun read(drift: Long) = UsageSnapshot(null, listOf(Metric("Weekly", 30.0, resetsAtMillis = reset + drift)))
        var (marks, reminders) = WeeklyRenewals.evaluate(emptyMap(), read(0), now = reset - 23 * hour)
        assertEquals(listOf(24), reminders.map { it.hoursBeforeReset })
        listOf(1_234L, -800L, 59_000L).forEachIndexed { i, drift ->
            WeeklyRenewals.evaluate(marks, read(drift), now = reset - 22 * hour + i * 30 * 60_000L).let {
                marks =
                    it.first
                ; reminders = it.second
            }
            assertTrue("Drift of $drift ms must not repeat the reminder", reminders.isEmpty())
        }
    }
}
