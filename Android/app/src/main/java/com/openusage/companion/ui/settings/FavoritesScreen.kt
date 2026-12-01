package com.openusage.companion.ui.settings

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.ResolvedFavoriteItem
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.GroupItemDivider
import com.openusage.companion.ui.components.GroupedCard
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.companion.ui.theme.CompanionTokens
import com.openusage.companion.ui.theme.resolveProviderVisual

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun FavoritesScreen(
    uiState: CompanionUiState,
    onBackToSettings: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val resolvedFavorites = uiState.resolvedFavorites()
    val selectedSet = uiState.favorites.toSet()
    val candidatePairs: List<Pair<AccountSnapshot, LimitSnapshot>> = uiState.snapshot
        ?.accounts
        .orEmpty()
        .flatMap { acc -> acc.limits.map { lim -> acc to lim } }
        .filterNot { (acc, lim) -> FavoriteMetricRef(acc.accountId, lim.metricId) in selectedSet }

    var pendingSwapCandidate by remember { mutableStateOf<FavoriteMetricRef?>(null) }

    LazyColumn(
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-favorites"),
        contentPadding = PaddingValues(
            start = CompanionTokens.ScreenHorizontalPadding,
            end = CompanionTokens.ScreenHorizontalPadding,
            top = safePadding.calculateTopPadding() + 4.dp,
            bottom = safePadding.calculateBottomPadding() + 28.dp,
        ),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(key = "header") {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TopBackAction(parentLabel = "Ajustes", onBack = onBackToSettings)
                Text(
                    text = "Favoritos",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Escolha quais cotas aparecem no widget.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "selected-header") {
            FlowRow(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalArrangement = Arrangement.Center,
            ) {
                Text(
                    text = "No widget",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "${resolvedFavorites.size} de ${CompanionUiState.MAX_FAVORITES}",
                    style = MaterialTheme.typography.labelMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "selected-card") {
            if (resolvedFavorites.isEmpty()) {
                GroupedCard {
                    Text(
                        text = "Nenhuma cota favorita selecionada.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else {
                GroupedCard {
                    resolvedFavorites.forEachIndexed { index, item ->
                        if (index > 0) {
                            GroupItemDivider()
                        }
                        SelectedFavoriteRow(
                            index = index,
                            total = resolvedFavorites.size,
                            item = item,
                            onMoveUp = { onEvent(CompanionEvent.MoveFavorite(index, index - 1)) },
                            onMoveDown = { onEvent(CompanionEvent.MoveFavorite(index, index + 1)) },
                            onRemove = {
                                pendingSwapCandidate = null
                                onEvent(CompanionEvent.RemoveFavorite(item.ref))
                            },
                        )
                    }
                }
            }
        }

        item(key = "reorder-hint") {
            Text(
                text = "Use os controles para ordenar ou remover. Máximo de três favoritos.",
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
        }

        if (candidatePairs.isNotEmpty()) {
            item(key = "candidates-header") {
                Text(
                    text = "Outras cotas",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextPrimary,
                )
            }

            item(key = "candidates-card") {
                GroupedCard {
                    candidatePairs.forEachIndexed { index, (account, limit) ->
                        if (index > 0) {
                            GroupItemDivider()
                        }
                        val candidateRef = FavoriteMetricRef(account.accountId, limit.metricId)
                        val providerVisual = resolveProviderVisual(account.provider)
                        val isFull = resolvedFavorites.size >= CompanionUiState.MAX_FAVORITES
                        val isSwapExpanded = isFull && pendingSwapCandidate == candidateRef

                        Column(modifier = Modifier.fillMaxWidth()) {
                            Row(
                                modifier = Modifier
                                    .fillMaxWidth()
                                    .defaultMinSize(minHeight = 58.dp)
                                    .clickable(role = Role.Button) {
                                        if (!isFull) {
                                            pendingSwapCandidate = null
                                            onEvent(CompanionEvent.AddOrReplaceFavorite(candidateRef))
                                        } else {
                                            pendingSwapCandidate =
                                                if (isSwapExpanded) null else candidateRef
                                        }
                                    }
                                    .testTag("fav-candidate-${account.accountId}-${limit.metricId}")
                                    .padding(horizontal = 16.dp, vertical = 12.dp),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Column(
                                    modifier = Modifier
                                        .weight(1f)
                                        .padding(end = 12.dp),
                                    verticalArrangement = Arrangement.spacedBy(2.dp),
                                ) {
                                    Text(
                                        text = "${providerVisual.displayName} · ${account.label}",
                                        style = MaterialTheme.typography.bodyLarge,
                                        color = CompanionTokens.TextPrimary,
                                    )
                                    Text(
                                        text = limit.label,
                                        style = MaterialTheme.typography.bodySmall,
                                        color = CompanionTokens.TextSecondary,
                                    )
                                }
                                Text(
                                    text = if (isFull) "Trocar" else "+",
                                    style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.SemiBold),
                                    color = CompanionTokens.ActionAccent,
                                )
                            }

                            if (isSwapExpanded) {
                                FlowRow(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .padding(start = 16.dp, end = 16.dp, bottom = 12.dp),
                                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                                    verticalArrangement = Arrangement.spacedBy(6.dp),
                                ) {
                                    resolvedFavorites.forEachIndexed { slotIndex, _ ->
                                        Row(
                                            modifier = Modifier
                                                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                                .clickable(role = Role.Button) {
                                                    pendingSwapCandidate = null
                                                    onEvent(
                                                        CompanionEvent.AddOrReplaceFavorite(
                                                            ref = candidateRef,
                                                            replaceIndex = slotIndex,
                                                        ),
                                                    )
                                                }
                                                .testTag("fav-replace-slot-$slotIndex")
                                                .padding(horizontal = 10.dp, vertical = 8.dp),
                                            verticalAlignment = Alignment.CenterVertically,
                                        ) {
                                            Text(
                                                text = "Trocar posição ${slotIndex + 1}",
                                                style = MaterialTheme.typography.labelMedium,
                                                color = CompanionTokens.ActionAccent,
                                            )
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (resolvedFavorites.size >= CompanionUiState.MAX_FAVORITES) {
                item(key = "full-hint") {
                    Text(
                        text = "Para adicionar, troque um dos três favoritos.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                }
            }
        }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun SelectedFavoriteRow(
    index: Int,
    total: Int,
    item: ResolvedFavoriteItem,
    onMoveUp: () -> Unit,
    onMoveDown: () -> Unit,
    onRemove: () -> Unit,
) {
    val title = if (item.account != null) {
        val visual = resolveProviderVisual(item.account.provider)
        "${visual.displayName} · ${item.account.label}"
    } else {
        "Conta removida (${item.ref.accountId})"
    }
    val subtitle = item.limit?.label ?: "Indisponível (${item.ref.metricId})"

    FlowRow(
        modifier = Modifier
            .fillMaxWidth()
            .testTag("fav-slot-$index")
            .padding(horizontal = 16.dp, vertical = 10.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalArrangement = Arrangement.Center,
    ) {
        Column(
            modifier = Modifier.padding(end = 8.dp, top = 4.dp, bottom = 4.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                color = CompanionTokens.TextPrimary,
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
        }

        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            FavoriteActionButton(
                symbol = "↑",
                description = "Subir favorito ${index + 1}",
                enabled = index > 0,
                testTag = "fav-up-$index",
                onClick = onMoveUp,
            )
            FavoriteActionButton(
                symbol = "↓",
                description = "Descer favorito ${index + 1}",
                enabled = index < total - 1,
                testTag = "fav-down-$index",
                onClick = onMoveDown,
            )
            FavoriteActionButton(
                symbol = "✕",
                description = "Remover favorito ${index + 1}",
                enabled = true,
                testTag = "fav-remove-$index",
                tint = CompanionTokens.DestructiveAccent,
                onClick = onRemove,
            )
        }
    }
}

@Composable
private fun FavoriteActionButton(
    symbol: String,
    description: String,
    enabled: Boolean,
    testTag: String,
    tint: androidx.compose.ui.graphics.Color = CompanionTokens.ActionAccent,
    onClick: () -> Unit,
) {
    val color = if (enabled) tint else CompanionTokens.Divider
    Row(
        modifier = Modifier
            .defaultMinSize(
                minWidth = CompanionTokens.MinTouchTarget,
                minHeight = CompanionTokens.MinTouchTarget,
            )
            .let { base ->
                if (enabled) base.clickable(role = Role.Button, onClick = onClick) else base
            }
            .semantics { contentDescription = description }
            .testTag(testTag),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.Center,
    ) {
        Text(
            text = symbol,
            style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
            color = color,
            modifier = Modifier.clearAndSetSemantics {},
        )
    }
}
