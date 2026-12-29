package com.openusage.companion.ui.alerts

import android.Manifest
import android.os.Build
import androidx.compose.foundation.BorderStroke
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
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.CompanionSwitchRow
import com.openusage.companion.ui.components.PermissionStatus
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.companion.ui.components.rememberRuntimePermissionsState
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard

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
    val notificationPermissions =
        remember {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                listOf(Manifest.permission.POST_NOTIFICATIONS)
            } else {
                emptyList()
            }
        }
    val notificationPermission =
        rememberRuntimePermissionsState(
            permissions = notificationPermissions,
            onGranted = {
                if (!uiState.demoMode) {
                    onEvent(CompanionEvent.SetNotificationPermission(true))
                }
            },
            onResult = { result ->
                if (!uiState.demoMode) {
                    if (result == PermissionStatus.Granted) {
                        onEvent(CompanionEvent.SetNotificationPermission(true))
                    } else {
                        onEvent(CompanionEvent.RefreshOnForeground)
                    }
                }
            },
        )

    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        if (!uiState.demoMode) {
            onEvent(CompanionEvent.RefreshOnForeground)
        }
    }

    LazyColumn(
        modifier =
            modifier
                .fillMaxSize()
                .background(CompanionTokens.Background)
                .testTag("screen-alerts"),
        contentPadding =
            PaddingValues(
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
                NotificationPermissionStatusSection(
                    granted = uiState.alertPrefs.notificationsPermissionGranted,
                    demoMode = uiState.demoMode,
                    isPermanentlyDenied = notificationPermission.isPermanentlyDenied,
                    canRequestRuntimePermission = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU,
                    onRequestPermission = { notificationPermission.request() },
                    onOpenSettings = { notificationPermission.openNotificationSettings() },
                    onToggleDemoPermission = { wantEnable ->
                        onEvent(CompanionEvent.SetNotificationPermission(wantEnable))
                    },
                )
                val notificationsGranted = uiState.alertPrefs.notificationsPermissionGranted
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Alertas de cota restante",
                    subtitle =
                        if (notificationsGranted) {
                            "Avisar ao atingir os marcos configurados"
                        } else {
                            "Libere a permissão de notificações acima para ativar"
                        },
                    checked = uiState.alertPrefs.alertsEnabled,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertsEnabled(it)) },
                    enabled = notificationsGranted,
                    modifier = Modifier.testTag("switch-alerts-enabled"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Alertas de reinício de cota",
                    subtitle =
                        if (notificationsGranted) {
                            "Avisar quando uma cota usada ou esgotada reiniciar"
                        } else {
                            "Libere a permissão de notificações acima para ativar"
                        },
                    checked = uiState.alertPrefs.enableResetNotifications,
                    onCheckedChange = { onEvent(CompanionEvent.SetResetNotifications(it)) },
                    enabled = notificationsGranted,
                    modifier = Modifier.testTag("switch-alert-reset"),
                )
                val anyAlertEnabled = uiState.alertPrefs.alertsEnabled || uiState.alertPrefs.enableResetNotifications
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Janela de 5 h",
                    subtitle = "Cotas de sessão e grupos de 5 h",
                    checked = uiState.alertPrefs.enable5hWindow,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertWindow(AlertWindow.FIVE_HOURS, it)) },
                    enabled = notificationsGranted && anyAlertEnabled,
                    modifier = Modifier.testTag("switch-window-5h"),
                )
                GroupItemDivider()
                CompanionSwitchRow(
                    title = "Janela semanal",
                    subtitle = "Cotas semanais e grupos semanais",
                    checked = uiState.alertPrefs.enableWeeklyWindow,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertWindow(AlertWindow.WEEKLY, it)) },
                    enabled = notificationsGranted && anyAlertEnabled,
                    modifier = Modifier.testTag("switch-window-weekly"),
                )
                AlertBand.entries.forEach { band ->
                    GroupItemDivider()
                    CompanionSwitchRow(
                        title = band.label,
                        subtitle = "Equivale a ${100 - band.remainingPercent}% usado",
                        checked = band in uiState.alertPrefs.enabledRemainingBands,
                        onCheckedChange = { onEvent(CompanionEvent.SetAlertBand(band, it)) },
                        enabled = notificationsGranted && uiState.alertPrefs.alertsEnabled,
                        modifier = Modifier.testTag("switch-band-${band.remainingPercent}"),
                    )
                }
                val configWarning =
                    when {
                        !uiState.alertPrefs.notificationsPermissionGranted || !anyAlertEnabled -> null
                        !uiState.alertPrefs.enable5hWindow && !uiState.alertPrefs.enableWeeklyWindow ->
                            "Nenhuma janela ativa. Ative a janela de 5 h ou semanal para receber alertas."
                        uiState.alertPrefs.alertsEnabled &&
                            uiState.alertPrefs.enabledRemainingBands.isEmpty() &&
                            !uiState.alertPrefs.enableResetNotifications ->
                            "Nenhuma faixa selecionada e alertas de reinício desativados. Ative ao menos uma faixa ou alertas de reinício para receber avisos."
                        uiState.alertPrefs.alertsEnabled &&
                            uiState.alertPrefs.enabledRemainingBands.isEmpty() &&
                            uiState.alertPrefs.enableResetNotifications ->
                            "Nenhuma faixa de cota restante selecionada. Apenas alertas de reinício serão emitidos."
                        else -> null
                    }
                if (configWarning != null) {
                    GroupItemDivider()
                    Text(
                        text = configWarning,
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.WarningAccent,
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .padding(16.dp)
                                .testTag("alert-config-warning"),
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
            } else if (!uiState.alertPrefs.alertsEnabled && !uiState.alertPrefs.enableResetNotifications) {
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
private fun NotificationPermissionStatusSection(
    granted: Boolean,
    demoMode: Boolean,
    isPermanentlyDenied: Boolean,
    canRequestRuntimePermission: Boolean,
    onRequestPermission: () -> Unit,
    onOpenSettings: () -> Unit,
    onToggleDemoPermission: (Boolean) -> Unit,
) {
    val title =
        when {
            granted && demoMode -> "Notificações permitidas (simulado)"
            granted -> "Notificações permitidas"
            demoMode -> "Notificações bloqueadas (simulado)"
            else -> "Notificações bloqueadas"
        }
    val subtitle =
        when {
            demoMode && granted ->
                "Modo demonstração: simule o bloqueio sem abrir os ajustes do Android."
            demoMode ->
                "Modo demonstração: consulta manual continua ativa."
            granted ->
                "O Android deixa o OpenUsage avisar sobre as suas cotas. Gerencie ou desative nos ajustes do sistema."
            isPermanentlyDenied ->
                "O Android bloqueou novos pedidos de notificação. Abra os ajustes do sistema para permitir avisos."
            else ->
                "Sem essa permissão o OpenUsage não consegue mostrar nenhum alerta. A consulta manual continua ativa."
        }

    Column(
        modifier =
            Modifier
                .fillMaxWidth()
                .padding(16.dp)
                .testTag("card-alert-permission"),
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Text(
            text = title,
            style = MaterialTheme.typography.titleMedium,
            color = if (granted) CompanionTokens.ConnectedAccent else CompanionTokens.WarningAccent,
        )
        Text(
            text = subtitle,
            style = MaterialTheme.typography.bodySmall,
            color = CompanionTokens.TextSecondary,
        )
        when {
            demoMode && granted -> {
                OutlinedButton(
                    onClick = { onToggleDemoPermission(false) },
                    border = BorderStroke(1.dp, CompanionTokens.ActionAccent),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = CompanionTokens.ActionAccent),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-alert-permission-action"),
                ) {
                    Text(
                        text = "Simular bloqueio",
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
            }
            demoMode -> {
                Button(
                    onClick = { onToggleDemoPermission(true) },
                    colors =
                        ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-alert-permission-action"),
                ) {
                    Text(
                        text = "Simular permissão",
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
            }
            granted -> {
                OutlinedButton(
                    onClick = onOpenSettings,
                    border = BorderStroke(1.dp, CompanionTokens.ActionAccent),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = CompanionTokens.ActionAccent),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-alert-permission-action"),
                ) {
                    Text(
                        text = "Abrir ajustes",
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
            }
            isPermanentlyDenied || !canRequestRuntimePermission -> {
                Button(
                    onClick = onOpenSettings,
                    colors =
                        ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-alert-permission-action"),
                ) {
                    Text(
                        text = "Abrir ajustes",
                        style = MaterialTheme.typography.bodyLarge,
                    )
                }
            }
            else -> {
                Button(
                    onClick = onRequestPermission,
                    colors =
                        ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-alert-permission-action"),
                ) {
                    Text(
                        text = "Permitir notificações",
                        style = MaterialTheme.typography.bodyLarge,
                    )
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
        modifier =
            Modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = 60.dp)
                .clickable(role = Role.Button, onClick = onClick)
                .testTag("alert-history-${record.accountId}-${record.metricId}")
                .padding(horizontal = 16.dp, vertical = 12.dp),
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
