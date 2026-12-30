package com.openusage.mobile.ui

import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.WeeklyRenewals
import java.text.NumberFormat
import java.util.Locale
import kotlin.math.roundToInt

private val ptBr: Locale = Locale.forLanguageTag("pt-BR")
private const val FIVE_HOURS_MILLIS = 5L * 60 * 60 * 1000
private const val SEVEN_DAYS_MILLIS = 7L * 24 * 60 * 60 * 1000

fun formatPercent(value: Double): String = "${value.roundToInt()}%"

/** Expected utilization percentage elapsed in a known quota window, or null when unpaced/out of range. */
fun expectedPacePercent(
    metric: Metric,
    now: Long,
): Double? {
    val resetsAt = metric.resetsAtMillis ?: return null
    val windowMillis =
        when {
            WeeklyRenewals.isWeekly(metric.label) -> SEVEN_DAYS_MILLIS
            metric.label == "Session" || metric.label == "Spark" || metric.label.endsWith("5h") -> FIVE_HOURS_MILLIS
            else -> return null
        }
    val remaining = resetsAt - now
    val elapsed = windowMillis - remaining
    if (elapsed <= 0L || elapsed >= windowMillis) return null
    return (elapsed.toDouble() / windowMillis.toDouble()) * 100.0
}

/** Provider metric names in Portuguese; unknown names pass through unchanged. */
fun metricLabel(label: String): String =
    when (label) {
        "Session" -> "Sessão (5h)"
        "Weekly" -> "Semanal"
        "Sonnet" -> "Sonnet semanal"
        "Fable" -> "Fable semanal"
        "Extra Usage" -> "Uso extra"
        "Limit Resets" -> "Resets de limite"
        "Spark" -> "Spark (5h)"
        "Spark Weekly" -> "Spark semanal"
        "Gemini" -> "Gemini semanal"
        "Argon" -> "Argon semanal"
        "Claude Weekly" -> "Claude semanal"
        else -> label
    }

fun signInHint(provider: Provider): String =
    when (provider) {
        Provider.CODEX -> "Código de dispositivo ou login pelo navegador"
        Provider.CLAUDE -> "Login do claude.ai no navegador"
        Provider.ANTIGRAVITY -> "Login do Google no navegador"
        Provider.GROK -> "Código de dispositivo da xAI"
    }

private fun usd(value: Double): String = NumberFormat.getCurrencyInstance(Locale.US).format(value)

fun metricValue(metric: Metric): String {
    metric.text?.let { return it }
    return when (metric.unit) {
        "percent" -> "${metric.value.roundToInt()}% usado"
        "usd" -> metric.limit?.let { "${usd(metric.value)} de ${usd(it)}" } ?: usd(metric.value)
        "credits" -> "${NumberFormat.getIntegerInstance(ptBr).format(metric.value)} créditos"
        "resets" -> metric.value.roundToInt().let { if (it == 1) "1 disponível" else "$it disponíveis" }
        else -> NumberFormat.getNumberInstance(ptBr).format(metric.value)
    }
}

/** "2h 10min", "3d 4h", or "agora". */
fun resetSpanText(
    resetsAt: Long?,
    now: Long,
): String? {
    resetsAt ?: return null
    val minutes = ((resetsAt - now) / 60_000).coerceAtLeast(0)
    if (minutes < 1) return "agora"
    val days = minutes / 1440
    val hours = (minutes % 1440) / 60
    val mins = minutes % 60
    return when {
        days > 0 -> "${days}d ${hours}h"
        hours > 0 -> "${hours}h ${mins}min"
        else -> "${mins}min"
    }
}

/** "renova em 2h 10min", "renova em 3d 4h". */
fun resetText(
    resetsAt: Long?,
    now: Long,
): String? {
    val span = resetSpanText(resetsAt, now) ?: return null
    return if (span == "agora") "renova agora" else "renova em $span"
}

fun updatedText(
    updatedAt: Long?,
    now: Long,
): String {
    updatedAt ?: return "Ainda não atualizado"
    val minutes = ((now - updatedAt) / 60_000).coerceAtLeast(0)
    return when {
        minutes < 1 -> "Atualizado agora"
        minutes < 60 -> "Atualizado há $minutes min"
        minutes < 1440 -> "Atualizado há ${minutes / 60} h"
        else -> "Atualizado há ${minutes / 1440} d"
    }
}
