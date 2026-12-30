package com.openusage.mobile.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Notifications
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTag
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.WeeklyRenewals
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupedCard
import com.openusage.ui.resolveProviderVisual
import kotlin.math.roundToInt

@Composable
internal fun MainHeader(
    refreshing: Boolean,
    hasAccounts: Boolean,
    onRefreshAll: () -> Unit,
    onAddAccount: () -> Unit,
    onOpenSettings: () -> Unit,
    syncLabel: String? = null,
) {
    val palette = LocalMobilePalette.current
    val subtitleText =
        when {
            refreshing -> "Atualizando…"
            syncLabel != null -> syncLabel
            hasAccounts -> "Limites ativos"
            else -> "Conecte suas contas"
        }
    Row(
        modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(
            modifier = Modifier.weight(1f).padding(end = 8.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                text = "Cotas",
                style = MaterialTheme.typography.titleMedium.copy(fontSize = 24.sp, lineHeight = 28.sp),
                color = palette.textPrimary,
            )
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Box(
                    modifier =
                        Modifier
                            .size(7.dp)
                            .clip(CircleShape)
                            .background(if (refreshing) palette.accent else palette.success),
                )
                Text(
                    text = subtitleText,
                    style = MaterialTheme.typography.bodySmall,
                    color = palette.textSecondary,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            if (refreshing) {
                Box(
                    modifier = Modifier.size(CompanionTokens.MinTouchTarget),
                    contentAlignment = Alignment.Center,
                ) {
                    CircularProgressIndicator(
                        modifier =
                            Modifier
                                .size(24.dp)
                                .semantics { contentDescription = "Atualizando cotas" },
                        color = palette.accent,
                        strokeWidth = 2.dp,
                    )
                }
            } else if (hasAccounts) {
                HeaderActionButton("Atualizar", Icons.Filled.Refresh, onRefreshAll)
            }
            HeaderActionButton("Configurações", Icons.Filled.Settings, onOpenSettings)
            Surface(
                onClick = onAddAccount,
                shape = CircleShape,
                color = palette.accent,
                contentColor = palette.onAccent,
                modifier = Modifier.defaultMinSize(minWidth = CompanionTokens.MinTouchTarget, minHeight = 40.dp),
            ) {
                Row(
                    modifier =
                        Modifier
                            .semantics { contentDescription = "Adicionar" }
                            .padding(horizontal = 12.dp, vertical = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Icon(Icons.Filled.Add, contentDescription = null, modifier = Modifier.size(16.dp))
                    Text(
                        text = "Conta",
                        style = MaterialTheme.typography.labelMedium.copy(fontWeight = FontWeight.Bold),
                    )
                }
            }
        }
    }
}

@Composable
private fun HeaderActionButton(
    label: String,
    icon: ImageVector,
    onClick: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    IconButton(onClick = onClick) {
        Surface(
            shape = CircleShape,
            color = palette.card,
            border = BorderStroke(1.dp, palette.border),
            modifier = Modifier.size(38.dp),
        ) {
            Box(contentAlignment = Alignment.Center) {
                Icon(
                    imageVector = icon,
                    contentDescription = label,
                    tint = palette.textPrimary,
                    modifier = Modifier.size(18.dp),
                )
            }
        }
    }
}

@Composable
internal fun HealthSummaryStrip(
    accounts: List<Account>,
    modifier: Modifier = Modifier,
) {
    val palette = LocalMobilePalette.current
    val providerCount = accounts.map { it.provider }.distinct().size
    val peakEntry =
        accounts
            .mapNotNull { account ->
                val sessionPercent =
                    account.lastSnapshot
                        ?.metrics
                        ?.firstOrNull { it.percent != null && !WeeklyRenewals.isWeekly(it.label) }
                        ?.percent
                sessionPercent?.let { account to it }
            }.maxByOrNull { it.second }
    val peakValue = peakEntry?.second?.roundToInt()?.let { "$it%" } ?: "—"
    val peakProvider = peakEntry?.first?.provider?.let { resolveProviderVisual(it.name).displayName } ?: "5h"
    val peakColor =
        when {
            (peakEntry?.second ?: 0.0) >= 90.0 -> palette.danger
            (peakEntry?.second ?: 0.0) >= 80.0 -> palette.warning
            else -> palette.textPrimary
        }
    val attentionCount =
        accounts.count { account ->
            val highMetric =
                account.lastSnapshot
                    ?.metrics
                    ?.any { (it.percent ?: 0.0) >= 80.0 } == true
            account.lastError != null || account.needsReauth || highMetric
        }

    Row(
        modifier = modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        SummaryStatCard(
            title = "CONTAS",
            value = "${accounts.size}",
            caption = "$providerCount ${if (providerCount == 1) "prov." else "prov."}",
            valueColor = palette.textPrimary,
            captionColor = palette.success,
            modifier = Modifier.weight(1f),
        )
        SummaryStatCard(
            title = "PICO 5H",
            value = peakValue,
            caption = peakProvider,
            valueColor = peakColor,
            captionColor = palette.textSecondary,
            modifier = Modifier.weight(1f),
        )
        SummaryStatCard(
            title = "ATENÇÃO",
            value = "$attentionCount",
            caption = if (attentionCount == 1) "aviso" else "avisos",
            valueColor = if (attentionCount > 0) palette.warning else palette.success,
            captionColor = palette.textSecondary,
            modifier = Modifier.weight(1f),
        )
    }
}

@Composable
private fun SummaryStatCard(
    title: String,
    value: String,
    caption: String,
    valueColor: Color,
    captionColor: Color,
    modifier: Modifier = Modifier,
) {
    val palette = LocalMobilePalette.current
    Surface(
        modifier = modifier,
        shape = RoundedCornerShape(16.dp),
        color = palette.card,
        border = BorderStroke(1.dp, palette.border),
    ) {
        Column(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.labelMedium.copy(fontSize = 10.sp, letterSpacing = 0.6.sp),
                color = palette.textSecondary,
                maxLines = 1,
                overflow = TextOverflow.Ellipsis,
            )
            Row(
                verticalAlignment = Alignment.Bottom,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text(
                    text = value,
                    style = MaterialTheme.typography.titleMedium.copy(fontSize = 18.sp),
                    color = valueColor,
                    maxLines = 1,
                )
                Text(
                    text = caption,
                    style = MaterialTheme.typography.labelSmall,
                    color = captionColor,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    modifier = Modifier.padding(bottom = 1.dp),
                )
            }
        }
    }
}

@Composable
internal fun ProviderFilterRow(
    providers: List<Provider>,
    accounts: List<Account>,
    selectedProvider: Provider?,
    onSelect: (Provider?) -> Unit,
) {
    val palette = LocalMobilePalette.current
    Row(
        modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        FilterPill(
            label = "Todas",
            count = accounts.size,
            accent = palette.accent,
            selected = selectedProvider == null,
            provider = null,
            onClick = { onSelect(null) },
        )
        providers.forEach { provider ->
            val count = accounts.count { it.provider == provider }
            FilterPill(
                label = resolveProviderVisual(provider.name).displayName,
                count = count,
                accent = palette.providerAccent(provider),
                selected = selectedProvider == provider,
                provider = provider,
                onClick = { onSelect(if (selectedProvider == provider) null else provider) },
            )
        }
    }
}

@Composable
private fun FilterPill(
    label: String,
    count: Int,
    accent: Color,
    selected: Boolean,
    provider: Provider?,
    onClick: () -> Unit,
) {
    val palette = LocalMobilePalette.current
    Surface(
        onClick = onClick,
        shape = CircleShape,
        color = if (selected) accent.copy(alpha = 0.16f) else palette.card,
        border = BorderStroke(1.dp, if (selected) accent.copy(alpha = 0.55f) else palette.border),
    ) {
        Row(
            modifier = Modifier.padding(horizontal = 12.dp, vertical = 8.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            if (provider != null) {
                ProviderIcon(
                    provider = provider,
                    tint = if (selected) accent else palette.textSecondary,
                    modifier = Modifier.size(14.dp),
                )
            }
            Text(
                text = label,
                style = MaterialTheme.typography.labelMedium,
                color = if (selected) accent else palette.textSecondary,
            )
            Surface(
                shape = CircleShape,
                color = if (selected) accent.copy(alpha = 0.22f) else palette.cardRaised,
            ) {
                Text(
                    text = "$count",
                    style = MaterialTheme.typography.labelSmall.copy(fontWeight = FontWeight.Bold),
                    color = if (selected) accent else palette.textSecondary,
                    modifier = Modifier.padding(horizontal = 6.dp, vertical = 1.dp),
                )
            }
        }
    }
}

@Composable
internal fun ProviderGroupHeader(
    provider: Provider,
    providerAccounts: List<Account>,
) {
    val palette = LocalMobilePalette.current
    val visual = resolveProviderVisual(provider.name)
    val accent = palette.providerAccent(provider)
    val hasDanger =
        providerAccounts.any { account ->
            account.needsReauth ||
                account.lastSnapshot?.metrics?.any { (it.percent ?: 0.0) >= 90.0 } == true
        }
    val hasWarning =
        !hasDanger &&
            providerAccounts.any { account ->
                account.lastError != null ||
                    account.lastSnapshot?.metrics?.any { (it.percent ?: 0.0) >= 80.0 } == true
            }
    val countLabel =
        if (providerAccounts.size == 1) {
            "1 conta"
        } else {
            val bestSessionFree =
                providerAccounts
                    .mapNotNull { account ->
                        account.lastSnapshot
                            ?.metrics
                            ?.firstOrNull { it.percent != null && !WeeklyRenewals.isWeekly(it.label) }
                            ?.percent
                            ?.let { (100.0 - it).coerceIn(0.0, 100.0).roundToInt() }
                    }.maxOrNull()
            if (bestSessionFree != null) {
                "${providerAccounts.size} contas · até $bestSessionFree% livre"
            } else {
                "${providerAccounts.size} contas"
            }
        }

    Row(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 2.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            ProviderBadgeIcon(
                provider = provider,
                accent = accent,
                size = 26.dp,
                cornerRadius = 8.dp,
                iconPadding = 5.dp,
            )
            Text(
                text = visual.displayName,
                style = MaterialTheme.typography.titleMedium.copy(fontSize = 16.sp),
                color = palette.textPrimary,
            )
            if (hasDanger || hasWarning) {
                Box(
                    modifier =
                        Modifier
                            .size(7.dp)
                            .clip(CircleShape)
                            .background(if (hasDanger) palette.danger else palette.warning),
                )
            }
        }
        Text(
            text = countLabel,
            style = MaterialTheme.typography.labelMedium,
            color = palette.textSecondary,
        )
    }
}

@Composable
internal fun NotificationsBlockedBanner(onClick: () -> Unit) {
    val palette = LocalMobilePalette.current
    GroupedCard(
        modifier =
            Modifier
                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                .clickable(role = Role.Button, onClick = onClick),
        containerColor = palette.warning.copy(alpha = 0.12f),
        cornerRadius = CompanionTokens.GroupCornerRadiusLarge,
        border = BorderStroke(1.dp, palette.warning.copy(alpha = 0.35f)),
    ) {
        Row(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .padding(14.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Surface(
                shape = RoundedCornerShape(12.dp),
                color = palette.warning.copy(alpha = 0.2f),
                modifier = Modifier.size(36.dp),
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Icon(
                        imageVector = Icons.Filled.Notifications,
                        contentDescription = null,
                        tint = palette.warning,
                        modifier = Modifier.size(18.dp),
                    )
                }
            }
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(2.dp),
            ) {
                Text(
                    "Notificações Bloqueadas",
                    style = MaterialTheme.typography.titleMedium.copy(fontSize = 15.sp),
                    color = palette.warning,
                )
                Text(
                    "Toque para permitir os alertas de cota e de renovação semanal.",
                    style = MaterialTheme.typography.bodySmall,
                    color = palette.textSecondary,
                )
            }
            Text(
                text = "›",
                style = MaterialTheme.typography.titleMedium,
                color = palette.warning,
                modifier =
                    Modifier.clearAndSetSemantics {
                        testTag = "notifications-blocked-chevron"
                    },
            )
        }
    }
}
