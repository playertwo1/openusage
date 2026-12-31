package com.openusage.mobile.ui

import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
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
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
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
import androidx.compose.material3.Surface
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.WeeklyRenewals
import com.openusage.ui.CompanionTokens
import com.openusage.ui.QuotaDotsIndicator
import kotlin.math.roundToInt

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun AccountCard(
    account: Account,
    now: Long,
    onRefresh: () -> Unit,
    onRemove: () -> Unit,
    isRefreshing: Boolean = false,
    onReauthenticate: () -> Unit = {},
    ordinal: Int? = null,
) {
    val palette = LocalMobilePalette.current
    var expanded by rememberSaveable(account.id) { mutableStateOf(false) }
    var menu by remember { mutableStateOf(false) }
    val accentColor = palette.providerAccent(account.provider)
    val metrics = account.lastSnapshot?.metrics.orEmpty()
    val percentMetrics = metrics.filter { it.percent != null }
    val sessionMetric = percentMetrics.firstOrNull { !WeeklyRenewals.isWeekly(it.label) }
    val weeklyMetric =
        percentMetrics.firstOrNull { it.label == "Weekly" }
            ?: percentMetrics.firstOrNull { WeeklyRenewals.isWeekly(it.label) }
    val planBadge = account.lastSnapshot?.plan?.takeIf(String::isNotBlank)
    val subtitle =
        when {
            account.lastError != null -> null
            metrics.isEmpty() -> "Nenhuma cota reportada"
            percentMetrics.isEmpty() -> "Sem percentual"
            else -> null
        }
    val errorColor = if (account.needsReauth) palette.danger else palette.warning
    val hasCollapsedError = !expanded && (account.lastError != null || account.needsReauth)

    Column(modifier = Modifier.fillMaxWidth().animateContentSize()) {
        Column(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .defaultMinSize(minHeight = 64.dp)
                    .clickable(role = Role.Button) { expanded = !expanded }
                    .semantics { stateDescription = if (expanded) "Expandido" else "Recolhido" }
                    .padding(start = 16.dp, end = 4.dp, top = 8.dp, bottom = 12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f).padding(end = 6.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        if (ordinal != null) {
                            Surface(
                                shape = RoundedCornerShape(6.dp),
                                color = accentColor.copy(alpha = 0.16f),
                                modifier = Modifier.size(20.dp),
                            ) {
                                Box(contentAlignment = Alignment.Center) {
                                    Text(
                                        text = "$ordinal",
                                        style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                                        color = accentColor,
                                    )
                                }
                            }
                        }
                        Text(
                            text = account.label,
                            style = MaterialTheme.typography.bodyLarge.copy(fontSize = 15.sp),
                            color = palette.textPrimary,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                            modifier = Modifier.weight(1f, fill = false),
                        )
                        if (planBadge != null) {
                            Surface(
                                shape = RoundedCornerShape(6.dp),
                                color = palette.cardRaised,
                                border = BorderStroke(1.dp, accentColor.copy(alpha = 0.25f)),
                            ) {
                                Text(
                                    text = planBadge,
                                    style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp, fontWeight = FontWeight.SemiBold),
                                    color = accentColor,
                                    maxLines = 1,
                                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                                )
                            }
                        }
                    }
                    subtitle?.let {
                        Text(
                            text = it,
                            style = MaterialTheme.typography.bodySmall,
                            color = palette.textSecondary,
                        )
                    }
                }
                Surface(
                    shape = CircleShape,
                    color = palette.cardRaised,
                    modifier = Modifier.size(26.dp),
                ) {
                    Box(contentAlignment = Alignment.Center) {
                        Icon(
                            imageVector = if (expanded) Icons.Filled.KeyboardArrowUp else Icons.Filled.KeyboardArrowDown,
                            contentDescription = null,
                            tint = palette.textSecondary,
                            modifier = Modifier.size(18.dp),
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
                            color = palette.accent,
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
                ErrorActionBlock(
                    lastError = account.lastError,
                    needsReauth = account.needsReauth,
                    isRefreshing = isRefreshing,
                    errorColor = errorColor,
                    onRefresh = onRefresh,
                    onReauthenticate = onReauthenticate,
                    maxLines = 2,
                    modifier = Modifier.fillMaxWidth().padding(end = 12.dp),
                )
            }
            if (!expanded) {
                sessionMetric?.let { QuotaLine("5h", it, now, accentColor) }
                weeklyMetric?.let { QuotaLine("Semanal", it, now, accentColor) }
                Text(
                    text = updatedText(account.lastUpdatedMillis, now),
                    style = MaterialTheme.typography.labelSmall,
                    color = palette.textSecondary,
                    modifier = Modifier.padding(end = 12.dp),
                )
            }
        }

        if (expanded) {
            HorizontalDivider(
                modifier = Modifier.padding(horizontal = 16.dp),
                thickness = 0.75.dp,
                color = palette.divider,
            )
            Column(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 14.dp)) {
                if (metrics.isEmpty()) {
                    Text(
                        "Indisponível · Nenhuma cota reportada para esta conta.",
                        style = MaterialTheme.typography.bodyMedium,
                        color = palette.textSecondary,
                    )
                } else {
                    Column(verticalArrangement = Arrangement.spacedBy(14.dp)) {
                        metrics.forEach { MetricDetail(it, now, accentColor) }
                    }
                    metrics.filter(::isWeeklyMetric).forEach {
                        WeeklyUsageChart(account, it, now, accentColor)
                    }
                }
                if (account.lastError != null || account.needsReauth) {
                    Spacer(Modifier.height(12.dp))
                    ErrorActionBlock(
                        lastError = account.lastError,
                        needsReauth = account.needsReauth,
                        isRefreshing = isRefreshing,
                        errorColor = errorColor,
                        onRefresh = onRefresh,
                        onReauthenticate = onReauthenticate,
                        maxLines = Int.MAX_VALUE,
                        modifier = Modifier.fillMaxWidth(),
                    )
                }
                Spacer(Modifier.height(12.dp))
                Text(
                    text = updatedText(account.lastUpdatedMillis, now),
                    style = MaterialTheme.typography.labelSmall,
                    color = palette.textSecondary,
                )
            }
        }
    }
}

