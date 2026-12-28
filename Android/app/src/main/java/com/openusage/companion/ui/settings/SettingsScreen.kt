package com.openusage.companion.ui.settings

import android.Manifest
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
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import com.openusage.companion.BuildConfig
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.PairingQrParser
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.CompanionRadioGroup
import com.openusage.companion.ui.components.CompanionRadioRow
import com.openusage.companion.ui.components.CompanionSwitchRow
import com.openusage.companion.ui.components.PermissionStatus
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.companion.ui.components.rememberRuntimePermissionState
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard

@Composable
fun SettingsScreen(
    uiState: CompanionUiState,
    onBackToCotas: () -> Unit,
    onOpenPairing: () -> Unit,
    onOpenBluetoothPairing: () -> Unit,
    onOpenFavorites: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    onOpenAlerts: () -> Unit = {},
    showDebugTools: Boolean = BuildConfig.DEBUG,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    var showDisconnectConfirmDialog by rememberSaveable { mutableStateOf(false) }

    LazyColumn(
        modifier =
            modifier
                .fillMaxSize()
                .background(CompanionTokens.Background)
                .testTag("screen-settings"),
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
                TopBackAction(parentLabel = "Cotas", onBack = onBackToCotas)
                Text(
                    text = "Ajustes",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Conexão privada via Bluetooth ou Tailscale e preferências locais.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "conn-title") {
            Text(
                text = "Conexão com o PC",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "conn-card") {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Text(
                        text =
                            when {
                                uiState.isPaired && uiState.demoMode -> "Host pareado (simulado)"
                                uiState.isBluetoothPaired && uiState.isTailscalePaired -> "Bluetooth e Tailscale pareados"
                                uiState.isBluetoothPaired -> "Host pareado via Bluetooth"
                                uiState.isTailscalePaired -> "Host pareado via Tailscale"
                                else -> "Não conectado"
                            },
                        style = MaterialTheme.typography.bodyLarge,
                        color = CompanionTokens.TextPrimary,
                    )
                    Text(
                        text =
                            when {
                                uiState.hostUrl.isNotBlank() && uiState.hostId.isNotBlank() ->
                                    "${uiState.hostUrl} · ${uiState.hostId}"
                                uiState.hostUrl.isNotBlank() -> uiState.hostUrl
                                uiState.hostId.isNotBlank() -> "${uiState.bluetoothHostLabel.ifBlank { "Notebook" }} · ${uiState.hostId}"
                                else -> "Nenhum PC pareado neste celular."
                            },
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                }
                GroupItemDivider()
                SettingsNavRow(
                    title = "Conectar ao PC (Tailscale)",
                    subtitle = "QR Code ou endereço Tailscale e código descartável",
                    onClick = onOpenPairing,
                    testTag = "nav-pairing",
                )
                GroupItemDivider()
                SettingsNavRow(
                    title = "Adicionar por Bluetooth",
                    subtitle =
                        if (uiState.isBluetoothPaired) {
                            "Pareado: ${uiState.bluetoothHostLabel.ifBlank { "Notebook Windows" }}"
                        } else {
                            "Conectar perto do notebook sem Wi-Fi ou internet"
                        },
                    onClick = onOpenBluetoothPairing,
                    testTag = "nav-bluetooth-pairing",
                )
            }
        }

        item(key = "transport-title") {
            Text(
                text = "Canal de conexão",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "transport-card") {
            val activeModeAvailable = uiState.isTransportModeAvailable(uiState.transportMode)
            LaunchedEffect(
                uiState.transportMode,
                uiState.isTailscalePaired,
                uiState.isBluetoothPaired,
                uiState.isLanAvailable,
                uiState.hasTailscaleToken,
                uiState.hasBluetoothToken,
                uiState.hasLanToken,
            ) {
                if (uiState.transportMode != TransportMode.AUTO && !activeModeAvailable) {
                    onEvent(CompanionEvent.SetTransportMode(TransportMode.AUTO))
                }
            }
            GroupedCard {
                CompanionRadioGroup {
                    TransportMode.entries.forEachIndexed { index, mode ->
                        if (index > 0) GroupItemDivider()
                        val available = uiState.isTransportModeAvailable(mode)
                        CompanionRadioRow(
                            title = mode.label,
                            subtitle = if (available) null else "Não pareado",
                            selected = uiState.transportMode == mode,
                            enabled = available,
                            onClick = { onEvent(CompanionEvent.SetTransportMode(mode)) },
                            minHeight = 52.dp,
                            titleStyle = MaterialTheme.typography.bodyMedium,
                            modifier = Modifier.testTag("transport-${mode.name}"),
                        )
                    }
                }
            }
        }

        item(key = "widget-title") {
            Text(
                text = "Widget 4 × 2",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "widget-card") {
            GroupedCard {
                SettingsNavRow(
                    title = "Favoritos do widget",
                    subtitle = "${uiState.favorites.size} de ${CompanionUiState.MAX_FAVORITES} selecionados",
                    onClick = onOpenFavorites,
                    testTag = "nav-favorites",
                )
            }
        }

        item(key = "alerts-title") {
            Text(
                text = "Alertas de cota",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "alerts-card") {
            GroupedCard {
                CompanionSwitchRow(
                    title = "Alertas de cota restante",
                    subtitle =
                        if (uiState.alertPrefs.alertsEnabled) {
                            "Ativados para janelas e faixas selecionadas"
                        } else {
                            "Desativados neste aparelho"
                        },
                    checked = uiState.alertPrefs.alertsEnabled,
                    onCheckedChange = { onEvent(CompanionEvent.SetAlertsEnabled(it)) },
                    modifier = Modifier.testTag("settings-switch-alerts-enabled"),
                )
                GroupItemDivider()
                SettingsNavRow(
                    title = "Janelas e faixas de alerta",
                    subtitle = formatSettingsAlertSummary(uiState.alertPrefs),
                    onClick = onOpenAlerts,
                    testTag = "nav-settings-alerts",
                )
            }
        }

        if (showDebugTools) {
            item(key = "sim-title") {
                Text(
                    text = "Cenário simulado (M1)",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextPrimary,
                )
            }

            item(key = "sim-card") {
                GroupedCard {
                    CompanionRadioGroup {
                        SimulationScenario.entries.forEachIndexed { index, scenario ->
                            if (index > 0) {
                                GroupItemDivider()
                            }
                            val selected = uiState.isPaired && uiState.demoMode && uiState.activeScenario == scenario
                            CompanionRadioRow(
                                title = scenario.title,
                                selected = selected,
                                onClick = { onEvent(CompanionEvent.SelectScenario(scenario)) },
                                minHeight = 56.dp,
                                modifier = Modifier.testTag("scenario-${scenario.name}"),
                            )
                        }
                    }
                }
            }
        }

        item(key = "danger-card") {
            GroupedCard {
                Row(
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = 56.dp)
                            .clickable(role = Role.Button) {
                                showDisconnectConfirmDialog = true
                            }.testTag("btn-disconnect-wipe")
                            .padding(horizontal = 16.dp, vertical = 14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "Desconectar e apagar dados locais",
                        style = MaterialTheme.typography.bodyLarge,
                        color = CompanionTokens.DestructiveAccent,
                    )
                }
            }
        }
    }

    if (showDisconnectConfirmDialog) {
        AlertDialog(
            onDismissRequest = { showDisconnectConfirmDialog = false },
            modifier = Modifier.testTag("dialog-disconnect-wipe"),
            containerColor = Color(0xFF2A2A2C),
            title = {
                Text(
                    text = "Desconectar e apagar dados locais?",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.TextPrimary,
                )
            },
            text = {
                Text(
                    text = "Isso remove as credenciais pareadas, o cache local de cotas, o histórico de alertas e os favoritos do widget neste aparelho.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            },
            dismissButton = {
                TextButton(
                    onClick = { showDisconnectConfirmDialog = false },
                    modifier = Modifier.testTag("btn-disconnect-wipe-cancel"),
                ) {
                    Text(
                        text = "Cancelar",
                        color = CompanionTokens.TextSecondary,
                    )
                }
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        showDisconnectConfirmDialog = false
                        onEvent(CompanionEvent.DisconnectAndWipe)
                    },
                    modifier = Modifier.testTag("btn-disconnect-wipe-confirm"),
                ) {
                    Text(
                        text = "Desconectar e apagar",
                        color = CompanionTokens.DestructiveAccent,
                        fontWeight = FontWeight.SemiBold,
                    )
                }
            },
        )
    }
}

@Composable
fun PairingScreen(
    uiState: CompanionUiState,
    onBackToSettings: () -> Unit,
    onPairedSuccess: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    parentLabel: String = "Ajustes",
    prefilledHost: String? = null,
    prefilledCode: String? = null,
    onPrefillConsumed: () -> Unit = {},
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val urlValidator = remember { CompanionApiClient() }
    val codeFocusRequester = remember { FocusRequester() }
    var hostInput by rememberSaveable {
        mutableStateOf(prefilledHost ?: uiState.hostUrl)
    }
    var codeInput by rememberSaveable { mutableStateOf(prefilledCode.orEmpty()) }
    var showScanner by rememberSaveable { mutableStateOf(false) }
    var scannerError by rememberSaveable { mutableStateOf<String?>(null) }
    val canSubmit = !uiState.isPairing && hostInput.isNotBlank() && codeInput.isNotBlank()
    val submitPairing = {
        if (canSubmit) {
            onEvent(
                CompanionEvent.SubmitPairing(
                    hostUrl = hostInput,
                    code = codeInput,
                    onSuccess = onPairedSuccess,
                ),
            )
        }
    }

    LaunchedEffect(prefilledHost, prefilledCode) {
        if (!prefilledHost.isNullOrBlank() || !prefilledCode.isNullOrBlank()) {
            if (!prefilledHost.isNullOrBlank()) hostInput = prefilledHost
            if (!prefilledCode.isNullOrBlank()) codeInput = prefilledCode
            onPrefillConsumed()
        }
    }

    val cameraPermission =
        rememberRuntimePermissionState(
            permission = Manifest.permission.CAMERA,
            onGranted = {
                scannerError = null
                showScanner = true
            },
            onResult = { result ->
                scannerError =
                    when (result) {
                        PermissionStatus.Granted -> null
                        PermissionStatus.RetryableDenied ->
                            "Permissão de câmera negada. Você pode digitar o endereço e o código manualmente."
                        PermissionStatus.PermanentlyDenied ->
                            "O Android bloqueou novos pedidos de câmera. Abra os ajustes do app para permitir a câmera ou digite o endereço e o código manualmente."
                        PermissionStatus.NotRequested -> scannerError
                    }
            },
        )

    if (showScanner) {
        QrScannerOverlay(
            errorMessage = scannerError,
            onQrDecoded = { rawQr ->
                val parsed = PairingQrParser.parse(rawQr, urlValidator::validateHostUrl)
                if (parsed == null) {
                    scannerError = "QR inválido. Escaneie o QR exibido em Settings no OpenUsage Windows."
                    false
                } else {
                    hostInput = parsed.hostUrl
                    codeInput = parsed.code
                    scannerError = null
                    showScanner = false
                    onEvent(
                        CompanionEvent.SubmitPairing(
                            hostUrl = parsed.hostUrl,
                            code = parsed.code,
                            onSuccess = onPairedSuccess,
                        ),
                    )
                    true
                }
            },
            onClose = {
                scannerError = null
                showScanner = false
            },
            modifier = modifier,
        )
        return
    }

    LazyColumn(
        modifier =
            modifier
                .fillMaxSize()
                .background(CompanionTokens.Background)
                .testTag("screen-pairing"),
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
                TopBackAction(parentLabel = parentLabel, onBack = onBackToSettings)
                Text(
                    text = "Conectar ao PC",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Escaneie o QR Code no OpenUsage Windows ou informe seu MagicDNS.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "form") {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    OutlinedButton(
                        onClick = { cameraPermission.request() },
                        enabled = !uiState.isPairing,
                        border = BorderStroke(1.dp, CompanionTokens.ActionAccent),
                        colors =
                            ButtonDefaults.outlinedButtonColors(
                                contentColor = CompanionTokens.ActionAccent,
                            ),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                .testTag("btn-scan-qr"),
                    ) {
                        Text(
                            text = "Escanear QR Code",
                            style = MaterialTheme.typography.bodyLarge,
                        )
                    }
                    if (scannerError != null) {
                        Text(
                            text = scannerError!!,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }
                    if (cameraPermission.isPermanentlyDenied) {
                        OutlinedButton(
                            onClick = { cameraPermission.openAppSettings() },
                            border = BorderStroke(1.dp, CompanionTokens.WarningAccent),
                            colors =
                                ButtonDefaults.outlinedButtonColors(
                                    contentColor = CompanionTokens.WarningAccent,
                                ),
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                    .testTag("btn-camera-open-settings"),
                        ) {
                            Text(
                                text = "Abrir ajustes",
                                style = MaterialTheme.typography.bodyLarge,
                            )
                        }
                    }
                    OutlinedTextField(
                        value = hostInput,
                        onValueChange = { hostInput = it },
                        label = { Text("Endereço Tailscale do PC") },
                        placeholder = { Text("seu-pc.sua-rede.ts.net:8444") },
                        singleLine = true,
                        enabled = !uiState.isPairing,
                        isError = uiState.pairingError != null,
                        keyboardOptions =
                            KeyboardOptions(
                                keyboardType = KeyboardType.Uri,
                                imeAction = ImeAction.Next,
                            ),
                        keyboardActions =
                            KeyboardActions(
                                onNext = { codeFocusRequester.requestFocus() },
                            ),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .testTag("input-host-url"),
                    )
                    OutlinedTextField(
                        value = codeInput,
                        onValueChange = { codeInput = it },
                        label = { Text("Código de pareamento") },
                        placeholder = { Text("Digite o código mostrado no PC") },
                        singleLine = true,
                        enabled = !uiState.isPairing,
                        isError = uiState.pairingError != null,
                        keyboardOptions =
                            KeyboardOptions(
                                imeAction = ImeAction.Done,
                            ),
                        keyboardActions =
                            KeyboardActions(
                                onDone = { submitPairing() },
                            ),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .focusRequester(codeFocusRequester)
                                .testTag("input-pair-code"),
                    )
                    if (uiState.pairingError != null) {
                        Text(
                            text = uiState.pairingError,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }
                    if (!uiState.isPairing && (hostInput.isBlank() || codeInput.isBlank())) {
                        val prereqHint =
                            when {
                                hostInput.isBlank() && codeInput.isBlank() ->
                                    "Informe o endereço Tailscale do PC e o código de pareamento para conectar."
                                hostInput.isBlank() ->
                                    "Informe o endereço Tailscale do PC para conectar."
                                else ->
                                    "Digite o código de pareamento exibido no Windows para conectar."
                            }
                        Text(
                            text = prereqHint,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.TextSecondary,
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .testTag("text-pair-prereq"),
                        )
                    }
                    Button(
                        onClick = submitPairing,
                        enabled = canSubmit,
                        colors =
                            ButtonDefaults.buttonColors(
                                containerColor = CompanionTokens.ActionAccent,
                                contentColor = CompanionTokens.Background,
                            ),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                .testTag("btn-submit-pair"),
                    ) {
                        if (uiState.isPairing) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                CircularProgressIndicator(
                                    modifier =
                                        Modifier
                                            .size(16.dp)
                                            .testTag("spinner-submit-pair"),
                                    strokeWidth = 2.dp,
                                    color = LocalContentColor.current,
                                )
                                Text(
                                    text = "Conectando…",
                                    style = MaterialTheme.typography.bodyLarge,
                                )
                            }
                        } else {
                            Text(
                                text = "Conectar",
                                style = MaterialTheme.typography.bodyLarge,
                            )
                        }
                    }
                }
            }
        }

        item(key = "steps") {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    text = "1. Abra OpenUsage no Windows e ative o Android Companion.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "2. Clique em Gerar código para exibir o código e o QR.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "3. Com o Tailscale ativo neste celular, toque em Escanear QR Code.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "Nenhuma senha do Codex, Claude ou Google é enviada para o celular.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
        }
    }
}

