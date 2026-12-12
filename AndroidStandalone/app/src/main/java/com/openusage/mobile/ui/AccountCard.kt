package com.openusage.mobile.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun AccountCard(account: Account, now: Long, onRefresh: () -> Unit, onRemove: () -> Unit) {
    var expanded by rememberSaveable(account.id) { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    val providerVisual = resolveProviderVisual(account.provider.name)
    val metrics = account.lastSnapshot?.metrics.orEmpty()
    val summaryMetric = metrics.firstOrNull { it.percent != null }
    val usedPercent = summaryMetric?.percent
    val unavailable = usedPercent == null
    val warning = (usedPercent ?: 0.0) >= 80
    val exactValue = usedPercent?.let(::formatPercentExact) ?: "—"
    val subtitle = when {
        account.lastError != null -> "Última leitura com erro"
        metrics.isEmpty() -> "Nenhuma cota reportada"
        else -> metricLabel(summaryMetric?.label ?: metrics.first().label)
    }

    Column(modifier = Modifier.fillMaxWidth()) {
        BoxWithConstraints(
            modifier = Modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = 64.dp)
                .clickable(role = Role.Button) { expanded = !expanded }
                .semantics { stateDescription = if (expanded) "Expandido" else "Recolhido" }
                .padding(start = 16.dp, end = 4.dp, top = 8.dp, bottom = 8.dp),
        ) {
            val stacked = maxWidth < 340.dp || LocalDensity.current.fontScale >= 1.3f
            if (stacked) {
                Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(1f)) {
                            Text(account.label, style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextPrimary)
                            Text(subtitle, style = MaterialTheme.typography.bodySmall, color = CompanionTokens.TextSecondary)
                        }
                        Text(exactValue, style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold), color = CompanionTokens.TextPrimary)
                        OptionsMenu(menu = menu, onMenuChange = { menu = it }, onRefresh = onRefresh, onRemove = onRemove)
                    }
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalAlignment = Alignment.CenterVertically) {
                        QuotaDotsIndicator(usedPercent, unavailable, providerVisual.accentColor)
                        Text(if (unavailable) "Sem percentual" else if (warning) "Atenção" else "usado",
                            style = MaterialTheme.typography.labelMedium,
                            color = if (warning) CompanionTokens.WarningAccent else CompanionTokens.TextSecondary)
                    }
                }
            } else {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Column(Modifier.weight(1f).padding(end = 12.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(account.label, style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextPrimary)
                        Text(subtitle, style = MaterialTheme.typography.bodySmall, color = CompanionTokens.TextSecondary)
                    }
                    QuotaDotsIndicator(usedPercent, unavailable, providerVisual.accentColor)
                    Spacer(Modifier.width(10.dp))
                    Column(horizontalAlignment = Alignment.End) {
                        Text(exactValue, style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold), color = CompanionTokens.TextPrimary)
                        Text(if (unavailable) "Sem percentual" else if (warning) "Atenção" else "usado",
                            style = MaterialTheme.typography.labelMedium,
                            color = if (warning) CompanionTokens.WarningAccent else CompanionTokens.TextSecondary)
                    }
                    OptionsMenu(menu = menu, onMenuChange = { menu = it }, onRefresh = onRefresh, onRemove = onRemove)
                }
            }
        }

        if (expanded) {
            Column(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, bottom = 14.dp)) {
                account.lastSnapshot?.plan?.takeIf(String::isNotBlank)?.let { plan ->
                    Text("Plano · $plan", style = MaterialTheme.typography.bodySmall, color = CompanionTokens.TextSecondary)
                    if (metrics.isNotEmpty()) Spacer(Modifier.height(12.dp))
                }
                if (metrics.isEmpty()) {
                    Text("Indisponível · Nenhuma cota reportada para esta conta.", style = MaterialTheme.typography.bodyMedium, color = CompanionTokens.TextSecondary)
                } else {
                    Column(verticalArrangement = Arrangement.spacedBy(14.dp)) {
                        metrics.forEach { MetricDetail(it, now, providerVisual.accentColor) }
                    }
                    metrics.filter(::isWeeklyMetric).forEach {
                        WeeklyUsageChart(account, it, now, providerVisual.accentColor)
                    }
                }
                account.lastError?.let {
                    Spacer(Modifier.height(10.dp))
                    Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
                }
                Spacer(Modifier.height(12.dp))
                Text(updatedText(account.lastUpdatedMillis, now), style = MaterialTheme.typography.labelSmall, color = CompanionTokens.TextSecondary)
            }
        }
    }
}

private fun isWeeklyMetric(metric: Metric): Boolean {
    val label = metric.label.lowercase(java.util.Locale.ROOT)
    return listOf("weekly", "week", "sonnet", "fable", "gemini", "argon").any(label::contains)
}

@Composable
private fun OptionsMenu(menu: Boolean, onMenuChange: (Boolean) -> Unit, onRefresh: () -> Unit, onRemove: () -> Unit) {
    IconButton(onClick = { onMenuChange(true) }) { Icon(Icons.Filled.MoreVert, "Opções da conta") }
    DropdownMenu(expanded = menu, onDismissRequest = { onMenuChange(false) }) {
        DropdownMenuItem(text = { Text("Atualizar") }, onClick = { onMenuChange(false); onRefresh() })
        DropdownMenuItem(text = { Text("Remover conta") }, onClick = { onMenuChange(false); onRemove() })
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun MetricDetail(metric: Metric, now: Long, accentColor: androidx.compose.ui.graphics.Color) {
    val percent = metric.percent
    Column(verticalArrangement = Arrangement.spacedBy(7.dp)) {
        FlowRow(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween, verticalArrangement = Arrangement.spacedBy(4.dp)) {
            Text(metricLabel(metric.label), style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextPrimary)
            Text(metricValue(metric), style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold), color = CompanionTokens.TextPrimary)
        }
        percent?.let {
            QuotaDotsIndicator(it, false, accentColor, dotDiameter = 6.dp, dotSpacing = 7.dp)
            LinearProgressIndicator(
                progress = { (it / 100).toFloat() },
                modifier = Modifier.fillMaxWidth(),
                color = when { it >= 90 -> MaterialTheme.colorScheme.error; it >= 70 -> CompanionTokens.WarningAccent; else -> accentColor },
                drawStopIndicator = {},
            )
        }
        Text(resetText(metric.resetsAtMillis, now) ?: "Sem previsão de renovação", style = MaterialTheme.typography.bodySmall, color = CompanionTokens.TextSecondary)
    }
}

private fun formatPercentExact(value: Double): String = "${java.text.NumberFormat.getNumberInstance(java.util.Locale.forLanguageTag("pt-BR")).format(value)}%"

@Composable
fun RemoveDialog(account: Account, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Remover conta?") },
        text = { Text("O login de ${account.provider.displayName} (${account.label}) será apagado deste aparelho.") },
        confirmButton = { TextButton(onClick = onConfirm) { Text("Remover") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancelar") } },
    )
}
