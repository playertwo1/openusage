package com.openusage.companion.network

import kotlinx.coroutines.CancellationException
import org.json.JSONObject
import java.io.DataInputStream
import java.io.DataOutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.NetworkInterface
import java.net.Socket
import java.security.MessageDigest
import java.security.SecureRandom
import java.time.Instant
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Same-Wi-Fi transport to an already paired OpenUsage Windows host (contract openusage-lan-v1).
 * The token never leaves the phone: requests are signed with HMAC-SHA256 under K = SHA-256(token)
 * and the PC answers with the snapshot sealed by AES-256-GCM under the same K.
 */
object LanCompanionProtocol {
    const val PORT = 18737
    const val PROTOCOL = "openusage-lan-v1"
    const val MAX_RESPONSE_BYTES = 512 * 1024

    fun key(token: String): ByteArray = MessageDigest.getInstance("SHA-256").digest(token.toByteArray(Charsets.UTF_8))

    fun mac(
        key: ByteArray,
        hostId: String,
        ts: Long,
        nonce: String,
    ): String {
        val hmac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }
        val message = "$PROTOCOL|snapshot|$hostId|$ts|$nonce".toByteArray(Charsets.UTF_8)
        return Base64.getEncoder().encodeToString(hmac.doFinal(message))
    }

    fun open(
        key: ByteArray,
        nonce: String,
        ivB64: String,
        dataB64: String,
    ): String {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, Base64.getDecoder().decode(ivB64)))
        cipher.updateAAD("$PROTOCOL|snapshot|$nonce".toByteArray(Charsets.UTF_8))
        return String(cipher.doFinal(Base64.getDecoder().decode(dataB64)), Charsets.UTF_8)
    }
}

interface LanTransport {
    /** Broadcasts a discovery probe; returns the PC's IPv4 address or null. */
    fun discover(
        hostId: String,
        timeoutMs: Int,
    ): String?

    fun discover(
        hostId: String,
        timeoutMs: Int,
        cancellation: CompanionCallCancellation?,
    ): String? = discover(hostId, timeoutMs)

    /** Sends one length-prefixed JSON request and returns the reply body. */
    fun exchange(
        address: String,
        request: ByteArray,
        timeoutMs: Int,
    ): ByteArray

    fun exchange(
        address: String,
        request: ByteArray,
        timeoutMs: Int,
        cancellation: CompanionCallCancellation?,
    ): ByteArray = exchange(address, request, timeoutMs)
}

class SocketLanTransport : LanTransport {
    override fun discover(
        hostId: String,
        timeoutMs: Int,
    ): String? = discover(hostId, timeoutMs, cancellation = null)

    override fun discover(
        hostId: String,
        timeoutMs: Int,
        cancellation: CompanionCallCancellation?,
    ): String? {
        cancellation?.throwIfCancelled()
        val probe =
            JSONObject()
                .put("op", "discover")
                .put("v", 1)
                .put("hostId", hostId)
                .toString()
                .toByteArray(Charsets.UTF_8)
        DatagramSocket().use { socket ->
            val unregister = cancellation?.onCancel { runCatching { socket.close() } }
            try {
                cancellation?.throwIfCancelled()
                socket.broadcast = true
                socket.soTimeout = timeoutMs
                val targets =
                    buildSet {
                        add(InetAddress.getByName("255.255.255.255"))
                        runCatching {
                            val interfaces = NetworkInterface.getNetworkInterfaces()
                            while (interfaces.hasMoreElements()) {
                                val iface = interfaces.nextElement()
                                if (!iface.isUp || iface.isLoopback) continue
                                iface.interfaceAddresses.forEach { addr ->
                                    addr.broadcast?.let { add(it) }
                                }
                            }
                        }
                    }
                targets.forEach { target ->
                    cancellation?.throwIfCancelled()
                    runCatching {
                        socket.send(DatagramPacket(probe, probe.size, target, LanCompanionProtocol.PORT))
                    }
                }
                val buffer = ByteArray(512)
                val deadline = System.currentTimeMillis() + timeoutMs
                while (System.currentTimeMillis() < deadline) {
                    cancellation?.throwIfCancelled()
                    val packet = DatagramPacket(buffer, buffer.size)
                    try {
                        socket.receive(packet)
                    } catch (_: java.net.SocketTimeoutException) {
                        cancellation?.throwIfCancelled()
                        return null
                    } catch (e: Exception) {
                        if (cancellation?.isCancelled == true) {
                            throw CancellationException("LAN discovery cancelled", e)
                        }
                        throw e
                    }
                    val reply = runCatching { JSONObject(String(packet.data, 0, packet.length, Charsets.UTF_8)) }.getOrNull() ?: continue
                    if (reply.optString("op") == "here" && reply.optString("hostId") == hostId) {
                        return packet.address.hostAddress
                    }
                }
            } finally {
                unregister?.invoke()
            }
        }
        return null
    }

