package com.openusage.companion.ui.settings

import android.Manifest
import android.os.Build
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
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
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.CompanionRadioGroup
import com.openusage.companion.ui.components.CompanionRadioRow
import com.openusage.companion.ui.components.PermissionStatus
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.companion.ui.components.rememberRuntimePermissionsState
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard

@Composable
fun BluetoothPairingScreen(
    uiState: CompanionUiState,
    onBackToSettings: () -> Unit,
    onPairedSuccess: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    parentLabel: String = "Ajustes",
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    var selectedAddress by rememberSaveable { mutableStateOf(uiState.bluetoothDeviceAddress) }
    var selectedName by rememberSaveable { mutableStateOf(uiState.bluetoothHostLabel) }
    var codeInput by rememberSaveable { mutableStateOf("") }
    var permissionMessage by rememberSaveable { mutableStateOf<String?>(null) }
    val canSubmit = !uiState.isPairing && selectedAddress.isNotBlank() && codeInput.isNotBlank()
    val submitBluetoothPairing = {
        if (canSubmit) {
            onEvent(
                CompanionEvent.SubmitBluetoothPairing(
                    deviceAddress = selectedAddress,
                    hostLabel = selectedName,
                    code = codeInput,
                    onSuccess = onPairedSuccess,
                ),
            )
        }
    }

    val requiredPermissions =
        remember {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                listOf(Manifest.permission.BLUETOOTH_SCAN, Manifest.permission.BLUETOOTH_CONNECT)
            } else {
                emptyList()
            }
        }

    val bluetoothPermissions =
        rememberRuntimePermissionsState(
            permissions = requiredPermissions,
            onGranted = {
                permissionMessage = null
                onEvent(CompanionEvent.ScanBluetoothHosts)
            },
            onResult = { result ->
                permissionMessage =
                    when (result) {
                        PermissionStatus.Granted -> null
                        PermissionStatus.RetryableDenied ->
                            "Permissão de dispositivos próximos recusada. O Tailscale continua funcionando normalmente."
                        PermissionStatus.PermanentlyDenied ->
                            "O Android bloqueou novos pedidos de dispositivos próximos. Abra os ajustes do app para liberar o Bluetooth. O Tailscale continua funcionando normalmente."
                        PermissionStatus.NotRequested -> permissionMessage
                    }
            },
        )

    LazyColumn(
        modifier =
            modifier
                .fillMaxSize()
                .background(CompanionTokens.Background)
                .testTag("screen-bluetooth-pairing"),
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
                    text = "Adicionar por Bluetooth",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Conecte ao mesmo notebook Windows por Bluetooth autenticado e cifrado, sem precisar de Wi-Fi.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "scan-card") {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    OutlinedButton(
                        onClick = { bluetoothPermissions.request() },
                        enabled = !uiState.isScanningBluetooth && !uiState.isPairing,
                        border = BorderStroke(1.dp, CompanionTokens.ActionAccent),
                        colors = ButtonDefaults.outlinedButtonColors(contentColor = CompanionTokens.ActionAccent),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                .testTag("btn-scan-bluetooth"),
                    ) {
                        if (uiState.isScanningBluetooth) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                CircularProgressIndicator(
                                    modifier =
                                        Modifier
                                            .size(16.dp)
                                            .testTag("spinner-scan-bluetooth"),
                                    strokeWidth = 2.dp,
                                    color = LocalContentColor.current,
                                )
                                Text(
                                    text = "Buscando notebooks…",
                                    style = MaterialTheme.typography.bodyLarge,
                                )
                            }
                        } else {
                            Text(
                                text = "Buscar notebooks próximos",
                                style = MaterialTheme.typography.bodyLarge,
                            )
                        }
                    }

                    if (permissionMessage != null) {
                        Text(
                            text = permissionMessage!!,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }

                    if (bluetoothPermissions.isPermanentlyDenied) {
                        OutlinedButton(
                            onClick = { bluetoothPermissions.openAppSettings() },
                            border = BorderStroke(1.dp, CompanionTokens.WarningAccent),
                            colors = ButtonDefaults.outlinedButtonColors(contentColor = CompanionTokens.WarningAccent),
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                                    .testTag("btn-bluetooth-open-settings"),
                        ) {
                            Text(
                                text = "Abrir ajustes",
                                style = MaterialTheme.typography.bodyLarge,
                            )
                        }
                    }

                    if (uiState.discoveredBluetoothHosts.isNotEmpty()) {
                        CompanionRadioGroup {
                            uiState.discoveredBluetoothHosts.forEachIndexed { index, host ->
                                if (index > 0) GroupItemDivider()
                                CompanionRadioRow(
                                    title = host.displayName,
                                    subtitle = "Confirme o código e o Host ID no OpenUsage Windows",
                                    selected = selectedAddress == host.address,
                                    onClick = {
                                        selectedAddress = host.address
                                        selectedName = host.displayName
                                    },
                                    minHeight = 52.dp,
                                    contentPadding = PaddingValues(vertical = 8.dp),
                                )
                            }
                        }
                    }

                    OutlinedTextField(
                        value = codeInput,
                        onValueChange = { codeInput = it },
                        label = { Text("Código Bluetooth do Windows") },
                        placeholder = { Text("Digite o código de 6 dígitos") },
                        singleLine = true,
                        enabled = !uiState.isPairing,
                        isError = uiState.bluetoothError != null,
                        keyboardOptions =
                            KeyboardOptions(
                                imeAction = ImeAction.Done,
                            ),
                        keyboardActions =
                            KeyboardActions(
                                onDone = { submitBluetoothPairing() },
                            ),
                        modifier =
                            Modifier
                                .fillMaxWidth()
                                .testTag("input-ble-pair-code"),
                    )

                    if (uiState.bluetoothError != null) {
                        Text(
                            text = uiState.bluetoothError,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                        )
                    }

                    if (!uiState.isPairing && (selectedAddress.isBlank() || codeInput.isBlank())) {
                        val prereqHint =
                            when {
                                selectedAddress.isBlank() && codeInput.isBlank() ->
                                    "Selecione um PC encontrado e digite o código de 6 dígitos para parear."
                                selectedAddress.isBlank() ->
                                    "Selecione um PC encontrado para parear."
                                else ->
                                    "Digite o código de 6 dígitos exibido no Windows para parear."
                            }
                        Text(
                            text = prereqHint,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.TextSecondary,
                            modifier =
                                Modifier
                                    .fillMaxWidth()
                                    .testTag("text-ble-pair-prereq"),
                        )
                    }

                    Button(
                        onClick = submitBluetoothPairing,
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
                                .testTag("btn-submit-ble-pair"),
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
                                            .testTag("spinner-submit-ble-pair"),
                                    strokeWidth = 2.dp,
                                    color = LocalContentColor.current,
                                )
                                Text(
                                    text = "Pareando…",
                                    style = MaterialTheme.typography.bodyLarge,
                                )
                            }
                        } else {
                            Text(
                                text = "Confirmar e parear",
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
                    text = "1. No OpenUsage Windows, ative Compartilhar por Bluetooth.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "2. Clique em Gerar código Bluetooth para abrir a janela de 5 minutos.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "3. Confirme o Host ID nos dois aparelhos. Segredos nunca entram em anúncios ou logs.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }
    }
}