@Composable
private fun ErrorActionBlock(
    lastError: String?,
    needsReauth: Boolean,
    isRefreshing: Boolean,
    errorColor: Color,
    onRefresh: () -> Unit,
    onReauthenticate: () -> Unit,
    maxLines: Int,
    modifier: Modifier = Modifier,
) {
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(14.dp),
        color = errorColor.copy(alpha = 0.11f),
        border = BorderStroke(1.dp, errorColor.copy(alpha = 0.28f)),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(12.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            lastError?.let { error ->
                Text(
                    text = error,
                    style = MaterialTheme.typography.bodySmall,
                    color = errorColor,
                    maxLines = maxLines,
                    overflow = if (maxLines < Int.MAX_VALUE) TextOverflow.Ellipsis else TextOverflow.Clip,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
            if (needsReauth) {
                ActionPillButton(
                    label = "Entrar de novo",
                    tone = errorColor,
                    onClick = onReauthenticate,
                    modifier = Modifier.fillMaxWidth(),
                )
            } else if (!isRefreshing) {
                ActionPillButton(
                    label = "Tentar novamente",
                    tone = errorColor,
                    onClick = onRefresh,
                    modifier = Modifier.fillMaxWidth(),
                )
            }
        }
    }
}

@Composable
private fun ActionPillButton(
    label: String,
    tone: Color,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
) {
    FilledTonalButton(
        onClick = onClick,
        modifier = modifier.defaultMinSize(minHeight = CompanionTokens.MinTouchTarget),
        shape = CircleShape,
        colors =
            ButtonDefaults.filledTonalButtonColors(
                containerColor = tone.copy(alpha = 0.18f),
                contentColor = tone,
            ),
    ) {
        Text(
            text = label,
            style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.SemiBold),
        )
    }
}

private fun isWeeklyMetric(metric: Metric): Boolean = metric.percent != null && WeeklyRenewals.isWeekly(metric.label)

