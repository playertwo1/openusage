package com.openusage.mobile.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.UsageForecastCalculator
import java.text.NumberFormat
import java.util.Locale
import kotlin.math.abs

private const val SEVEN_DAYS_MILLIS = 7L * 24 * 60 * 60 * 1000

@Composable
fun WeeklyUsageChart(
    account: Account,
    metric: Metric,
    now: Long,
    accent: Color,
) {
    val palette = LocalMobilePalette.current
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
    val secondary = palette.textSecondary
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
    val badgeLabel =
        when {
            samples.size < 2 -> "Coletando"
            forecast.predictedToLast == true -> "Dentro do ritmo"
            forecast.predictedToLast == false -> "Acima do ritmo"
            else -> "Ritmo semanal"
        }
    val badgeColor =
        when {
            samples.size < 2 -> palette.textSecondary
            forecast.predictedToLast == true -> palette.success
            forecast.predictedToLast == false -> palette.warning
            else -> accent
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

    Surface(
        modifier = Modifier.fillMaxWidth().padding(top = 14.dp),
        shape = RoundedCornerShape(16.dp),
        color = palette.cardRaised,
        border = BorderStroke(1.dp, palette.border),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "Ritmo semanal",
                    style = MaterialTheme.typography.titleSmall.copy(fontWeight = FontWeight.Bold),
                    color = palette.textPrimary,
                )
                Surface(
                    shape = CircleShape,
                    color = badgeColor.copy(alpha = 0.16f),
                ) {
                    Text(
                        text = badgeLabel,
                        style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp, fontWeight = FontWeight.SemiBold),
                        color = badgeColor,
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier = Modifier.height(98.dp),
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
                        .height(98.dp)
                        .clearAndSetSemantics { contentDescription = chartSummary },
                ) {
                    val left = 4.dp.toPx()
                    val right = size.width - 4.dp.toPx()
                    val top = 8.dp.toPx()
                    val bottom = size.height - 8.dp.toPx()
                    val plotWidth = (right - left).coerceAtLeast(1f)
                    val plotHeight = (bottom - top).coerceAtLeast(1f)
                    val gridColor = palette.divider

                    for (fraction in listOf(0f, 0.5f, 1f)) {
                        val y = bottom - plotHeight * fraction
                        drawLine(gridColor, Offset(left, y), Offset(right, y), 1.dp.toPx())
                    }

                    // Dashed expected linear pace reference across the 7-day window.
                    drawLine(
                        color = secondary.copy(alpha = 0.45f),
                        start = Offset(left, bottom),
                        end = Offset(right, top),
                        strokeWidth = 1.2.dp.toPx(),
                        pathEffect = PathEffect.dashPathEffect(floatArrayOf(8f, 6f)),
                    )

                    if (samples.size >= 2) {
                        val resetMillis = metric.resetsAtMillis
                        val windowStart =
                            if (resetMillis != null) {
                                (resetMillis - SEVEN_DAYS_MILLIS).toDouble()
                            } else {
                                samples.first().first.toDouble()
                            }
                        val windowSpan =
                            if (resetMillis != null) {
                                SEVEN_DAYS_MILLIS.toDouble()
                            } else {
                                (samples.last().first - samples.first().first).toDouble().coerceAtLeast(1.0)
                            }
                        val coords =
                            samples.map { (timestamp, value) ->
                                val xFrac = ((timestamp - windowStart) / windowSpan).toFloat().coerceIn(0f, 1f)
                                val yFrac = (value / 100.0).toFloat().coerceIn(0f, 1f)
                                Offset(left + plotWidth * xFrac, bottom - plotHeight * yFrac)
                            }

                        val linePath =
                            Path().apply {
                                moveTo(coords.first().x, coords.first().y)
                                for (i in 1 until coords.size) {
                                    val prev = coords[i - 1]
                                    val curr = coords[i]
                                    val midX = (prev.x + curr.x) / 2f
                                    cubicTo(midX, prev.y, midX, curr.y, curr.x, curr.y)
                                }
                            }
                        val areaPath =
                            Path().apply {
                                addPath(linePath)
                                lineTo(coords.last().x, bottom)
                                lineTo(coords.first().x, bottom)
                                close()
                            }
                        drawPath(
                            path = areaPath,
                            brush =
                                Brush.verticalGradient(
                                    colors = listOf(accent.copy(alpha = 0.28f), accent.copy(alpha = 0.01f)),
                                    startY = top,
                                    endY = bottom,
                                ),
                        )

                        // Projection line from the latest sample toward renewal or exhaustion.
                        val dailyRate = forecast.dailyUsedPercent
                        val lastPoint = coords.last()
                        val lastPercentVal = samples.last().second
                        if (dailyRate != null && dailyRate > 0.0 && resetMillis != null && resetMillis > now) {
                            val daysLeft = ((resetMillis - now).toDouble() / (24.0 * 3_600_000.0)).coerceAtLeast(0.0)
                            val projectedEndPercent = lastPercentVal + dailyRate * daysLeft
                            val projectionColor = if (forecast.predictedToLast == false) palette.warning else accent
                            val targetPoint =
                                if (projectedEndPercent > 100.0) {
                                    val daysToFull = (100.0 - lastPercentVal) / dailyRate
                                    val endMillis = now + (daysToFull * 24.0 * 3_600_000.0)
                                    val xFrac = ((endMillis - windowStart) / windowSpan).toFloat().coerceIn(0f, 1f)
                                    Offset(left + plotWidth * xFrac, top)
                                } else {
                                    val yFrac = (projectedEndPercent / 100.0).toFloat().coerceIn(0f, 1f)
                                    Offset(right, bottom - plotHeight * yFrac)
                                }
                            drawLine(
                                color = projectionColor.copy(alpha = 0.85f),
                                start = lastPoint,
                                end = targetPoint,
                                strokeWidth = 1.75.dp.toPx(),
                                pathEffect = PathEffect.dashPathEffect(floatArrayOf(7f, 6f)),
                                cap = StrokeCap.Round,
                            )
                            if (projectedEndPercent > 100.0) {
                                drawCircle(palette.cardRaised, 4.dp.toPx(), targetPoint)
                                drawCircle(palette.danger, 4.dp.toPx(), targetPoint, style = Stroke(width = 1.75.dp.toPx()))
                            }
                        }

                        drawPath(
                            path = linePath,
                            color = accent,
                            style = Stroke(width = 2.4.dp.toPx(), cap = StrokeCap.Round),
                        )

                        // Highlight latest sample point with a soft halo.
                        drawCircle(accent.copy(alpha = 0.22f), 6.5.dp.toPx(), lastPoint)
                        drawCircle(accent, 3.5.dp.toPx(), lastPoint)
                        drawCircle(palette.cardRaised, 1.5.dp.toPx(), lastPoint)
                    }
                }
            }

            HorizontalDivider(thickness = 0.75.dp, color = palette.divider)

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(message, style = MaterialTheme.typography.bodySmall, color = secondary)
                    if (exhaustionMessage != null) {
                        Text(exhaustionMessage, style = MaterialTheme.typography.bodySmall, color = secondary)
                    }
                }
                forecast.dailyUsedPercent?.let { daily ->
                    Text(
                        text = "${NumberFormat.getNumberInstance(ptBr).format(daily.toInt())}%/dia",
                        style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
                        color = palette.textPrimary,
                        modifier = Modifier.padding(start = 8.dp),
                    )
                }
            }
        }
    }
}
