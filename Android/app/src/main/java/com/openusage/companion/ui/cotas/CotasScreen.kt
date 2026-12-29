package com.openusage.companion.ui.cotas

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.TransportMode
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.AccountSummaryQuota
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.ProviderAccountGroup
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.BellIcon
import com.openusage.companion.ui.components.CompanionTextAction
import com.openusage.companion.ui.components.GearIcon
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import com.openusage.ui.ProviderVisual
import com.openusage.ui.QuotaDotsIndicator
import com.openusage.ui.resolveProviderVisual

@OptIn(ExperimentalLayoutApi::class, ExperimentalMaterial3Api::class)
@Composable
fun CotasScreen(
    uiState: CompanionUiState,
    onOpenAccount: (String) -> Unit,
    onOpenAlerts: () -> Unit,
    onOpenSettings: () -> Unit,
    onOpenPairing: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    onOpenBluetoothPairing: () -> Unit = {},
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val snapshot = uiState.snapshot
    val groups = snapshot?.groupedByProvider().orEmpty()
    val latestObserved = snapshot?.latestObservedAt()
    val notificationsBlocked =
        uiState.isPaired &&
            (uiState.alertPrefs.alertsEnabled || uiState.alertPrefs.enableResetNotifications) &&
            !uiState.alertPrefs.notificationsPermissionGranted
    val canPullToRefresh = uiState.isPaired && !uiState.demoMode

    val listContent: @Composable (Modifier) -> Unit = { listModifier ->
        LazyColumn(
            modifier =
                listModifier
                    .fillMaxSize()
                    .background(CompanionTokens.Background)
                    .testTag("screen-cotas"),
            contentPadding =
                PaddingValues(
                    start = CompanionTokens.ScreenHorizontalPadding,
                    end = CompanionTokens.ScreenHorizontalPadding,
                    top = safePadding.calculateTopPadding() + 8.dp,
                    bottom = safePadding.calculateBottomPadding() + 28.dp,
                ),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            item(key = "header") {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    FlowRow(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalArrangement = Arrangement.Center,
                    ) {
                        Text(
                            text = "OpenUsage",
                            style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.SemiBold),
                            color = CompanionTokens.TextSecondary,
                            modifier = Modifier.padding(vertical = 12.dp),
                        )
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Row(
                                modifier =
                                    Modifier
                                        .defaultMinSize(
                                            minWidth = CompanionTokens.MinTouchTarget,
                                            minHeight = CompanionTokens.MinTouchTarget,
                                        ).clickable(role = Role.Button, onClick = onOpenAlerts)
                                        .testTag("btn-open-alerts")
                                        .padding(horizontal = 8.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                BellIcon(tint = CompanionTokens.ActionAccent)
                                Text(
                                    text = "Alertas",
                                    style = MaterialTheme.typography.bodySmall.copy(fontWeight = FontWeight.SemiBold),
                                    color = CompanionTokens.ActionAccent,
                                )
                            }
                            Row(
                                modifier =
                                    Modifier
                                        .defaultMinSize(
                                            minWidth = CompanionTokens.MinTouchTarget,
                                            minHeight = CompanionTokens.MinTouchTarget,
                                        ).clickable(role = Role.Button, onClick = onOpenSettings)
                                        .semantics { contentDescription = "Ajustes" }
                                        .testTag("btn-open-settings")
                                        .padding(horizontal = 10.dp, vertical = 10.dp),
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.Center,
                            ) {
                                GearIcon(tint = CompanionTokens.ActionAccent)
                            }
                        }
                    }

                    Text(
                        text = "Cotas",
                        style = MaterialTheme.typography.displaySmall,
                        color = CompanionTokens.TextPrimary,
                    )
                    Text(
                        text =
                            if (uiState.connectionOnline && uiState.isPaired) {
                                "Selecione uma conta para ver todos os limites."
                            } else if (!uiState.isPaired) {
                                "Conecte seu celular ao PC por Tailscale ou Bluetooth."
                            } else {
                                "Últimos valores guardados neste celular."
                            },
                        style = MaterialTheme.typography.bodyMedium,
                        color = CompanionTokens.TextSecondary,
                    )
                }
            }

            if (uiState.transientNotice != null) {
                item(key = "notice") {
                    GroupedCard {
                        Row(
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                    .clickable(role = Role.Button) { onEvent(CompanionEvent.DismissNotice) }
                                    .testTag("banner-transient-notice")
                                    .padding(horizontal = 16.dp, vertical = 14.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                text = uiState.transientNotice,
                                style = MaterialTheme.typography.bodySmall,
                                color = CompanionTokens.WarningAccent,
                                modifier = Modifier.weight(1f),
                            )
                            Text(
                                text = "OK",
                                style = MaterialTheme.typography.labelMedium,
                                color = CompanionTokens.ActionAccent,
                                modifier = Modifier.padding(start = 12.dp),
                            )
                        }
                    }
                }
            }

            if (notificationsBlocked) {
                item(key = "notifications-blocked") {
                    GroupedCard {
                        Row(
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                    .clickable(role = Role.Button, onClick = onOpenAlerts)
                                    .testTag("banner-notifications-blocked")
                                    .padding(horizontal = 16.dp, vertical = 14.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                text = "Notificações bloqueadas no Android. Alertas de cota não serão exibidos até você liberar a permissão.",
                                style = MaterialTheme.typography.bodySmall,
                                color = CompanionTokens.WarningAccent,
                                modifier = Modifier.weight(1f),
                            )
                            Text(
                                text = "Corrigir",
                                style = MaterialTheme.typography.labelMedium,
                                color = CompanionTokens.ActionAccent,
                                modifier = Modifier.padding(start = 12.dp),
                            )
                        }
                    }
                }
            }

            if (uiState.schemaWarning != null) {
                item(key = "schema-warning") {
                    GroupedCard {
                        Text(
                            text = uiState.schemaWarning,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                            modifier = Modifier.padding(16.dp),
                        )
                    }
                }
            }

            item(key = "connection-status") {
                val ageText = latestObserved?.let { formatDataAge(it, uiState.now) }
                ConnectionStatusSection(
                    uiState = uiState,
                    latestObservedText =
                        latestObserved?.let {
                            SnapshotFormatting.formatClockTime(it, uiState.zoneId)
                        },
                    dataAgeText = ageText,
                    onRetry = { onEvent(CompanionEvent.RetryConnection) },
                    onOpenSettings = onOpenSettings,
                    onOpenPairing = onOpenPairing,
                    onOpenBluetoothPairing = onOpenBluetoothPairing,
                )
            }

            if (uiState.isPaired && groups.isEmpty()) {
                item(key = "empty-accounts") {
                    GroupedCard {
                        Column(
                            modifier = Modifier.padding(16.dp),
                            verticalArrangement = Arrangement.spacedBy(6.dp),
                        ) {
                            Text(
                                text = "Nenhuma conta compartilhada",
                                style = MaterialTheme.typography.bodyLarge,
                                color = CompanionTokens.TextPrimary,
                            )
                            Text(
                                text = "Ative contas para o celular nas preferências do OpenUsage no Windows.",
                                style = MaterialTheme.typography.bodySmall,
                                color = CompanionTokens.TextSecondary,
                            )
                        }
                    }
                }
            }

            items(
                items = groups,
                key = { group -> "provider-group-${group.provider}" },
            ) { group ->
                ProviderAccountsSection(
                    group = group,
                    uiState = uiState,
                    onOpenAccount = onOpenAccount,
                )
            }

            if (groups.isNotEmpty()) {
                item(key = "footer-hint") {
                    Text(
                        text =
                            if (uiState.connectionOnline) {
                                "Toque na linha da conta para ver os limites."
                            } else {
                                "Nenhum alerta novo usa valores antigos."
                            },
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
            onRefresh = { onEvent(CompanionEvent.RetryConnection) },
            modifier = modifier.fillMaxSize().testTag("pull-refresh-cotas"),
        ) {
            listContent(Modifier)
        }
    } else {
        listContent(modifier)
    }
}

private fun formatDataAge(
    observedAt: java.time.Instant,
    now: java.time.Instant,
): String {
    val minutes =
        java.time.Duration
            .between(observedAt, now)
            .toMinutes()
            .coerceAtLeast(0L)
    return when {
        minutes < 1L -> "agora"
        minutes < 60L -> "há $minutes min"
        else -> "há ${minutes / 60L} h"
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ConnectionStatusSection(
    uiState: CompanionUiState,
    latestObservedText: String?,
    dataAgeText: String?,
    onRetry: () -> Unit,
    onOpenSettings: () -> Unit,
    onOpenPairing: () -> Unit,
    onOpenBluetoothPairing: () -> Unit,
) {
    if (!uiState.isPaired) {
        GroupedCard {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Text(
                    text = "Sem conexão configurada",
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.SemiBold),
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Conecte pela rede Tailscale ou pareie direto por Bluetooth perto do notebook sem precisar de Wi-Fi.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
            }
            GroupItemDivider()
            Row(
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                        .clickable(role = Role.Button, onClick = onOpenPairing)
                        .testTag("btn-cta-pair")
                        .padding(horizontal = 16.dp, vertical = 14.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "Conectar via Tailscale",
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.SemiBold),
                    color = CompanionTokens.ActionAccent,
                )
                Text(
                    text = "›",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.clearAndSetSemantics {},
                )
            }
            GroupItemDivider()
            Row(
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                        .clickable(role = Role.Button, onClick = onOpenBluetoothPairing)
                        .testTag("btn-cta-bluetooth-pair")
                        .padding(horizontal = 16.dp, vertical = 14.dp),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "Parear por Bluetooth",
                    style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.SemiBold),
                    color = CompanionTokens.ActionAccent,
                )
                Text(
                    text = "›",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.clearAndSetSemantics {},
                )
            }
        }
        return
    }

    val issue = uiState.connectionIssue
    if (!uiState.connectionOnline || issue != null) {
        val lastReadingLine =
            buildString {
                append("Última leitura")
                if (latestObservedText != null) {
                    append(" · às $latestObservedText")
                }
                if (dataAgeText != null) {
                    append(" ($dataAgeText)")
                }
                append(" · Dados desatualizados")
            }

        when (issue) {
            ConnectionIssue.MissingCredentials -> {
                val repairAction =
                    if (uiState.isBluetoothPaired && !uiState.isTailscalePaired) {
                        onOpenBluetoothPairing
                    } else {
                        onOpenPairing
                    }
                RecoveryStatusCard(
                    title = "Reconexão necessária",
                    body = "As credenciais deste celular não estão mais disponíveis. Pareie novamente para retomar a sincronização.",
                    lastReadingLine = lastReadingLine,
                    primaryLabel = "Parear novamente",
                    primaryTag = "btn-repair-connection",
                    onPrimaryClick = repairAction,
                    onOpenSettings = onOpenSettings,
                )
            }

            is ConnectionIssue.Revoked -> {
                val isBluetooth = issue.channel == ActiveChannel.BLUETOOTH
                val body =
                    if (isBluetooth) {
                        "Bluetooth revogado ou não autorizado no Windows. Pareie este celular novamente para retomar a sincronização."
                    } else {
                        "Dispositivo revogado ou não autorizado no Windows. Pareie este celular novamente para retomar a sincronização."
                    }
                RecoveryStatusCard(
                    title = "Reconexão necessária",
                    body = body,
                    lastReadingLine = lastReadingLine,
                    primaryLabel = "Parear novamente",
                    primaryTag = "btn-repair-connection",
                    onPrimaryClick = if (isBluetooth) onOpenBluetoothPairing else onOpenPairing,
                    onOpenSettings = onOpenSettings,
                )
            }

            is ConnectionIssue.UnpairedTransportMode -> {
                val (primaryLabel, primaryAction) =
                    when (issue.mode) {
                        TransportMode.BLUETOOTH -> "Parear Bluetooth" to onOpenBluetoothPairing
                        TransportMode.TAILSCALE -> "Parear Tailscale" to onOpenPairing
                        TransportMode.WIFI, TransportMode.AUTO -> "Abrir configurações" to onOpenSettings
                    }
                RecoveryStatusCard(
                    title = "Canal não pareado",
                    body = "O canal ${issue.mode.label} não está pareado neste celular. Pareie este canal ou ajuste a conexão.",
                    lastReadingLine = lastReadingLine,
                    primaryLabel = primaryLabel,
                    primaryTag = "btn-repair-connection",
                    onPrimaryClick = primaryAction,
                    onOpenSettings = onOpenSettings,
                )
            }

            is ConnectionIssue.TransportError, null -> {
                GroupedCard {
                    Column(
                        modifier =
                            Modifier
                                .padding(16.dp)
                                .testTag("card-connection-status"),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Text(
                            text = "PC indisponível",
                            style = MaterialTheme.typography.bodyLarge,
                            color = CompanionTokens.WarningAccent,
                        )
                        if (issue is ConnectionIssue.TransportError && issue.message.isNotBlank()) {
                            Text(
                                text = issue.message,
                                style = MaterialTheme.typography.bodyMedium,
                                color = CompanionTokens.TextPrimary,
                            )
                        }
                        Text(
                            text = lastReadingLine,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.TextSecondary,
                        )
                        FlowRow(
                            horizontalArrangement = Arrangement.spacedBy(16.dp),
                            verticalArrangement = Arrangement.spacedBy(4.dp),
                        ) {
                            Row(
                                modifier =
                                    Modifier
                                        .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                        .clickable(
                                            enabled = !uiState.isRefreshing,
                                            role = Role.Button,
                                            onClick = onRetry,
                                        ).testTag("btn-retry-connection"),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    text = if (uiState.isRefreshing) "Tentando novamente…" else "Tentar novamente",
                                    style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.SemiBold),
                                    color =
                                        if (uiState.isRefreshing) {
                                            CompanionTokens.DisabledAction
                                        } else {
                                            CompanionTokens.ActionAccent
                                        },
                                )
                            }
                            Row(
                                modifier =
                                    Modifier
                                        .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                        .clickable(role = Role.Button, onClick = onOpenSettings)
                                        .testTag("btn-connection-settings"),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text(
                                    text = "Ver configurações de conexão",
                                    style = MaterialTheme.typography.bodySmall,
                                    color = CompanionTokens.TextSecondary,
                                )
                            }
                        }
                    }
                }
            }
        }
        return
    }

    FlowRow(
        modifier = Modifier.fillMaxWidth(),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalArrangement = Arrangement.spacedBy(4.dp),
    ) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Canvas(
                modifier =
                    Modifier
                        .size(7.dp)
                        .clearAndSetSemantics {},
            ) {
                drawCircle(color = CompanionTokens.ConnectedAccent)
            }
            val channelLabel =
                when (uiState.activeChannel) {
                    ActiveChannel.WIFI -> "Wi-Fi local conectado"
                    ActiveChannel.BLUETOOTH -> "Bluetooth conectado"
                    ActiveChannel.TAILSCALE -> "Tailscale conectado"
                    ActiveChannel.LAST_READING -> "Última leitura"
                }
            Text(
                text = channelLabel,
                style = MaterialTheme.typography.bodySmall.copy(fontWeight = FontWeight.SemiBold),
                color = CompanionTokens.TextSecondary,
                modifier = Modifier.testTag("active-channel-label"),
            )
        }
        if (latestObservedText != null || !uiState.demoMode) {
            Row(
                horizontalArrangement = Arrangement.spacedBy(12.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                if (latestObservedText != null) {
                    Text(
                        text = if (dataAgeText != null) "Lido às $latestObservedText · $dataAgeText" else "Lido às $latestObservedText",
                        style = MaterialTheme.typography.labelMedium,
                        color = CompanionTokens.TextSecondary,
                    )
                }
                if (!uiState.demoMode) {
                    CompanionTextAction(
                        text = if (uiState.isRefreshing) "Atualizando…" else "Atualizar",
                        enabled = !uiState.isRefreshing,
                        onClick = onRetry,
                        modifier = Modifier.testTag("btn-refresh-now"),
                    )
                }
            }
        }
    }
}

