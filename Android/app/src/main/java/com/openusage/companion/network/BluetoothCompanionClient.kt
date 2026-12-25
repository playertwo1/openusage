package com.openusage.companion.network

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.util.UUID

object BluetoothCompanionProtocol {
    val SERVICE_UUID: UUID = UUID.fromString("8f3c0001-6d4e-4b2a-9c1d-5e7f8a9b0c1d")
    val CONTROL_CHAR_UUID: UUID = UUID.fromString("8f3c0002-6d4e-4b2a-9c1d-5e7f8a9b0c1d")
    val DATA_CHAR_UUID: UUID = UUID.fromString("8f3c0003-6d4e-4b2a-9c1d-5e7f8a9b0c1d")
    val CCCD_UUID: UUID = UUID.fromString("00002902-0000-1000-8000-00805f9b34fb")
    const val MAX_PAYLOAD_BYTES = 256 * 1024
    const val CHUNK_HEADER_BYTES = 12
    const val DEFAULT_MTU = 517
    const val DEFAULT_TIMEOUT_MS = 5_000L
}

data class DiscoveredBluetoothHost(
    val address: String,
    val displayName: String,
)

data class BluetoothControlExchange(
    val controlPayload: ByteArray,
    val dataFrames: List<ByteArray> = emptyList(),
    val isEncryptedAndAuthenticated: Boolean = true,
)

interface BluetoothGattTransport {
    suspend fun scanForHosts(
        timeoutMs: Long = BluetoothCompanionProtocol.DEFAULT_TIMEOUT_MS,
    ): List<DiscoveredBluetoothHost>

    suspend fun exchange(
        deviceAddress: String,
        controlWrite: ByteArray,
        timeoutMs: Long = BluetoothCompanionProtocol.DEFAULT_TIMEOUT_MS,
    ): BluetoothControlExchange
}

sealed interface BluetoothPairResult {
    data class Success(
        val token: String,
        val hostId: String,
        val deviceId: String,
    ) : BluetoothPairResult

    data class Failed(
        val message: String,
    ) : BluetoothPairResult
}

sealed interface BluetoothSnapshotResult {
    data class Success(
        val rawJson: String,
        val hostId: String,
        val snapshotVersion: Long,
    ) : BluetoothSnapshotResult

    data object Unauthorized : BluetoothSnapshotResult

    data object WarmingUp : BluetoothSnapshotResult

    data class HostMismatch(
        val expectedHostId: String,
        val actualHostId: String,
    ) : BluetoothSnapshotResult

    data class Error(
        val message: String,
    ) : BluetoothSnapshotResult
}

data class BleSnapshotManifest(
    val hostId: String,
    val version: Long,
    val totalBytes: Int,
    val totalChunks: Int,
    val sha256: String,
)

sealed interface ReassemblyResult {
    data class Complete(
        val json: String,
    ) : ReassemblyResult

    data class Failed(
        val reason: String,
    ) : ReassemblyResult
}

/**
 * Validates frozen snapshot version, strict chunk order, 256 KiB cap, completeness, and SHA-256 integrity.
 */