    override fun exchange(
        address: String,
        request: ByteArray,
        timeoutMs: Int,
    ): ByteArray = exchange(address, request, timeoutMs, cancellation = null)

    override fun exchange(
        address: String,
        request: ByteArray,
        timeoutMs: Int,
        cancellation: CompanionCallCancellation?,
    ): ByteArray {
        cancellation?.throwIfCancelled()
        Socket().use { socket ->
            val unregister = cancellation?.onCancel { runCatching { socket.close() } }
            try {
                cancellation?.throwIfCancelled()
                socket.connect(InetSocketAddress(address, LanCompanionProtocol.PORT), timeoutMs)
                socket.soTimeout = timeoutMs
                val out = DataOutputStream(socket.getOutputStream())
                out.writeInt(request.size)
                out.write(request)
                out.flush()
                val input = DataInputStream(socket.getInputStream())
                val length = input.readInt()
                require(length in 1..LanCompanionProtocol.MAX_RESPONSE_BYTES) { "Resposta Wi-Fi inválida." }
                return ByteArray(length).also { input.readFully(it) }
            } catch (e: CancellationException) {
                throw e
            } catch (e: Exception) {
                if (cancellation?.isCancelled == true) {
                    throw CancellationException("LAN exchange cancelled", e)
                }
                throw e
            } finally {
                unregister?.invoke()
            }
        }
    }
}

sealed interface LanSnapshotResult {
    data class Success(
        val rawJson: String,
        val address: String,
    ) : LanSnapshotResult

    data object NotFound : LanSnapshotResult

    data object Unauthorized : LanSnapshotResult

    data object WarmingUp : LanSnapshotResult

    data class Error(
        val message: String,
    ) : LanSnapshotResult
}

