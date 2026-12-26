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
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.withTimeoutOrNull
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

    private fun hasScanPermission(): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            ContextCompat.checkSelfPermission(appContext, Manifest.permission.BLUETOOTH_SCAN) ==
                PackageManager.PERMISSION_GRANTED
        } else {
            true
        }

    private fun hasConnectPermission(): Boolean =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            ContextCompat.checkSelfPermission(appContext, Manifest.permission.BLUETOOTH_CONNECT) ==
                PackageManager.PERMISSION_GRANTED
        } else {
            true
        }

    @SuppressLint("MissingPermission")
    override suspend fun scanForHosts(timeoutMs: Long): List<DiscoveredBluetoothHost> {
        val startedAtNanos = System.nanoTime()
        if (!hasScanPermission() || !hasConnectPermission()) {
            throw SecurityException("Permissão de dispositivos próximos não concedida.")
        }
        val adapter =
            bluetoothAdapter()
                ?: error("Bluetooth indisponível neste aparelho.")
        if (!adapter.isEnabled) {
            error("Ligue o Bluetooth para buscar o notebook.")
        }
        val scanner =
            adapter.bluetoothLeScanner
                ?: error("Scanner BLE indisponível.")

        return executeBleScan(
            scanWindowMs = timeoutMs,
            startedAtNanos = startedAtNanos,
            startScan = { filters, settings, callback -> scanner.startScan(filters, settings, callback) },
            stopScan = { callback -> scanner.stopScan(callback) },
        )
    }

    @SuppressLint("MissingPermission")
    internal suspend fun executeBleScan(
        scanWindowMs: Long,
        startedAtNanos: Long = System.nanoTime(),
        startScan: (List<ScanFilter>, ScanSettings, ScanCallback) -> Unit,
        stopScan: (ScanCallback) -> Unit,
    ): List<DiscoveredBluetoothHost> {
        val cappedWindowMs = scanWindowMs.coerceIn(0L, MAX_SCAN_WINDOW_MS)
        val scanLock = Any()
        val discovered = LinkedHashMap<String, DiscoveredBluetoothHost>()
        val scanFailure = CompletableDeferred<Int>()

        fun recordResult(result: ScanResult) {
            val device = result.device ?: return
            val address = device.address ?: return
            val name =
                runCatching { device.name }
                    .getOrNull()
                    ?.takeIf { it.isNotBlank() }
                    ?: "OpenUsage Windows"
            synchronized(scanLock) {
                discovered[address] = DiscoveredBluetoothHost(address = address, displayName = name)
            }
        }

        val callback =
            object : ScanCallback() {
                override fun onScanResult(
                    callbackType: Int,
                    result: ScanResult,
                ) {
                    recordResult(result)
                }

                override fun onBatchScanResults(results: MutableList<ScanResult>) {
                    for (result in results) {
                        recordResult(result)
                    }
                }

                override fun onScanFailed(errorCode: Int) {
                    scanFailure.complete(errorCode)
                }
            }

        val filter =
            ScanFilter
                .Builder()
                .setServiceUuid(ParcelUuid(BluetoothCompanionProtocol.SERVICE_UUID))
                .build()
        val settings =
            ScanSettings
                .Builder()
                .setScanMode(ScanSettings.SCAN_MODE_LOW_LATENCY)
                .build()

        startScan(listOf(filter), settings, callback)
        try {
            val elapsedMs = ((System.nanoTime() - startedAtNanos) / 1_000_000L).coerceAtLeast(0L)
            val remainingMs = (cappedWindowMs - elapsedMs).coerceAtLeast(0L)
            val failedErrorCode =
                when {
                    scanFailure.isCompleted -> scanFailure.await()
                    remainingMs > 0L -> withTimeoutOrNull(remainingMs) { scanFailure.await() }
                    else -> null
                }
            if (failedErrorCode != null) {
                error("Falha na busca Bluetooth (código $failedErrorCode).")
            }
        } finally {
            runCatching { stopScan(callback) }
        }
        return synchronized(scanLock) { discovered.values.toList() }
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
        val adapter =
            bluetoothAdapter()
                ?: error("Bluetooth indisponível neste aparelho.")
        if (!adapter.isEnabled) {
            error("Bluetooth desligado.")
        }

        val device =
            runCatching { adapter.getRemoteDevice(deviceAddress) }.getOrNull()
                ?: error("Endereço Bluetooth inválido.")

        return withTimeout(timeoutMs) {
            executeGattExchange(device, controlWrite)
        }
    }

    @SuppressLint("MissingPermission")
    @Suppress("DEPRECATION")
    internal suspend fun executeGattExchange(
        device: BluetoothDevice,
        controlWrite: ByteArray,
        connectGatt: (BluetoothDevice, BluetoothGattCallback) -> BluetoothGatt? = { dev, cb ->
            dev.connectGatt(appContext, false, cb, BluetoothDevice.TRANSPORT_LE)
        },
    ): BluetoothControlExchange =
        suspendCancellableCoroutine { cont ->
            val stateLock = Any()
            var controlPayload: ByteArray? = null
            val dataFrames = mutableListOf<ByteArray>()
            var expectedChunks = 0
            var finished = false
            var gattRef: BluetoothGatt? = null

            fun finishSuccess(control: ByteArray) {
                val snapshotFrames: List<ByteArray>
                val gattToClose: BluetoothGatt?
                synchronized(stateLock) {
                    if (finished) return
                    finished = true
                    snapshotFrames = dataFrames.toList()
                    gattToClose = gattRef
                    gattRef = null
                }
                val encrypted = device.bondState == BluetoothDevice.BOND_BONDED
                runCatching { gattToClose?.close() }
                if (cont.isActive) {
                    cont.resume(
                        BluetoothControlExchange(
                            controlPayload = control,
                            dataFrames = snapshotFrames,
                            isEncryptedAndAuthenticated = encrypted,
                        ),
                    )
                }
            }

            fun finishFailure(error: Throwable) {
                val gattToClose: BluetoothGatt?
                synchronized(stateLock) {
                    if (finished) return
                    finished = true
                    gattToClose = gattRef
                    gattRef = null
                }
                runCatching { gattToClose?.close() }
                if (cont.isActive) {
                    cont.resumeWithException(error)
                }
            }

            fun enableNotify(
                gatt: BluetoothGatt,
                characteristic: BluetoothGattCharacteristic,
            ): Boolean {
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

            fun writeControl(
                gatt: BluetoothGatt,
                characteristic: BluetoothGattCharacteristic,
            ) {
                val ok =
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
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

            val callback =
                object : BluetoothGattCallback() {
                    override fun onConnectionStateChange(
                        gatt: BluetoothGatt,
                        status: Int,
                        newState: Int,
                    ) {
                        if (status != BluetoothGatt.GATT_SUCCESS) {
                            finishFailure(IllegalStateException("Falha de conexão Bluetooth (status $status)."))
                            return
                        }
                        if (newState == BluetoothProfile.STATE_CONNECTED) {
                            if (synchronized(stateLock) { finished }) return
                            if (!gatt.requestMtu(BluetoothCompanionProtocol.DEFAULT_MTU)) {
                                gatt.discoverServices()
                            }
                        } else if (newState == BluetoothProfile.STATE_DISCONNECTED) {
                            if (!synchronized(stateLock) { finished }) {
                                finishFailure(IllegalStateException("Conexão Bluetooth encerrada antes do fim da leitura."))
                            }
                        }
                    }

                    override fun onMtuChanged(
                        gatt: BluetoothGatt,
                        mtu: Int,
                        status: Int,
                    ) {
                        if (synchronized(stateLock) { finished }) return
                        gatt.discoverServices()
                    }

                    override fun onServicesDiscovered(
                        gatt: BluetoothGatt,
                        status: Int,
                    ) {
                        if (status != BluetoothGatt.GATT_SUCCESS) {
                            finishFailure(IllegalStateException("Serviço OpenUsage não encontrado no notebook."))
                            return
                        }
                        val service = gatt.getService(BluetoothCompanionProtocol.SERVICE_UUID)
                        val discoveredControl = service?.getCharacteristic(BluetoothCompanionProtocol.CONTROL_CHAR_UUID)
                        val discoveredData = service?.getCharacteristic(BluetoothCompanionProtocol.DATA_CHAR_UUID)
                        if (discoveredControl == null || discoveredData == null) {
                            finishFailure(IllegalStateException("Serviço GATT do OpenUsage indisponível neste notebook."))
                            return
                        }
                        val shouldEnable =
                            synchronized(stateLock) {
                                if (finished) {
                                    false
                                } else {
                                    controlChar = discoveredControl
                                    dataChar = discoveredData
                                    step = 1
                                    true
                                }
                            }
                        if (!shouldEnable) return
                        if (!enableNotify(gatt, discoveredControl)) {
                            finishFailure(IllegalStateException("Falha ao assinar canal de controle Bluetooth."))
                        }
                    }

                    override fun onDescriptorWrite(
                        gatt: BluetoothGatt,
                        descriptor: BluetoothGattDescriptor,
                        status: Int,
                    ) {
                        if (status != BluetoothGatt.GATT_SUCCESS) {
                            finishFailure(IllegalStateException("Falha na autenticação/assinatura GATT (status $status)."))
                            return
                        }
                        var nextAction = 0
                        var targetChar: BluetoothGattCharacteristic? = null
                        synchronized(stateLock) {
                            if (finished) return
                            if (step == 1) {
                                step = 2
                                targetChar = dataChar
                                nextAction = 1
                            } else if (step == 2) {
                                step = 3
                                targetChar = controlChar
                                nextAction = 2
                            }
                        }
                        when (nextAction) {
                            1 -> {
                                val data = targetChar ?: return
                                if (!enableNotify(gatt, data)) {
                                    finishFailure(IllegalStateException("Falha ao assinar canal de dados Bluetooth."))
                                }
                            }

                            2 -> {
                                val ctrl = targetChar ?: return
                                writeControl(gatt, ctrl)
                            }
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

                    private fun handleNotify(
                        characteristic: BluetoothGattCharacteristic,
                        value: ByteArray,
                    ) {
                        when (characteristic.uuid) {
                            BluetoothCompanionProtocol.CONTROL_CHAR_UUID -> {
                                val copy = value.copyOf()
                                val parsed = runCatching { JSONObject(String(copy, Charsets.UTF_8)) }.getOrNull()
                                val ok = parsed?.optBoolean("ok", false) == true
                                val op = parsed?.optString("op", "")
                                val parsedExpectedChunks = if (ok && op == "snapshot") parsed.optInt("totalChunks", 0) else 0
                                val completedControl =
                                    synchronized(stateLock) {
                                        if (finished) {
                                            null
                                        } else {
                                            expectedChunks = parsedExpectedChunks
                                            if (controlPayload == null) {
                                                controlPayload = copy
                                            }
                                            if (expectedChunks <= 0 || dataFrames.size >= expectedChunks) {
                                                controlPayload
                                            } else {
                                                null
                                            }
                                        }
                                    }
                                if (completedControl != null) {
                                    finishSuccess(completedControl)
                                }
                            }

                            BluetoothCompanionProtocol.DATA_CHAR_UUID -> {
                                val copy = value.copyOf()
                                val completedControl =
                                    synchronized(stateLock) {
                                        if (finished) {
                                            null
                                        } else {
                                            dataFrames.add(copy)
                                            val ctrl = controlPayload
                                            if (ctrl != null && expectedChunks > 0 && dataFrames.size >= expectedChunks) {
                                                ctrl
                                            } else {
                                                null
                                            }
                                        }
                                    }
                                if (completedControl != null) {
                                    finishSuccess(completedControl)
                                }
                            }
                        }
                    }
                }

            cont.invokeOnCancellation {
                val gattToClose =
                    synchronized(stateLock) {
                        if (finished) return@synchronized null
                        finished = true
                        val gatt = gattRef
                        gattRef = null
                        gatt
                    }
                runCatching { gattToClose?.close() }
            }

            val connectedGatt = connectGatt(device, callback)
            if (connectedGatt == null) {
                finishFailure(IllegalStateException("Falha ao iniciar conexão Bluetooth."))
                return@suspendCancellableCoroutine
            }
            val shouldCloseImmediately =
                synchronized(stateLock) {
                    if (finished) {
                        true
                    } else {
                        gattRef = connectedGatt
                        false
                    }
                }
            if (shouldCloseImmediately) {
                runCatching { connectedGatt.close() }
            }
        }

    companion object {
        internal const val MAX_SCAN_WINDOW_MS = 6_000L
    }
}