class BleSnapshotReassembler(
    private val manifest: BleSnapshotManifest,
) {
    private val buffer = ByteArrayOutputStream()
    private var expectedIndex = 0
    private var totalReceivedBytes = 0

    fun validateManifest(): String? {
        if (manifest.hostId.isBlank()) return "Identidade do notebook ausente."
        if (manifest.version <= 0L) return "Versão do snapshot Bluetooth inválida."
        if (manifest.totalBytes < 0 || manifest.totalBytes > BluetoothCompanionProtocol.MAX_PAYLOAD_BYTES) {
            return "Snapshot Bluetooth excede o limite de 256 KiB."
        }
        if (manifest.totalChunks <= 0 || manifest.totalChunks > 65535) {
            return "Quantidade de blocos Bluetooth inválida."
        }
        if (manifest.sha256.length != 64 || !manifest.sha256.all { it in '0'..'9' || it in 'a'..'f' }) {
            return "Assinatura de integridade do snapshot inválida."
        }
        return null
    }

    fun appendFrame(frame: ByteArray): String? {
        if (frame.size < BluetoothCompanionProtocol.CHUNK_HEADER_BYTES) {
            return "Pacote Bluetooth truncado."
        }
        val header =
            ByteBuffer
                .wrap(frame, 0, BluetoothCompanionProtocol.CHUNK_HEADER_BYTES)
                .order(ByteOrder.LITTLE_ENDIAN)
        val frameVersion = header.int.toLong() and 0xFFFFFFFFL
        val chunkIndex = header.short.toInt() and 0xFFFF
        val totalChunks = header.short.toInt() and 0xFFFF
        val totalBytes = header.int.toLong() and 0xFFFFFFFFL

        if (frameVersion != manifest.version) {
            return "Versão do snapshot mudou durante a leitura Bluetooth."
        }
        if (totalBytes > BluetoothCompanionProtocol.MAX_PAYLOAD_BYTES || totalBytes.toInt() != manifest.totalBytes) {
            return "Tamanho do snapshot Bluetooth inconsistente ou acima de 256 KiB."
        }
        if (totalChunks != manifest.totalChunks) {
            return "Contagem de blocos Bluetooth inconsistente."
        }
        if (chunkIndex != expectedIndex) {
            return "Bloco Bluetooth fora de ordem ou perdido (esperado $expectedIndex, recebido $chunkIndex)."
        }

        val payloadLen = frame.size - BluetoothCompanionProtocol.CHUNK_HEADER_BYTES
        if (totalReceivedBytes + payloadLen > manifest.totalBytes ||
            totalReceivedBytes + payloadLen > BluetoothCompanionProtocol.MAX_PAYLOAD_BYTES
        ) {
            return "Pacote Bluetooth excedeu o tamanho declarado ou 256 KiB."
        }
        if (payloadLen > 0) {
            buffer.write(frame, BluetoothCompanionProtocol.CHUNK_HEADER_BYTES, payloadLen)
            totalReceivedBytes += payloadLen
        }
        expectedIndex++
        return null
    }

    fun finish(): ReassemblyResult {
        validateManifest()?.let { return ReassemblyResult.Failed(it) }
        if (expectedIndex != manifest.totalChunks) {
            return ReassemblyResult.Failed(
                "Leitura Bluetooth incompleta ($expectedIndex/${manifest.totalChunks} blocos).",
            )
        }
        val assembled = buffer.toByteArray()
        if (assembled.size != manifest.totalBytes) {
            return ReassemblyResult.Failed(
                "Leitura Bluetooth truncada (${assembled.size}/${manifest.totalBytes} bytes).",
            )
        }
        val digest =
            MessageDigest
                .getInstance("SHA-256")
                .digest(assembled)
                .joinToString("") { "%02x".format(it) }
        if (!digest.equals(manifest.sha256, ignoreCase = true)) {
            return ReassemblyResult.Failed("Falha de integridade no snapshot Bluetooth.")
        }
        return ReassemblyResult.Complete(String(assembled, Charsets.UTF_8))
    }

    companion object {
        fun reassembleAll(
            manifest: BleSnapshotManifest,
            frames: List<ByteArray>,
        ): ReassemblyResult {
            val reassembler = BleSnapshotReassembler(manifest)
            reassembler.validateManifest()?.let { return ReassemblyResult.Failed(it) }
            for (frame in frames) {
                reassembler.appendFrame(frame)?.let { return ReassemblyResult.Failed(it) }
            }
            return reassembler.finish()
        }
    }
}

