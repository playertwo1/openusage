package com.openusage.mobile.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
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
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.HorizontalDivider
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
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.WeeklyRenewals
import com.openusage.ui.CompanionTokens
import com.openusage.ui.QuotaDotsIndicator
import com.openusage.ui.resolveProviderVisual

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun AccountCard(
    account: Account,
    now: Long,
    onRefresh: () -> Unit,
    onRemove: () -> Unit,
    isRefreshing: Boolean = false,
    onReauthenticate: () -> Unit = {},
) {
    var expanded by rememberSaveable(account.id) { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    val providerVisual = resolveProviderVisual(account.provider.name)
    val metrics = account.lastSnapshot?.metrics.orEmpty()
    val percentMetrics = metrics.filter { it.percent != null }
    val sessionMetric = percentMetrics.firstOrNull { !WeeklyRenewals.isWeekly(it.label) }
    val weeklyMetric =
        percentMetrics.firstOrNull { it.label == "Weekly" }
            ?: percentMetrics.firstOrNull { WeeklyRenewals.isWeekly(it.label) }
    val subtitle =
        when {
            account.lastError != null -> null
            metrics.isEmpty() -> "Nenhuma cota reportada"
            percentMetrics.isEmpty() -> "Sem percentual"
            else -> null
        }
    val errorColor = if (account.needsReauth) MaterialTheme.colorScheme.error else CompanionTokens.WarningAccent
    val hasCollapsedError = !expanded && (account.lastError != null || account.needsReauth)
    val hasQuotaLines = sessionMetric != null || weeklyMetric != null

    Column(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .defaultMinSize(minHeight = 64.dp)
                    .clickable(role = Role.Button) { expanded = !expanded }
                    .semantics { stateDescription = if (expanded) "Expandido" else "Recolhido" }
                    .padding(start = 16.dp, end = 4.dp, top = 6.dp, bottom = 12.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f).padding(end = 8.dp)) {
                    Text(account.label, style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextPrimary)
                    subtitle?.let {
                        Text(
                            it,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.TextSecondary,
                        )
                    }
                }
                if (isRefreshing) {
                    Box(
                        modifier = Modifier.size(CompanionTokens.MinTouchTarget),
                        contentAlignment = Alignment.Center,
                    ) {
                        CircularProgressIndicator(
                            modifier =
                                Modifier
                                    .size(24.dp)
                                    .semantics { contentDescription = "Atualizando conta" },
                            strokeWidth = 2.dp,
                        )
                    }
                } else {
                    OptionsMenu(
                        menu = menu,
                        onMenuChange = { menu = it },
                        onRefresh = onRefresh,
                        onReauthenticate = onReauthenticate,
                        onRemove = onRemove,
                    )
                }
            }
            if (hasCollapsedError) {
                account.lastError?.let { error ->
                    Text(
                        text = error,
                        style = MaterialTheme.typography.bodySmall,
                        color = errorColor,
                        maxLines = 2,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.fillMaxWidth().padding(end = 12.dp),
                    )
                }
                if (account.needsReauth) {
                    ReauthButton(
                        onClick = onReauthenticate,
                        modifier = Modifier.fillMaxWidth().padding(end = 12.dp, top = 4.dp),
                    )
                } else if (!isRefreshing) {
                    RetryButton(
                        onClick = onRefresh,
                        modifier = Modifier.fillMaxWidth().padding(end = 12.dp, top = 4.dp),
                    )
                }
                if (hasQuotaLines) {
                    HorizontalDivider(
                        modifier = Modifier.fillMaxWidth().padding(end = 12.dp, top = 4.dp, bottom = 2.dp),
                        thickness = 0.75.dp,
                        color = CompanionTokens.Divider.copy(alpha = 0.6f),
                    )
                }
            }
            sessionMetric?.let { QuotaLine("5h", it, providerVisual.accentColor) }
            weeklyMetric?.let { QuotaLine("Semanal", it, providerVisual.accentColor) }
            if (!expanded) {
                Text(
                    text = updatedText(account.lastUpdatedMillis, now),
                    style = MaterialTheme.typography.labelSmall,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.padding(end = 12.dp),
                )
            }
        }

        if (expanded) {
            Column(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, bottom = 14.dp)) {
                account.lastSnapshot?.plan?.takeIf(String::isNotBlank)?.let { plan ->
                    Text(
                        "Plano · $plan",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                    if (metrics.isNotEmpty()) Spacer(Modifier.height(12.dp))
                }
                if (metrics.isEmpty()) {
                    Text(
                        "Indisponível · Nenhuma cota reportada para esta conta.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = CompanionTokens.TextSecondary,
                    )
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
                    Text(it, style = MaterialTheme.typography.bodySmall, color = errorColor)
                }
                if (account.needsReauth) {
                    Spacer(Modifier.height(10.dp))
                    ReauthButton(
                        onClick = onReauthenticate,
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
                Spacer(Modifier.height(12.dp))
                Text(
                    updatedText(account.lastUpdatedMillis, now),
                    style = MaterialTheme.typography.labelSmall,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }
    }
}

@Composable
private fun RetryButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    FilledTonalButton(
        onClick = onClick,
        modifier = modifier.defaultMinSize(minHeight = CompanionTokens.MinTouchTarget),
        shape = CircleShape,
        colors =
            ButtonDefaults.filledTonalButtonColors(
                containerColor = CompanionTokens.ActionAccent.copy(alpha = 0.16f),
                contentColor = CompanionTokens.ActionAccent,
            ),
    ) {
        Text(
            text = "Tentar novamente",
            style = MaterialTheme.typography.labelLarge,
        )
    }
}

@Composable
private fun ReauthButton(
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    FilledTonalButton(
        onClick = onClick,
        modifier = modifier.defaultMinSize(minHeight = CompanionTokens.MinTouchTarget),
        shape = CircleShape,
        colors =
            ButtonDefaults.filledTonalButtonColors(
                containerColor = CompanionTokens.ActionAccent.copy(alpha = 0.16f),
                contentColor = CompanionTokens.ActionAccent,
            ),
    ) {
        Text(
            text = "Entrar de novo",
            style = MaterialTheme.typography.labelLarge,
        )
    }
}

private fun isWeeklyMetric(metric: Metric): Boolean = metric.percent != null && WeeklyRenewals.isWeekly(metric.label)

/** One quota window on the collapsed row: short label, ten dots and the used percentage. */
@Composable
private fun QuotaLine(
    label: String,
    metric: Metric,
    accentColor: androidx.compose.ui.graphics.Color,
) {
    val used = metric.percent ?: return
    val warning = used >= 80
    val fontScale = LocalDensity.current.fontScale
    BoxWithConstraints(modifier = Modifier.fillMaxWidth().padding(end = 12.dp)) {
        val useStackedLayout = maxWidth < 340.dp || fontScale >= 1.3f
        if (useStackedLayout) {
            Column(
                modifier = Modifier.fillMaxWidth(),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        label,
                        style = MaterialTheme.typography.labelMedium,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.weight(1f).padding(end = 8.dp),
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            formatPercentExact(used),
                            style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                            color = if (warning) CompanionTokens.WarningAccent else CompanionTokens.TextPrimary,
                        )
                        Text(
                            " usado",
                            style = MaterialTheme.typography.labelMedium,
                            color = CompanionTokens.TextSecondary,
                        )
                    }
                }
                QuotaDotsIndicator(used, false, accentColor)
            }
        } else {
            Row(
                Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    label,
                    style = MaterialTheme.typography.labelMedium,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.width(64.dp),
                )
                QuotaDotsIndicator(used, false, accentColor)
                Spacer(Modifier.weight(1f))
                Text(
                    formatPercentExact(used),
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                    color = if (warning) CompanionTokens.WarningAccent else CompanionTokens.TextPrimary,
                )
                Text(
                    " usado",
                    style = MaterialTheme.typography.labelMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }
    }
}

