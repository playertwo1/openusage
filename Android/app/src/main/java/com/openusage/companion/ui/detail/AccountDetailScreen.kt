package com.openusage.companion.ui.detail

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import com.openusage.ui.ProviderVisual
import com.openusage.ui.QuotaDotsIndicator
import com.openusage.ui.resolveProviderVisual

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun AccountDetailScreen(
    account: AccountSnapshot,
    uiState: CompanionUiState,
    onBackToCotas: () -> Unit,
    modifier: Modifier = Modifier,
    parentLabel: String = "Cotas",
    onRefresh: (() -> Unit)? = null,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val providerVisual = resolveProviderVisual(account.provider)
    val latestAccountObs = account.limits.mapNotNull { it.observedAt }.maxOrNull()
    val canPullToRefresh = !uiState.demoMode && onRefresh != null
    val subtitle =
        buildString {
            append(account.label)
            if (latestAccountObs != null) {
                append(" · Leitura do PC às ")
                append(SnapshotFormatting.formatClockTime(latestAccountObs, uiState.zoneId))
            }
            if (!uiState.connectionOnline) {
                append(" · Dados desatualizados")
            }
        }

    val listContent: @Composable (Modifier) -> Unit = { listModifier ->
        LazyColumn(
            modifier =
                listModifier
                    .fillMaxSize()
                    .background(CompanionTokens.Background)
                    .testTag("screen-detail-${account.accountId}"),
            contentPadding =
                PaddingValues(
                    start = CompanionTokens.ScreenHorizontalPadding,
                    end = CompanionTokens.ScreenHorizontalPadding,
                    top = safePadding.calculateTopPadding() + 4.dp,
                    bottom = safePadding.calculateBottomPadding() + 28.dp,
                ),
            verticalArrangement = Arrangement.spacedBy(16.dp),
        ) {
            item(key = "back") {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    TopBackAction(parentLabel = parentLabel, onBack = onBackToCotas)
                    Text(
                        text = providerVisual.displayName,
                        style = MaterialTheme.typography.displaySmall,
                        color = CompanionTokens.TextPrimary,
                    )
                    Text(
                        text = subtitle,
                        style = MaterialTheme.typography.bodyMedium,
                        color = CompanionTokens.TextSecondary,
                    )
                }
            }

            item(key = "section-header") {
                Text(
                    text = "Limites desta conta",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextPrimary,
                )
            }

            item(key = "limits-card") {
                if (account.limits.isEmpty()) {
                    GroupedCard {
                        Text(
                            text = "Indisponível · Nenhuma cota reportada para esta conta.",
                            style = MaterialTheme.typography.bodyMedium,
                            color = CompanionTokens.TextSecondary,
                            modifier = Modifier.padding(16.dp),
                        )
                    }
                } else {
                    GroupedCard {
                        account.limits.forEachIndexed { index, limit ->
                            if (index > 0) {
                                GroupItemDivider()
                            }
                            AccountLimitDetailRow(
                                account = account,
                                limit = limit,
                                providerVisual = providerVisual,
                                uiState = uiState,
                            )
                        }
                    }
                }
            }

            if (account.provider.equals("antigravity", ignoreCase = true)) {
                item(key = "antigravity-isolation-note") {
                    Text(
                        text = "Os limites acima são só desta conta. O Claude desta conta não soma com sua assinatura Claude.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                }
            }
        }
    }

    if (canPullToRefresh) {
        PullToRefreshBox(
            isRefreshing = uiState.isRefreshing,
            onRefresh = onRefresh!!,
            modifier = modifier.fillMaxSize().testTag("pull-refresh-detail"),
        ) {
            listContent(Modifier)
        }
    } else {
        listContent(modifier)
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun AccountLimitDetailRow(
    account: AccountSnapshot,
    limit: LimitSnapshot,
    providerVisual: ProviderVisual,
    uiState: CompanionUiState,
) {
    val effectiveStatus =
        limit.effectiveStatus(
            now = uiState.now,
            ttl = uiState.effectiveTtl,
            connectionOnline = uiState.connectionOnline,
        )
    val isUnavailable = effectiveStatus == LimitStatus.UNAVAILABLE || limit.usedPercent == null
    val usedPercent = limit.usedPercent
    val valueText =
        if (isUnavailable) {
            "Indisponível"
        } else {
            SnapshotFormatting.formatPercentExact(checkNotNull(usedPercent))
        }

    val statusHint: String? =
        when {
            isUnavailable -> null
            effectiveStatus == LimitStatus.STALE -> "Dados desatualizados"
            checkNotNull(usedPercent) >= 80.0 -> "Atenção"
            else -> "usado"
        }
    val statusColor =
        if (statusHint == "Atenção") {
            CompanionTokens.WarningAccent
        } else {
            CompanionTokens.TextSecondary
        }

    val resetLine =
        if (isUnavailable) {
            "Sem leitura disponível do provedor"
        } else {
            SnapshotFormatting.formatResetDetail(limit.resetsAt, uiState.now, uiState.zoneId)
        }

    Column(
        modifier =
            Modifier
                .fillMaxWidth()
                .semantics(mergeDescendants = true) {
                    stateDescription = "${providerVisual.displayName}, ${account.label}"
                }.testTag("detail-limit-${account.accountId}-${limit.metricId}")
                .padding(horizontal = 16.dp, vertical = 14.dp),
        verticalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                text = limit.label,
                style = MaterialTheme.typography.bodyLarge,
                color = CompanionTokens.TextPrimary,
            )
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                if (statusHint != null) {
                    Text(
                        text = statusHint,
                        style = MaterialTheme.typography.labelMedium,
                        color = statusColor,
                    )
                }
                Text(
                    text = valueText,
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                    color = CompanionTokens.TextPrimary,
                )
            }
        }

        QuotaDotsIndicator(
            usedPercent = usedPercent,
            isUnavailable = isUnavailable,
            fillColor = providerVisual.accentColor,
            dotDiameter = 6.dp,
            dotSpacing = 7.dp,
        )

        Text(
            text = resetLine,
            style = MaterialTheme.typography.bodySmall,
            color = CompanionTokens.TextSecondary,
        )
    }
}