class BluetoothCompanionClient(
    private val transport: BluetoothGattTransport,
    private val defaultTimeoutMs: Long = BluetoothCompanionProtocol.DEFAULT_TIMEOUT_MS,
) {
    suspend fun scanHosts(timeoutMs: Long = defaultTimeoutMs): Result<List<DiscoveredBluetoothHost>> =
        try {
            val scanWindowMs = computeScanWindowMs(timeoutMs)
            val hosts = withTimeout(timeoutMs) { transport.scanForHosts(scanWindowMs) }
            Result.success(hosts)
        } catch (e: TimeoutCancellationException) {
            Result.failure(IllegalStateException("Tempo esgotado ao buscar notebooks por Bluetooth.", e))
        } catch (e: CancellationException) {
            throw e
        } catch (e: SecurityException) {
            Result.failure(IllegalStateException("Permissão de dispositivos próximos não concedida.", e))
        } catch (e: Exception) {
            Result.failure(IllegalStateException(e.message ?: "Bluetooth indisponível.", e))
        }

    internal fun computeScanWindowMs(timeoutMs: Long): Long {
        if (timeoutMs <= 1L) return timeoutMs.coerceAtLeast(1L)
        val headroomMs = minOf(SCAN_TIMEOUT_HEADROOM_MS, maxOf(1L, timeoutMs / 4L))
        return (timeoutMs - headroomMs).coerceAtLeast(1L)
    }

    companion object {
        internal const val SCAN_TIMEOUT_HEADROOM_MS = 1_000L
    }

    suspend fun pair(
        deviceAddress: String,
        code: String,
        deviceName: String = "Android",
        timeoutMs: Long = defaultTimeoutMs,
    ): BluetoothPairResult {
        val trimmedCode = code.trim()
        if (!PairingQrParser.isValidPairingCode(trimmedCode)) {
            return BluetoothPairResult.Failed("Informe o código exibido no OpenUsage do Windows.")
        }
        val request =
            JSONObject()
                .put("op", "pair")
                .put("code", trimmedCode)
                .put("deviceName", deviceName.take(48))
                .toString()
                .toByteArray(Charsets.UTF_8)

        val exchange =
            try {
                withTimeout(timeoutMs) { transport.exchange(deviceAddress, request, timeoutMs) }
            } catch (_: TimeoutCancellationException) {
                return BluetoothPairResult.Failed("Tempo esgotado ao parear por Bluetooth.")
            } catch (e: CancellationException) {
                throw e
            } catch (_: SecurityException) {
                return BluetoothPairResult.Failed("Permissão de dispositivos próximos necessária para parear.")
            } catch (e: Exception) {
                return BluetoothPairResult.Failed(e.message ?: "Não foi possível conectar por Bluetooth.")
            }

        if (!exchange.isEncryptedAndAuthenticated) {
            return BluetoothPairResult.Failed("Conexão Bluetooth sem criptografia autenticada foi recusada.")
        }
        val obj =
            runCatching { JSONObject(String(exchange.controlPayload, Charsets.UTF_8)) }.getOrNull()
                ?: return BluetoothPairResult.Failed("Resposta Bluetooth inválida.")
        if (!obj.optBoolean("ok", false)) {
            return BluetoothPairResult.Failed(mapControlError(obj.optString("error", "")))
        }
        val token = obj.optString("token", "")
        val hostId = obj.optString("hostId", "")
        val deviceId = obj.optString("deviceId", "")
        if (token.length < 16 || hostId.isBlank()) {
            return BluetoothPairResult.Failed("Credencial ou identidade do notebook inválida.")
        }
        return BluetoothPairResult.Success(token = token, hostId = hostId, deviceId = deviceId)
    }

    suspend fun fetchSnapshot(
        deviceAddress: String,
        token: String,
        expectedHostId: String,
        mtu: Int = BluetoothCompanionProtocol.DEFAULT_MTU,
        timeoutMs: Long = defaultTimeoutMs,
    ): BluetoothSnapshotResult {
        if (deviceAddress.isBlank() || token.isBlank()) {
            return BluetoothSnapshotResult.Error("Bluetooth não pareado neste celular.")
        }
        val requestObj =
            JSONObject()
                .put("op", "snapshot")
                .put("token", token)
                .put("mtu", mtu)
        if (expectedHostId.isNotBlank()) {
            requestObj.put("hostId", expectedHostId)
        }
        val request = requestObj.toString().toByteArray(Charsets.UTF_8)

        val exchange =
            try {
                withTimeout(timeoutMs) { transport.exchange(deviceAddress, request, timeoutMs) }
            } catch (_: TimeoutCancellationException) {
                return BluetoothSnapshotResult.Error("Tempo esgotado na leitura por Bluetooth.")
            } catch (e: CancellationException) {
                throw e
            } catch (_: SecurityException) {
                return BluetoothSnapshotResult.Error("Permissão de dispositivos próximos não concedida.")
            } catch (e: Exception) {
                return BluetoothSnapshotResult.Error(e.message ?: "Notebook indisponível por Bluetooth.")
            }

        if (!exchange.isEncryptedAndAuthenticated) {
            return BluetoothSnapshotResult.Error("Conexão Bluetooth sem criptografia autenticada foi recusada.")
        }

        val obj =
            runCatching { JSONObject(String(exchange.controlPayload, Charsets.UTF_8)) }.getOrNull()
                ?: return BluetoothSnapshotResult.Error("Resposta Bluetooth inválida.")

        if (!obj.optBoolean("ok", false)) {
            return when (val err = obj.optString("error", "")) {
                "unauthorized" -> BluetoothSnapshotResult.Unauthorized
                "initializing" -> BluetoothSnapshotResult.WarmingUp
                "host_mismatch" -> BluetoothSnapshotResult.HostMismatch(expectedHostId, "")
                else -> BluetoothSnapshotResult.Error(mapControlError(err))
            }
        }

        val actualHostId = obj.optString("hostId", "")
        if (expectedHostId.isNotBlank() && actualHostId != expectedHostId) {
            return BluetoothSnapshotResult.HostMismatch(expectedHostId, actualHostId)
        }

        val manifest =
            BleSnapshotManifest(
                hostId = actualHostId,
                version = obj.optLong("version", -1L),
                totalBytes = obj.optInt("totalBytes", -1),
                totalChunks = obj.optInt("totalChunks", -1),
                sha256 = obj.optString("sha256", ""),
            )
        return when (val assembled = BleSnapshotReassembler.reassembleAll(manifest, exchange.dataFrames)) {
            is ReassemblyResult.Complete ->
                BluetoothSnapshotResult.Success(
                    rawJson = assembled.json,
                    hostId = actualHostId,
                    snapshotVersion = manifest.version,
                )
            is ReassemblyResult.Failed -> BluetoothSnapshotResult.Error(assembled.reason)
        }
    }

    private fun mapControlError(code: String): String =
        when (code) {
            "disabled" -> "Compartilhamento por Bluetooth desligado no Windows."
            "unencrypted_link" -> "Conexão Bluetooth sem criptografia autenticada."
            "code_expired" -> "Código Bluetooth expirado. Gere um novo código no Windows."
            "invalid_code" -> "Código Bluetooth inválido."
            "too_many_attempts" -> "Muitas tentativas. Gere um novo código no Windows."
            "payload_too_large" -> "Snapshot Bluetooth excedeu 256 KiB."
            "host_mismatch" -> "Identidade do notebook não corresponde ao PC pareado."
            "unauthorized" -> "Dispositivo revogado ou não autorizado."
            else -> "Falha na comunicação Bluetooth."
        }
}