@Composable
private fun RecoveryStatusCard(
    title: String,
    body: String,
    lastReadingLine: String,
    primaryLabel: String,
    primaryTag: String,
    onPrimaryClick: () -> Unit,
    onOpenSettings: () -> Unit,
) {
    GroupedCard {
        Column(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .padding(16.dp)
                    .testTag("card-connection-recovery"),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                color = CompanionTokens.WarningAccent,
            )
            Text(
                text = body,
                style = MaterialTheme.typography.bodyMedium,
                color = CompanionTokens.TextPrimary,
            )
            Text(
                text = lastReadingLine,
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
            Column(
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .padding(top = 4.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Button(
                    onClick = onPrimaryClick,
                    colors =
                        ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                    shape = RoundedCornerShape(10.dp),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag(primaryTag),
                ) {
                    Text(
                        text = primaryLabel,
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
                Row(
                    modifier =
                        Modifier
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .clickable(role = Role.Button, onClick = onOpenSettings)
                            .testTag("btn-connection-settings")
                            .padding(horizontal = 8.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.Center,
                ) {
                    Text(
                        text = "Ver configurações de conexão",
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
private fun ProviderAccountsSection(
    group: ProviderAccountGroup,
    uiState: CompanionUiState,
    onOpenAccount: (String) -> Unit,
) {
    val providerVisual = resolveProviderVisual(group.provider)
    val countLabel = if (group.accounts.size == 1) "1 conta" else "${group.accounts.size} contas"

    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        FlowRow(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalArrangement = Arrangement.Center,
        ) {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                Canvas(
                    modifier =
                        Modifier
                            .size(8.dp)
                            .clearAndSetSemantics {},
                ) {
                    drawCircle(color = providerVisual.accentColor)
                }
                Text(
                    text = providerVisual.displayName,
                    style = MaterialTheme.typography.titleMedium,
                    color = providerVisual.accentColor,
                )
            }
            Text(
                text = countLabel,
                style = MaterialTheme.typography.labelMedium,
                color = CompanionTokens.TextSecondary,
            )
        }

        GroupedCard {
            group.accounts.forEachIndexed { index, account ->
                if (index > 0) {
                    GroupItemDivider()
                }
                AccountSummaryRow(
                    account = account,
                    providerVisual = providerVisual,
                    uiState = uiState,
                    onClick = { onOpenAccount(account.accountId) },
                )
            }
        }
    }
}

@Composable
private fun AccountSummaryRow(
    account: AccountSnapshot,
    providerVisual: ProviderVisual,
    uiState: CompanionUiState,
    onClick: () -> Unit,
) {
    val summary =
        account.selectSummaryQuota(
            now = uiState.now,
            zoneId = uiState.zoneId,
            ttl = uiState.effectiveTtl,
            connectionOnline = uiState.connectionOnline,
        )

    val usedPercent: Double?
    val isUnavailable: Boolean
    val subtitle: String
    val statusBadgeText: String
    val statusBadgeColor: androidx.compose.ui.graphics.Color

    when (summary) {
        is AccountSummaryQuota.Unavailable -> {
            usedPercent = null
            isUnavailable = true
            subtitle = summary.subtitle
            statusBadgeText = "Indisponível"
            statusBadgeColor = CompanionTokens.TextSecondary
        }

        is AccountSummaryQuota.Available -> {
            val pct = summary.limit.usedPercent
            usedPercent = pct
            isUnavailable = false
            subtitle = summary.subtitle
            if (summary.effectiveStatus == LimitStatus.STALE) {
                statusBadgeText = "desatualizado"
                statusBadgeColor = CompanionTokens.TextSecondary
            } else if (pct != null && pct >= 80.0) {
                statusBadgeText = "Atenção"
                statusBadgeColor = CompanionTokens.WarningAccent
            } else {
                statusBadgeText = "usado"
                statusBadgeColor = CompanionTokens.TextSecondary
            }
        }
    }

    val exactValueText =
        if (isUnavailable || usedPercent == null) {
            "Indisponível"
        } else {
            SnapshotFormatting.formatPercentExact(usedPercent)
        }

    val fontScale = LocalDensity.current.fontScale

    BoxWithConstraints(
        modifier =
            Modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = 64.dp)
                .clickable(role = Role.Button, onClick = onClick)
                .semantics {
                    stateDescription = providerVisual.displayName
                }.testTag("account-row-${account.accountId}")
                .padding(horizontal = 16.dp, vertical = 12.dp),
    ) {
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
                        text = account.label,
                        style = MaterialTheme.typography.bodyLarge,
                        color = CompanionTokens.TextPrimary,
                        modifier = Modifier.weight(1f),
                    )
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Text(
                            text = exactValueText,
                            style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                            color = CompanionTokens.TextPrimary,
                        )
                        Text(
                            text = "›",
                            style = MaterialTheme.typography.titleMedium,
                            color = CompanionTokens.TextSecondary,
                            modifier = Modifier.clearAndSetSemantics {},
                        )
                    }
                }
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.SpaceBetween,
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    QuotaDotsIndicator(
                        usedPercent = usedPercent,
                        isUnavailable = isUnavailable,
                        fillColor = providerVisual.accentColor,
                    )
                    if (!isUnavailable) {
                        Text(
                            text = statusBadgeText,
                            style = MaterialTheme.typography.labelMedium,
                            color = statusBadgeColor,
                        )
                    }
                }
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
            }
        } else {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier =
                        Modifier
                            .weight(1f)
                            .padding(end = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Text(
                        text = account.label,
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
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    QuotaDotsIndicator(
                        usedPercent = usedPercent,
                        isUnavailable = isUnavailable,
                        fillColor = providerVisual.accentColor,
                    )
                    Column(
                        modifier = Modifier.defaultMinSize(minWidth = 52.dp),
                        horizontalAlignment = Alignment.End,
                    ) {
                        Text(
                            text = exactValueText,
                            style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Bold),
                            color = CompanionTokens.TextPrimary,
                        )
                        if (!isUnavailable) {
                            Text(
                                text = statusBadgeText,
                                style = MaterialTheme.typography.labelMedium,
                                color = statusBadgeColor,
                            )
                        }
                    }
                    Spacer(modifier = Modifier.height(1.dp))
                    Text(
                        text = "›",
                        style = MaterialTheme.typography.titleMedium,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.clearAndSetSemantics {},
                    )
                }
            }
        }
    }
}