/** One quota window on the collapsed row: short label, ten dots, used percentage, and reset countdown. */
@Composable
private fun QuotaLine(
    label: String,
    metric: Metric,
    now: Long,
    accentColor: Color,
) {
    val palette = LocalMobilePalette.current
    val used = metric.percent ?: return
    val expected = expectedPacePercent(metric, now)
    val resetSpan = resetSpanText(metric.resetsAtMillis, now)
    val severity = metricSeverity(used)
    val dotFillColor =
        when (severity) {
            AccountSeverity.CRITICAL -> palette.danger
            AccountSeverity.WARNING -> palette.warning
            AccountSeverity.HEALTHY -> accentColor
        }
    val valueColor =
        when (severity) {
            AccountSeverity.CRITICAL -> palette.danger
            AccountSeverity.WARNING -> palette.warning
            AccountSeverity.HEALTHY -> palette.textPrimary
        }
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
                        text = label,
                        style = MaterialTheme.typography.labelMedium,
                        color = palette.textSecondary,
                        modifier = Modifier.weight(1f).padding(end = 8.dp),
                    )
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(
                            text = formatPercent(used),
                            style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                            color = valueColor,
                        )
                        Text(
                            text = resetSpan?.let { " · $it" } ?: " usado",
                            style = MaterialTheme.typography.labelMedium,
                            color = palette.textSecondary,
                        )
                    }
                }
                QuotaDotsIndicator(
                    usedPercent = used,
                    isUnavailable = false,
                    fillColor = dotFillColor,
                    dotDiameter = 7.dp,
                    dotSpacing = 5.dp,
                    expectedPercent = expected,
                    trackColor = palette.track,
                    haloColor = palette.card,
                    tickColor = palette.textPrimary,
                )
            }
        } else {
            Row(
                Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = label,
                    style = MaterialTheme.typography.labelMedium,
                    color = palette.textSecondary,
                    modifier = Modifier.width(60.dp),
                )
                QuotaDotsIndicator(
                    usedPercent = used,
                    isUnavailable = false,
                    fillColor = dotFillColor,
                    dotDiameter = 7.dp,
                    dotSpacing = 5.dp,
                    expectedPercent = expected,
                    trackColor = palette.track,
                    haloColor = palette.card,
                    tickColor = palette.textPrimary,
                )
                Spacer(Modifier.weight(1f))
                Text(
                    text = formatPercent(used),
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold, fontSize = 15.sp),
                    color = valueColor,
                )
                Text(
                    text = resetSpan?.let { " · $it" } ?: " usado",
                    style = MaterialTheme.typography.labelSmall,
                    color = palette.textSecondary,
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
    val palette = LocalMobilePalette.current
    Box {
        IconButton(onClick = { onMenuChange(true) }) {
            Icon(Icons.Filled.MoreVert, "Opções da conta", tint = palette.textSecondary)
        }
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
    accentColor: Color,
) {
    val palette = LocalMobilePalette.current
    val percent = metric.percent
    if (percent == null) {
        Surface(
            shape = RoundedCornerShape(12.dp),
            color = palette.cardRaised,
            modifier = Modifier.fillMaxWidth(),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 10.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = metricLabel(metric.label),
                    style = MaterialTheme.typography.bodyMedium,
                    color = palette.textSecondary,
                )
                Text(
                    text = metricValue(metric),
                    style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.Bold),
                    color = palette.textPrimary,
                )
            }
        }
        return
    }

    val expected = expectedPacePercent(metric, now)
    val severity = metricSeverity(percent)
    val barColor =
        when (severity) {
            AccountSeverity.CRITICAL -> palette.danger
            AccountSeverity.WARNING -> palette.warning
            AccountSeverity.HEALTHY -> accentColor
        }
    val valueColor =
        when (severity) {
            AccountSeverity.CRITICAL -> palette.danger
            AccountSeverity.WARNING -> palette.warning
            AccountSeverity.HEALTHY -> palette.textPrimary
        }

    Column(verticalArrangement = Arrangement.spacedBy(7.dp)) {
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                text = metricLabel(metric.label),
                style = MaterialTheme.typography.bodyLarge.copy(fontSize = 15.sp),
                color = palette.textPrimary,
            )
            Text(
                text = metricValue(metric),
                style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold, fontSize = 15.sp),
                color = valueColor,
            )
        }
        BoxWithConstraints(
            modifier = Modifier.fillMaxWidth().height(14.dp),
            contentAlignment = Alignment.CenterStart,
        ) {
            LinearProgressIndicator(
                progress = { (percent / 100.0).toFloat().coerceIn(0f, 1f) },
                modifier = Modifier.fillMaxWidth().height(8.dp).clip(CircleShape),
                color = barColor,
                trackColor = palette.track,
                strokeCap = StrokeCap.Round,
                drawStopIndicator = {},
            )
            if (expected != null && expected > 1.0 && expected < 99.0) {
                val tickX = maxWidth * (expected / 100.0).toFloat()
                Box(
                    modifier =
                        Modifier
                            .offset(x = (tickX - 2.dp).coerceIn(0.dp, (maxWidth - 4.dp).coerceAtLeast(0.dp)))
                            .size(width = 4.dp, height = 14.dp)
                            .clip(CircleShape)
                            .background(palette.card),
                    contentAlignment = Alignment.Center,
                ) {
                    Box(
                        modifier =
                            Modifier
                                .size(width = 2.dp, height = 14.dp)
                                .clip(CircleShape)
                                .background(palette.textPrimary),
                    )
                }
            }
        }
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                text = resetText(metric.resetsAtMillis, now) ?: "Sem previsão de renovação",
                style = MaterialTheme.typography.bodySmall,
                color = palette.textSecondary,
            )
            if (expected != null) {
                Text(
                    text = "Esperado: ${expected.roundToInt()}%",
                    style = MaterialTheme.typography.labelSmall,
                    color = palette.textSecondary,
                )
            }
        }
    }
}

@Composable
fun RemoveDialog(
    account: Account,
    onConfirm: () -> Unit,
    onDismiss: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = palette.card,
        title = { Text("Remover conta?") },
        text = { Text("O login de ${account.provider.displayName} (${account.label}) será apagado deste aparelho.") },
        confirmButton = { TextButton(onClick = onConfirm) { Text("Remover") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancelar") } },
    )
}
