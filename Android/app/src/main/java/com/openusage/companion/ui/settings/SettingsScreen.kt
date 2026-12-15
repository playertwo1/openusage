package com.openusage.companion.ui.settings

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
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
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import com.openusage.companion.BuildConfig
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.PairingQrParser
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.TopBackAction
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
    onOpenAlerts: () -> Unit = {},
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    showDebugTools: Boolean = BuildConfig.DEBUG,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    var showDisconnectConfirmDialog by rememberSaveable { mutableStateOf(false) }

    LazyColumn(
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-settings"),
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
                        text = when {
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
                        text = when {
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
                    subtitle = if (uiState.isBluetoothPaired) {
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
                TransportMode.entries.forEachIndexed { index, mode ->
                    if (index > 0) GroupItemDivider()
                    val available = uiState.isTransportModeAvailable(mode)
                    val selected = uiState.transportMode == mode
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = 52.dp)
                            .clickable(enabled = available, role = Role.RadioButton) {
                                onEvent(CompanionEvent.SetTransportMode(mode))
                            }
                            .testTag("transport-${mode.name}")
                            .padding(horizontal = 16.dp, vertical = 10.dp),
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
                                text = mode.label,
                                style = MaterialTheme.typography.bodyMedium,
                                color = if (available) CompanionTokens.TextPrimary else CompanionTokens.TextSecondary,
                            )
                            if (!available) {
                                Text(
                                    text = "Não pareado",
                                    style = MaterialTheme.typography.labelMedium,
                                    color = CompanionTokens.TextSecondary,
                                )
                            }
                        }
                        RadioButton(selected = selected, onClick = null, enabled = available)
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
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = 60.dp)
                        .clickable(role = Role.Switch) {
                            onEvent(CompanionEvent.SetAlertsEnabled(!uiState.alertPrefs.alertsEnabled))
                        }
                        .testTag("settings-switch-alerts-enabled")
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
                            text = "Alertas de cota restante",
                            style = MaterialTheme.typography.bodyLarge,
                            color = CompanionTokens.TextPrimary,
                        )
                        Text(
                            text = if (uiState.alertPrefs.alertsEnabled) {
                                "Ativados para janelas e faixas selecionadas"
                            } else {
                                "Desativados neste aparelho"
                            },
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.TextSecondary,
                        )
                    }
                    Switch(
                        checked = uiState.alertPrefs.alertsEnabled,
                        onCheckedChange = null,
                        colors = SwitchDefaults.colors(
                            checkedThumbColor = CompanionTokens.TextPrimary,
                            checkedTrackColor = CompanionTokens.ConnectedAccent,
                        ),
                    )
                }
                GroupItemDivider()
                val bandSummary = if (uiState.alertPrefs.enabledRemainingBands.isEmpty()) {
                    "Nenhuma faixa selecionada"
                } else {
                    uiState.alertPrefs.enabledRemainingBands
                        .sortedByDescending { it.remainingPercent }
                        .joinToString(", ") { "${it.remainingPercent}%" }
                }
                SettingsNavRow(
                    title = "Janelas e faixas de alerta",
                    subtitle = "Restantes: $bandSummary",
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
                    SimulationScenario.entries.forEachIndexed { index, scenario ->
                        if (index > 0) {
                            GroupItemDivider()
                        }
                        val selected = uiState.isPaired && uiState.demoMode && uiState.activeScenario == scenario
                        Row(
                            modifier = Modifier
                                .fillMaxWidth()
                                .defaultMinSize(minHeight = 56.dp)
                                .clickable(role = Role.RadioButton) {
                                    onEvent(CompanionEvent.SelectScenario(scenario))
                                }
                                .testTag("scenario-${scenario.name}")
                                .padding(horizontal = 16.dp, vertical = 10.dp),
                            horizontalArrangement = Arrangement.SpaceBetween,
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(
                                text = scenario.title,
                                style = MaterialTheme.typography.bodyMedium,
                                color = CompanionTokens.TextPrimary,
                                modifier = Modifier.weight(1f),
                            )
                            RadioButton(selected = selected, onClick = null)
                        }
                    }
                }
            }
        }

        item(key = "danger-card") {
            GroupedCard {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = 56.dp)
                        .clickable(role = Role.Button) {
                            showDisconnectConfirmDialog = true
                        }
                        .testTag("btn-disconnect-wipe")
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
    prefilledHost: String? = null,
    prefilledCode: String? = null,
    onPrefillConsumed: () -> Unit = {},
) {
    val context = LocalContext.current
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    val urlValidator = remember { CompanionApiClient() }
    var hostInput by rememberSaveable {
        mutableStateOf(prefilledHost ?: uiState.hostUrl)
    }
    var codeInput by rememberSaveable { mutableStateOf(prefilledCode.orEmpty()) }
    var showScanner by rememberSaveable { mutableStateOf(false) }
    var scannerError by rememberSaveable { mutableStateOf<String?>(null) }

    LaunchedEffect(prefilledHost, prefilledCode) {
        if (!prefilledHost.isNullOrBlank() || !prefilledCode.isNullOrBlank()) {
            if (!prefilledHost.isNullOrBlank()) hostInput = prefilledHost
            if (!prefilledCode.isNullOrBlank()) codeInput = prefilledCode
            onPrefillConsumed()
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(
        contract = ActivityResultContracts.RequestPermission(),
    ) { granted ->
        if (granted) {
            scannerError = null
            showScanner = true
        } else {
            scannerError = "Permissão de câmera negada. Você pode digitar o endereço e o código manualmente."
        }
    }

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
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-pairing"),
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
                        onClick = {
                            val hasCamera = ContextCompat.checkSelfPermission(
                                context,
                                Manifest.permission.CAMERA,
                            ) == PackageManager.PERMISSION_GRANTED
                            if (hasCamera) {
                                scannerError = null
                                showScanner = true
                            } else {
                                permissionLauncher.launch(Manifest.permission.CAMERA)
                            }
                        },
                        border = BorderStroke(1.dp, CompanionTokens.ActionAccent),
                        colors = ButtonDefaults.outlinedButtonColors(
                            contentColor = CompanionTokens.ActionAccent,
                        ),
                        modifier = Modifier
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
                        )
                    }
                    OutlinedTextField(
                        value = hostInput,
                        onValueChange = { hostInput = it },
                        label = { Text("Endereço Tailscale do PC") },
                        placeholder = { Text("seu-pc.sua-rede.ts.net:8444") },
                        singleLine = true,
                        modifier = Modifier
                            .fillMaxWidth()
                            .testTag("input-host-url"),
                    )
                    OutlinedTextField(
                        value = codeInput,
                        onValueChange = { codeInput = it },
                        label = { Text("Código de pareamento") },
                        placeholder = { Text("Digite o código mostrado no PC") },
                        singleLine = true,
                        modifier = Modifier
                            .fillMaxWidth()
                            .testTag("input-pair-code"),
                    )
                    if (uiState.pairingError != null) {
                        Text(
                            text = uiState.pairingError,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                        )
                    }
                    Button(
                        onClick = {
                            onEvent(
                                CompanionEvent.SubmitPairing(
                                    hostUrl = hostInput,
                                    code = codeInput,
                                    onSuccess = onPairedSuccess,
                                ),
                            )
                        },
                        colors = ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                        modifier = Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-submit-pair"),
                    ) {
                        Text(
                            text = "Conectar",
                            style = MaterialTheme.typography.bodyLarge,
                        )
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
                    text = "2. Clique em Generate Code para exibir o código e o QR.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "3. Com o Tailscale ativo no Galaxy, toque em Escanear QR Code.",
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

@Composable
private fun SettingsNavRow(
    title: String,
    subtitle: String,
    onClick: () -> Unit,
    testTag: String,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .defaultMinSize(minHeight = 60.dp)
            .clickable(role = Role.Button, onClick = onClick)
            .testTag(testTag)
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