class LanCompanionClient(
    private val transport: LanTransport = SocketLanTransport(),
    private val clock: () -> Instant = { Instant.now() },
    private val random: SecureRandom = SecureRandom(),
    private val timeoutMs: Int = 1_500,
    private val loadCachedAddress: (String) -> String? = { null },
    private val saveCachedAddress: (String, String?) -> Unit = { _, _ -> },
) {
    private data class CachedHostAddress(
        val hostId: String,
        val address: String,
    )

    private sealed interface FetchAttempt {
        data class Resolved(
            val result: LanSnapshotResult,
        ) : FetchAttempt

        data object HostMismatch : FetchAttempt
    }

    @Volatile
    private var cachedHost: CachedHostAddress? = null

    /** Tries the last known address for this host, then discovery, with each paired token until one is accepted. */
    fun fetchSnapshot(
        hostId: String,
        tokens: List<String>,
        cancellation: CompanionCallCancellation? = null,
    ): LanSnapshotResult {
        cancellation?.throwIfCancelled()
        if (hostId.isBlank() || tokens.isEmpty()) return LanSnapshotResult.NotFound
        val inMemory = cachedHost?.takeIf { it.hostId == hostId }
        val cachedAddress =
            inMemory?.address ?: runCatching { loadCachedAddress(hostId) }
                .getOrNull()
                ?.trim()
                ?.takeIf { it.isNotEmpty() }
        if (cachedAddress != null) {
            cancellation?.throwIfCancelled()
            val attempt =
                try {
                    fetchFrom(cachedAddress, hostId, tokens, persistOnSuccess = false, cancellation = cancellation)
                } catch (e: CancellationException) {
                    throw e
                } catch (_: Exception) {
                    null
                }
            if (attempt is FetchAttempt.Resolved) return attempt.result
            cancellation?.throwIfCancelled()
            if (cachedHost?.hostId == hostId && cachedHost?.address == cachedAddress) {
                cachedHost = null
            }
            if (cancellation?.isCancelled != true) {
                runCatching { saveCachedAddress(hostId, null) }
            }
        }
        cancellation?.throwIfCancelled()
        val found =
            try {
                transport.discover(hostId, timeoutMs, cancellation)
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                null
            } ?: return LanSnapshotResult.NotFound
        cancellation?.throwIfCancelled()
        return try {
            when (val attempt = fetchFrom(found, hostId, tokens, persistOnSuccess = true, cancellation = cancellation)) {
                is FetchAttempt.Resolved -> attempt.result
                FetchAttempt.HostMismatch -> LanSnapshotResult.Error("PC recusou a leitura pelo Wi-Fi.")
            }
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) {
            LanSnapshotResult.Error("PC encontrado no Wi-Fi, mas não respondeu.")
        }
    }

    private fun fetchFrom(
        address: String,
        hostId: String,
        tokens: List<String>,
        persistOnSuccess: Boolean,
        cancellation: CompanionCallCancellation?,
    ): FetchAttempt {
        var last: LanSnapshotResult = LanSnapshotResult.Unauthorized
        for (token in tokens.distinct()) {
            cancellation?.throwIfCancelled()
            val key = LanCompanionProtocol.key(token)
            val nonce = Base64.getEncoder().encodeToString(ByteArray(16).also(random::nextBytes))
            val ts = clock().epochSecond
            val request =
                JSONObject()
                    .put("op", "snapshot")
                    .put("v", 1)
                    .put("hostId", hostId)
                    .put("ts", ts)
                    .put("nonce", nonce)
                    .put("mac", LanCompanionProtocol.mac(key, hostId, ts, nonce))
                    .toString()
                    .toByteArray(Charsets.UTF_8)
            val reply = JSONObject(String(transport.exchange(address, request, timeoutMs, cancellation), Charsets.UTF_8))
            if (reply.optBoolean("ok")) {
                // A forged reply cannot pass GCM authentication without K.
                val json = LanCompanionProtocol.open(key, nonce, reply.getString("iv"), reply.getString("data"))
                cancellation?.throwIfCancelled()
                cachedHost = CachedHostAddress(hostId, address)
                if (persistOnSuccess && cancellation?.isCancelled != true) {
                    runCatching { saveCachedAddress(hostId, address) }
                }
                return FetchAttempt.Resolved(LanSnapshotResult.Success(json, address))
            }
            last =
                when (reply.optString("error")) {
                    "host_mismatch" -> return FetchAttempt.HostMismatch
                    "unauthorized" -> LanSnapshotResult.Unauthorized
                    "initializing" -> return FetchAttempt.Resolved(LanSnapshotResult.WarmingUp)
                    "stale" -> return FetchAttempt.Resolved(LanSnapshotResult.Error("Relógio do celular e do PC divergem."))
                    "disabled" -> return FetchAttempt.Resolved(LanSnapshotResult.Error("Wi-Fi local desligado no OpenUsage Windows."))
                    else -> return FetchAttempt.Resolved(LanSnapshotResult.Error("PC recusou a leitura pelo Wi-Fi."))
                }
        }
        return FetchAttempt.Resolved(last)
    }
}
