package com.openusage.companion.network

import android.Manifest
import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothGattDescriptor
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanFilter
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.Context
import android.content.pm.PackageManager
import android.os.Build
import android.os.ParcelUuid
import androidx.core.content.ContextCompat
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

/**
 * Android BLE Central GATT transport for communicating with OpenUsage Windows peripheral.
 * Requires Nearby Devices runtime permissions on Android 12+ and never falls back to unencrypted links.
 */
class AndroidBleGattTransport(
    private val appContext: Context,
) : BluetoothGattTransport {

    private fun bluetoothAdapter(): BluetoothAdapter? {
        val manager = appContext.getSystemService(Context.BLUETOOTH_SERVICE) as? BluetoothManager
        return manager?.adapter
    }

    private fun hasScanPermission(): Boolean {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            ContextCompat.checkSelfPermission(appContext, Manifest.permission.BLUETOOTH_SCAN) ==
                PackageManager.PERMISSION_GRANTED
        } else {
            true
        }
    }

    private fun hasConnectPermission(): Boolean {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            ContextCompat.checkSelfPermission(appContext, Manifest.permission.BLUETOOTH_CONNECT) ==
                PackageManager.PERMISSION_GRANTED
        } else {
            true
        }
    }

    @SuppressLint("MissingPermission")
    override suspend fun scanForHosts(timeoutMs: Long): List<DiscoveredBluetoothHost> {
        if (!hasScanPermission() || !hasConnectPermission()) {
            throw SecurityException("Permissão de dispositivos próximos não concedida.")
        }
        val adapter = bluetoothAdapter()
            ?: throw IllegalStateException("Bluetooth indisponível neste aparelho.")
        if (!adapter.isEnabled) {
            throw IllegalStateException("Ligue o Bluetooth para buscar o notebook.")
        }
        val scanner = adapter.bluetoothLeScanner
            ?: throw IllegalStateException("Scanner BLE indisponível.")

        val discovered = LinkedHashMap<String, DiscoveredBluetoothHost>()
        val callback = object : ScanCallback() {
            override fun onScanResult(callbackType: Int, result: ScanResult) {
                val device = result.device ?: return
                val address = device.address ?: return
                val name = runCatching { device.name }.getOrNull()
                    ?.takeIf { it.isNotBlank() }
                    ?: "OpenUsage Windows"
                discovered[address] = DiscoveredBluetoothHost(address = address, displayName = name)
            }
        }

        val filter = ScanFilter.Builder()
            .setServiceUuid(ParcelUuid(BluetoothCompanionProtocol.SERVICE_UUID))
            .build()
        val settings = ScanSettings.Builder()
            .setScanMode(ScanSettings.SCAN_MODE_LOW_LATENCY)
            .build()

        scanner.startScan(listOf(filter), settings, callback)
        try {
            delay(timeoutMs.coerceIn(1_500L, 6_000L))
        } finally {
            runCatching { scanner.stopScan(callback) }
        }
        return discovered.values.toList()
    }

    @SuppressLint("MissingPermission")
    override suspend fun exchange(
        deviceAddress: String,
        controlWrite: ByteArray,
        timeoutMs: Long,
    ): BluetoothControlExchange {
        if (!hasConnectPermission()) {
            throw SecurityException("Permissão de conexão Bluetooth não concedida.")
        }
        val adapter = bluetoothAdapter()
            ?: throw IllegalStateException("Bluetooth indisponível neste aparelho.")
        if (!adapter.isEnabled) {
            throw IllegalStateException("Bluetooth desligado.")
        }

        val device = runCatching { adapter.getRemoteDevice(deviceAddress) }.getOrNull()
            ?: throw IllegalStateException("Endereço Bluetooth inválido.")

        return withTimeout(timeoutMs) {
            executeGattExchange(device, controlWrite)
        }
    }

    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    private suspend fun executeGattExchange(
        device: BluetoothDevice,
        controlWrite: ByteArray,
    ): BluetoothControlExchange = suspendCancellableCoroutine { cont ->
        val controlPayload = CompletableDeferred<ByteArray>()
        val dataFrames = mutableListOf<ByteArray>()
        var expectedChunks = 0
        var finished = false
        var gattRef: BluetoothGatt? = null

        fun finishSuccess(control: ByteArray) {
            if (finished) return
            finished = true
            val encrypted = device.bondState == BluetoothDevice.BOND_BONDED
            runCatching { gattRef?.close() }
            if (cont.isActive) {
                cont.resume(
                    BluetoothControlExchange(
                        controlPayload = control,
                        dataFrames = dataFrames.toList(),
                        isEncryptedAndAuthenticated = encrypted,
                    ),
                )
            }
        }

        fun finishFailure(error: Throwable) {
            if (finished) return
            finished = true
            runCatching { gattRef?.close() }
            if (cont.isActive) {
                cont.resumeWithException(error)
            }
        }

        fun enableNotify(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic): Boolean {
            if (!gatt.setCharacteristicNotification(characteristic, true)) return false
            val cccd = characteristic.getDescriptor(BluetoothCompanionProtocol.CCCD_UUID) ?: return false
            return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                gatt.writeDescriptor(cccd, BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE) ==
                    android.bluetooth.BluetoothStatusCodes.SUCCESS
            } else {
                cccd.value = BluetoothGattDescriptor.ENABLE_NOTIFICATION_VALUE
                gatt.writeDescriptor(cccd)
            }
        }

        fun writeControl(gatt: BluetoothGatt, characteristic: BluetoothGattCharacteristic) {
            val ok = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                gatt.writeCharacteristic(
                    characteristic,
                    controlWrite,
                    BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT,
                ) == android.bluetooth.BluetoothStatusCodes.SUCCESS
            } else {
                characteristic.writeType = BluetoothGattCharacteristic.WRITE_TYPE_DEFAULT
                characteristic.value = controlWrite
                gatt.writeCharacteristic(characteristic)
            }
            if (!ok) finishFailure(IllegalStateException("Falha ao enviar comando Bluetooth."))
        }

        var controlChar: BluetoothGattCharacteristic? = null
        var dataChar: BluetoothGattCharacteristic? = null
        var step = 0

        val callback = object : BluetoothGattCallback() {
            override fun onConnectionStateChange(gatt: BluetoothGatt, status: Int, newState: Int) {
                if (status != BluetoothGatt.GATT_SUCCESS) {
                    finishFailure(IllegalStateException("Falha de conexão Bluetooth (status $status)."))
                    return
                }
                if (newState == BluetoothProfile.STATE_CONNECTED) {
                    if (!gatt.requestMtu(BluetoothCompanionProtocol.DEFAULT_MTU)) {
                        gatt.discoverServices()
                    }
                } else if (newState == BluetoothProfile.STATE_DISCONNECTED && !finished) {
                    finishFailure(IllegalStateException("Conexão Bluetooth encerrada antes do fim da leitura."))
                }
            }

            override fun onMtuChanged(gatt: BluetoothGatt, mtu: Int, status: Int) {
                gatt.discoverServices()
            }

            override fun onServicesDiscovered(gatt: BluetoothGatt, status: Int) {
                if (status != BluetoothGatt.GATT_SUCCESS) {
                    finishFailure(IllegalStateException("Serviço OpenUsage não encontrado no notebook."))
                    return
                }
                val service = gatt.getService(BluetoothCompanionProtocol.SERVICE_UUID)
                controlChar = service?.getCharacteristic(BluetoothCompanionProtocol.CONTROL_CHAR_UUID)
                dataChar = service?.getCharacteristic(BluetoothCompanionProtocol.DATA_CHAR_UUID)
                val ctrl = controlChar
                if (ctrl == null || dataChar == null) {
                    finishFailure(IllegalStateException("Serviço GATT do OpenUsage indisponível neste notebook."))
                    return
                }
                step = 1
                if (!enableNotify(gatt, ctrl)) {
                    finishFailure(IllegalStateException("Falha ao assinar canal de controle Bluetooth."))
                }
            }

            override fun onDescriptorWrite(gatt: BluetoothGatt, descriptor: BluetoothGattDescriptor, status: Int) {
                if (status != BluetoothGatt.GATT_SUCCESS) {
                    finishFailure(IllegalStateException("Falha na autenticação/assinatura GATT (status $status)."))
                    return
                }
                if (step == 1) {
                    step = 2
                    val data = dataChar ?: return
                    if (!enableNotify(gatt, data)) {
                        finishFailure(IllegalStateException("Falha ao assinar canal de dados Bluetooth."))
                    }
                } else if (step == 2) {
                    step = 3
                    val ctrl = controlChar ?: return
                    writeControl(gatt, ctrl)
                }
            }

            override fun onCharacteristicChanged(
                gatt: BluetoothGatt,
                characteristic: BluetoothGattCharacteristic,
                value: ByteArray,
            ) {
                handleNotify(characteristic, value)
            }

            @Deprecated("Deprecated in Java")
            override fun onCharacteristicChanged(
                gatt: BluetoothGatt,
                characteristic: BluetoothGattCharacteristic,
            ) {
                handleNotify(characteristic, characteristic.value ?: ByteArray(0))
            }

            private fun handleNotify(characteristic: BluetoothGattCharacteristic, value: ByteArray) {
                when (characteristic.uuid) {
                    BluetoothCompanionProtocol.CONTROL_CHAR_UUID -> {
                        val parsed = runCatching { JSONObject(String(value, Charsets.UTF_8)) }.getOrNull()
                        val ok = parsed?.optBoolean("ok", false) == true
                        val op = parsed?.optString("op", "")
                        expectedChunks = if (ok && op == "snapshot") parsed.optInt("totalChunks", 0) else 0
                        controlPayload.complete(value)
                        if (expectedChunks <= 0 || dataFrames.size >= expectedChunks) {
                            finishSuccess(value)
                        }
                    }

                    BluetoothCompanionProtocol.DATA_CHAR_UUID -> {
                        dataFrames.add(value.copyOf())
                        if (controlPayload.isCompleted && expectedChunks > 0 && dataFrames.size >= expectedChunks) {
                            finishSuccess(controlPayload.getCompleted())
                        }
                    }
                }
            }
        }

        gattRef = device.connectGatt(appContext, false, callback, BluetoothDevice.TRANSPORT_LE)
        cont.invokeOnCancellation {
            finished = true
            runCatching { gattRef?.close() }
        }
    }
}