@Composable
private fun OptionsMenu(
    menu: Boolean,
    onMenuChange: (Boolean) -> Unit,
    onRefresh: () -> Unit,
    onReauthenticate: () -> Unit,
    onRemove: () -> Unit,
) {
    Box {
        IconButton(onClick = { onMenuChange(true) }) { Icon(Icons.Filled.MoreVert, "Opções da conta") }
        DropdownMenu(expanded = menu, onDismissRequest = { onMenuChange(false) }) {
            DropdownMenuItem(text = { Text("Atualizar") }, onClick = {
                onMenuChange(false)
                onRefresh()
            })
            DropdownMenuItem(text = { Text("Entrar de novo") }, onClick = {
                onMenuChange(false)
                onReauthenticate()
            })
            DropdownMenuItem(text = { Text("Remover conta") }, onClick = {
                onMenuChange(false)
                onRemove()
            })
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun MetricDetail(
    metric: Metric,
    now: Long,
    accentColor: androidx.compose.ui.graphics.Color,
) {
    val percent = metric.percent
    Column(verticalArrangement = Arrangement.spacedBy(7.dp)) {
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                metricLabel(metric.label),
                style = MaterialTheme.typography.bodyLarge,
                color = CompanionTokens.TextPrimary,
            )
            Text(
                metricValue(metric),
                style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                color = CompanionTokens.TextPrimary,
            )
        }
        percent?.let {
            LinearProgressIndicator(
                progress = { (it / 100).toFloat() },
                modifier = Modifier.fillMaxWidth(),
                color =
                    when {
                        it >= 90 -> MaterialTheme.colorScheme.error
                        it >= 70 -> CompanionTokens.WarningAccent
                        else -> accentColor
                    },
                drawStopIndicator = {},
            )
        }
        Text(
            resetText(metric.resetsAtMillis, now) ?: "Sem previsão de renovação",
            style = MaterialTheme.typography.bodySmall,
            color = CompanionTokens.TextSecondary,
        )
    }
}

private fun formatPercentExact(value: Double): String = "${java.text.NumberFormat.getNumberInstance(java.util.Locale.forLanguageTag("pt-BR")).format(value)}%"

@Composable
fun RemoveDialog(
    account: Account,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Remover conta?") },
        text = { Text("O login de ${account.provider.displayName} (${account.label}) será apagado deste aparelho.") },
        confirmButton = { TextButton(onClick = onConfirm) { Text("Remover") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancelar") } },
    )
}