private fun formatSettingsAlertSummary(prefs: com.openusage.companion.data.AlertPreferences): String {
    if (!prefs.alertsEnabled && !prefs.enableResetNotifications) {
        return "Alertas desativados"
    }
    if (!prefs.enable5hWindow && !prefs.enableWeeklyWindow) {
        return "Nenhuma janela ativa — nenhum alerta será emitido"
    }
    if (prefs.alertsEnabled && prefs.enabledRemainingBands.isEmpty() && !prefs.enableResetNotifications) {
        return "Nenhuma faixa ativa — nenhum alerta será emitido"
    }
    val parts = mutableListOf<String>()
    if (prefs.alertsEnabled) {
        val bandSummary =
            if (prefs.enabledRemainingBands.isEmpty()) {
                "nenhuma faixa"
            } else {
                prefs.enabledRemainingBands
                    .sortedByDescending { it.remainingPercent }
                    .joinToString(", ") { "${it.remainingPercent}%" }
            }
        parts.add("Restantes: $bandSummary")
    }
    if (prefs.enableResetNotifications) {
        parts.add("Reinício ativado")
    }
    val windows =
        when {
            prefs.enable5hWindow && prefs.enableWeeklyWindow -> "Janelas: 5 h e semanal"
            prefs.enable5hWindow -> "Janela: 5 h"
            else -> "Janela: semanal"
        }
    parts.add(windows)
    return parts.joinToString(" · ")
}

@Composable
private fun SettingsNavRow(
    title: String,
    subtitle: String,
    onClick: () -> Unit,
    testTag: String,
) {
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = 60.dp)
                .clickable(role = Role.Button, onClick = onClick)
                .testTag(testTag)
                .padding(horizontal = 16.dp, vertical = 12.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(
            modifier =
                Modifier
                    .weight(1f)
                    .padding(end = 12.dp),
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
        Text(
            text = "›",
            style = MaterialTheme.typography.titleMedium,
            color = CompanionTokens.TextSecondary,
            modifier = Modifier.clearAndSetSemantics {},
        )
    }
}
