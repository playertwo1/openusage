package com.openusage.mobile.ui

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.UsageForecastCalculator
import com.openusage.ui.CompanionTokens
import java.text.NumberFormat
import java.util.Locale
import kotlin.math.abs

@Composable
fun WeeklyUsageChart(
    account: Account,
    metric: Metric,
    now: Long,
    accent: androidx.compose.ui.graphics.Color,
) {
    val ptBr = Locale.forLanguageTag("pt-BR")
    val samples =
        account.usageHistory
            .mapNotNull { point ->
                val value =
                    point.metrics
                        .firstOrNull { it.label == metric.label }
                        ?.takeIf {
                            val oldReset = it.resetsAtMillis
                            val reset = metric.resetsAtMillis
                            if (oldReset == null || reset == null) oldReset == reset else abs(oldReset - reset) <= 3_600_000
                        }?.percent ?: return@mapNotNull null
                point.atMillis to value
            }.sortedBy { it.first }
    val forecast = UsageForecastCalculator.calculate(account.usageHistory, metric, now)
    val secondary = CompanionTokens.TextSecondary
    val message =
        when {
            samples.size < 2 -> "Coletando histórico · o gráfico aparece após novas leituras."
            forecast.dailyUsedPercent == null -> "Ainda não há observações suficientes para estimar o ritmo."
            forecast.predictedToLast == true -> "No ritmo atual, a cota deve durar até renovar."
            forecast.predictedToLast == false -> "No ritmo atual, a cota pode acabar antes de renovar."
            else -> "Ritmo médio: ${NumberFormat.getNumberInstance(ptBr).format(forecast.dailyUsedPercent)}% ao dia."
        }
    val exhaustionMessage =
        if (forecast.daysUntilExhausted != null && forecast.dailyUsedPercent != null) {
            "Previsão de esgotamento: ${String.format(ptBr, "%.1f", forecast.daysUntilExhausted)} dias."
        } else {
            null
        }
    val latestPercent = samples.lastOrNull()?.second ?: metric.percent
    val latestPercentText = latestPercent?.let { "${NumberFormat.getNumberInstance(ptBr).format(it)}%" }
    val chartSummary =
        buildString {
            if (samples.size < 2) {
                append("Gráfico de uso semanal coletando histórico.")
            } else {
                append("Gráfico de uso semanal com ${samples.size} leituras.")
            }
            if (latestPercentText != null) {
                append(" Uso atual: $latestPercentText.")
            }
            append(" $message")
            if (exhaustionMessage != null) {
                append(" $exhaustionMessage")
            }
        }

    Column(verticalArrangement = Arrangement.spacedBy(6.dp), modifier = Modifier.fillMaxWidth().padding(top = 12.dp)) {
        Text("Uso semanal", style = MaterialTheme.typography.titleSmall, color = CompanionTokens.TextPrimary)
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier = Modifier.height(92.dp),
                verticalArrangement = Arrangement.SpaceBetween,
                horizontalAlignment = Alignment.End,
            ) {
                Text("100%", style = MaterialTheme.typography.labelSmall, color = secondary)
                Text("50%", style = MaterialTheme.typography.labelSmall, color = secondary)
                Text("0%", style = MaterialTheme.typography.labelSmall, color = secondary)
            }
            Canvas(
                Modifier
                    .weight(1f)
                    .height(92.dp)
                    .clearAndSetSemantics { contentDescription = chartSummary },
            ) {
                val left = 2.dp.toPx()
                val right = size.width - 2.dp.toPx()
                val top = 6.dp.toPx()
                val bottom = size.height - 6.dp.toPx()
                val grid =
                    androidx.compose.ui.graphics.Color.Gray
                        .copy(alpha = .25f)
                for (fraction in listOf(0f, .5f, 1f)) {
                    val y = bottom - (bottom - top) * fraction
                    drawLine(grid, Offset(left, y), Offset(right, y), 1.dp.toPx())
                }
                if (samples.size >= 2) {
                    val first = samples.first().first.toDouble()
                    val span = (samples.last().first - samples.first().first).toDouble().coerceAtLeast(1.0)
                    val path = Path()
                    samples.forEachIndexed { index, sample ->
                        val x = left + (right - left) * ((sample.first - first) / span).toFloat()
                        val y = bottom - (bottom - top) * (sample.second / 100.0).toFloat()
                        if (index == 0) path.moveTo(x, y) else path.lineTo(x, y)
                        drawCircle(accent, 3.dp.toPx(), Offset(x, y))
                    }
                    drawPath(path, accent, style = Stroke(width = 2.dp.toPx()))
                }
            }
        }
        Text(message, style = MaterialTheme.typography.bodySmall, color = secondary)
        if (exhaustionMessage != null) {
            Text(exhaustionMessage, style = MaterialTheme.typography.bodySmall, color = secondary)
        }
    }
}
