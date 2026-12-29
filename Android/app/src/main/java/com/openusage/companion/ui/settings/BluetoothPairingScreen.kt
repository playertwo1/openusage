package com.openusage.companion.ui.settings

import android.Manifest
import android.os.Build
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.CompanionRadioGroup
import com.openusage.companion.ui.components.CompanionRadioRow
import com.openusage.companion.ui.components.PermissionStatus
import com.openusage.companion.ui.components.rememberRuntimePermissionsState
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider

@Composable
fun BluetoothPairingScreen(
    uiState: CompanionUiState,
    onBackToSettings: () -> Unit,
    onPairedSuccess: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    parentLabel: String = "Ajustes",
) {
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

    PairingScreenScaffold(
        screenTestTag = "screen-bluetooth-pairing",
        parentLabel = parentLabel,
        onBack = onBackToSettings,
        title = "Adicionar por Bluetooth",
        subtitle = "Conecte ao mesmo notebook Windows por Bluetooth autenticado e cifrado, sem precisar de Wi-Fi.",
        formItemKey = "scan-card",
        steps =
            listOf(
                "1. No OpenUsage Windows, ative Compartilhar por Bluetooth.",
                "2. Clique em Gerar código Bluetooth para abrir a janela de 5 minutos.",
                "3. Confirme o Host ID nos dois aparelhos. Segredos nunca entram em anúncios ou logs.",
            ),
        modifier = modifier,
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
            PairingBusyButtonContent(
                isBusy = uiState.isScanningBluetooth,
                busyLabel = "Buscando notebooks…",
                idleLabel = "Buscar notebooks próximos",
                spinnerTestTag = "spinner-scan-bluetooth",
            )
        }

        if (permissionMessage != null) {
            PairingLiveWarningText(text = permissionMessage!!)
        }

        if (bluetoothPermissions.isPermanentlyDenied) {
            PairingOpenSettingsButton(
                onClick = { bluetoothPermissions.openAppSettings() },
                testTag = "btn-bluetooth-open-settings",
            )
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
            PairingLiveWarningText(text = uiState.bluetoothError)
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
            PairingPrerequisiteHint(
                text = prereqHint,
                testTag = "text-ble-pair-prereq",
            )
        }

        PairingSubmitButton(
            onClick = submitBluetoothPairing,
            enabled = canSubmit,
            isBusy = uiState.isPairing,
            busyLabel = "Pareando…",
            idleLabel = "Confirmar e parear",
            buttonTestTag = "btn-submit-ble-pair",
            spinnerTestTag = "spinner-submit-ble-pair",
        )
    }
}
