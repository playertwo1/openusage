package com.openusage.mobile

import com.openusage.mobile.core.Metric
import com.openusage.mobile.ui.metricLabel
import com.openusage.mobile.ui.metricValue
import com.openusage.mobile.ui.resetText
import com.openusage.mobile.ui.updatedText
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class FormatTest {
    @Test
    fun formatsValuesInPortuguese() {
        assertEquals("42% usado", metricValue(Metric("Session", 42.4)))
        assertEquals("$12.50 de $50.00", metricValue(Metric("Extra Usage", 12.5, 50.0, "usd")))
        assertEquals("1 disponível", metricValue(Metric("Limit Resets", 1.0, unit = "resets")))
        assertEquals("Desativado", metricValue(Metric("Extra Usage", 0.0, unit = "count", text = "Desativado")))
        assertEquals("Semanal", metricLabel("Weekly"))
        assertEquals("Gemini 5h", metricLabel("Gemini 5h"))
    }

    @Test
    fun formatsTimes() {
        val minute = 60_000L
        assertNull(resetText(null, 0))
        assertEquals("renova agora", resetText(30_000, 0))
        assertEquals("renova em 45min", resetText(45 * minute, 0))
        assertEquals("renova em 2h 5min", resetText(125 * minute, 0))
        assertEquals("renova em 3d 4h", resetText((3 * 1440 + 4 * 60) * minute, 0))
        assertEquals("Atualizado há 5 min", updatedText(0, 5 * minute))
    }
}
