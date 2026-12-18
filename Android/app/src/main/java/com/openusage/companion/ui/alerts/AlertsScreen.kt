package com.openusage.companion.ui.alerts

import android.Manifest
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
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
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.CompanionSwitchRow
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import com.openusage.ui.resolveProviderVisual

@Composable
fun AlertsScreen(
    uiState: CompanionUiState,
    onBackToCotas: () -> Unit,
    onOpenAccount: (String) -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    parentLabel: String = "Cotas",
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val permissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission(),
    ) { granted ->
        onEvent(CompanionEvent.SetNotificationPermission(granted))
    }

    LazyColumn(
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-alerts"),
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
                TopBackAction(parentLabel = parentLabel, onBack = onBackToCotas)
                Text(
                    text = "Alertas",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Avisos separados por conta e limite.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "thresholds-title") {
            Text(
                text = "Notificações locais",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "thresholds-card") {
            GroupedCard {
                CompanionSwitchRow(
                    title = "Permissão de notificações",
                    subtitle = if (uiState.alertPrefs.notificationsPermissionGranted) {
                        if (uiState.demoMode) "Permitida neste aparelho (simulado)" else "Permitida neste aparelho"
                    } else {
                        "Negada · consulta manual continua ativa"
                    },
                    checked = uiState.alertPrefs.notificationsPermissionGranted,
                    onCheckedChange = { wantEnable ->
                        if (!uiState.demoMode && wantEnable && Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                            permissionLauncher.launch(Manifest.permission.POST_NOTIFICATIONS)
                        } else {
                            onEvent(CompanionEvent.SetNotificationPermission(wantEnable))
                        }
                    },
                    modifier = Modifier.testTag("switch-alert-permission"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Alertas de cota restante",
                    subtitle = "Avisar ao atingir os marcos configurados",
                    checked = uiState.alertPrefs.alertsEnabled,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertsEnabled(it)) },
                    modifier = Modifier.testTag("switch-alerts-enabled"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Alertas de reinício de cota",
                    subtitle = "Avisar quando uma cota usada ou esgotada reiniciar",
                    checked = uiState.alertPrefs.enableResetNotifications,
                    onCheckedChange = { onEvent(CompanionEvent.SetResetNotifications(it)) },
                    modifier = Modifier.testTag("switch-alert-reset"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Janela de 5 h",
                    subtitle = "Cotas de sessão e grupos de 5 h",
                    checked = uiState.alertPrefs.enable5hWindow,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertWindow(AlertWindow.FIVE_HOURS, it)) },
                    modifier = Modifier.testTag("switch-window-5h"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Janela semanal",
                    subtitle = "Cotas semanais e grupos semanais",
                    checked = uiState.alertPrefs.enableWeeklyWindow,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertWindow(AlertWindow.WEEKLY, it)) },
                    modifier = Modifier.testTag("switch-window-weekly"),
                )
                AlertBand.entries.forEach { band ->
                    GroupItemDivider()
                    CompanionSwitchRow(
                        title = band.label,
                        subtitle = "Equivale a ${100 - band.remainingPercent}% usado",
                        checked = band in uiState.alertPrefs.enabledRemainingBands,
                        onCheckedChange = { onEvent(CompanionEvent.SetAlertBand(band, it)) },
                        modifier = Modifier.testTag("switch-band-${band.remainingPercent}"),
                    )
                }
            }
        }

        item(key = "dedup-rule") {
            Text(
                text = "Uma vez por faixa, por conta, métrica e ciclo. Leituras desatualizadas, indisponíveis ou fora de ordem não geram aviso.",
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
        }

        item(key = "history-title") {
            Text(
                text = "Histórico local recente",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "history-card") {
            if (!uiState.alertPrefs.notificationsPermissionGranted) {
                GroupedCard {
                    Text(
                        text = "Ative a permissão de notificações para emitir avisos locais de cota restante.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.WarningAccent,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else if (!uiState.alertPrefs.alertsEnabled) {
                GroupedCard {
                    Text(
                        text = "Alertas locais desativados nas preferências.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else if (uiState.alertHistory.isEmpty()) {
                GroupedCard {
                    Text(
                        text = "Nenhum alerta recente emitido para as janelas ativas.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.padding(16.dp),
                    )
                }
            } else {
                GroupedCard {
                    uiState.alertHistory.forEachIndexed { index, record ->
                        if (index > 0) {
                            GroupItemDivider()
                        }
                        AlertHistoryRow(
                            record = record,
                            uiState = uiState,
                            onClick = { onOpenAccount(record.accountId) },
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun AlertHistoryRow(
    record: LocalAlertRecord,
    uiState: CompanionUiState,
    onClick: () -> Unit,
) {
    val copy = CompanionNotificationHelper.formatNotificationCopy(record, uiState.now, uiState.zoneId)

    Row(
        modifier = Modifier
            .fillMaxWidth()
            .defaultMinSize(minHeight = 60.dp)
            .clickable(role = Role.Button, onClick = onClick)
            .testTag("alert-history-${record.accountId}-${record.metricId}")
            .padding(horizontal = 16.dp, vertical = 12.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(
            modifier = Modifier
                .weight(1f)
                .padding(end = 12.dp),
            verticalArrangement = Arrangement.spacedBy(4.dp),
        ) {
            Text(
                text = copy.title,
                style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.SemiBold),
                color = CompanionTokens.TextPrimary,
            )
            Text(
                text = copy.body,
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
        }
        Text(
            text = "›",
            style = MaterialTheme.typography.titleMedium,
            color = CompanionTokens.TextSecondary,
            modifier = Modifier.clearAndSetSemantics {},
        )
    }
}
