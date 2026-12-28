package com.openusage.companion.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothSnapshotResult
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionCallCancellation
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.LanSnapshotResult
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.security.SecretVault
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.job
import kotlinx.coroutines.launch
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.io.Closeable
import java.util.Collections
import java.util.concurrent.ConcurrentHashMap

data class SnapshotFetchRequest(
    val hostUrl: String,
    val hostId: String,
    val bluetoothDeviceAddress: String,
    val transportMode: TransportMode,
    val allowBluetooth: Boolean = true,
    val preferredChannel: ActiveChannel? = null,
)

data class CredentialAvailability(
    val hasTailscaleToken: Boolean,
    val hasBluetoothToken: Boolean,
    val hasLanToken: Boolean,
)

sealed interface SnapshotFetchOutcome {
    val credentials: CredentialAvailability

    data class Success(
        val rawJson: String,
        val channel: ActiveChannel,
        override val credentials: CredentialAvailability,
    ) : SnapshotFetchOutcome

    data class Failure(
        val issue: ConnectionIssue?,
        val notice: String? = null,
        val bluetoothError: String? = null,
        override val credentials: CredentialAvailability,
    ) : SnapshotFetchOutcome
}

/**
 * Shared transport coordinator used by both foreground refreshes ([LiveCompanionRepository])
 * and periodic background refreshes ([com.openusage.companion.work.CompanionRefreshWorker]).
 *
 * In [TransportMode.AUTO], skips local Wi-Fi (LAN) when Android has no active Wi-Fi transport and
 * starts [SnapshotFetchRequest.preferredChannel] first when eligible (otherwise the first eligible
 * channel in `[WIFI, BLUETOOTH, TAILSCALE]` order). If the primary channel succeeds within
 * [hedgeDelayMs], no fallback channel is started. If the primary fails early or is still pending
 * after [hedgeDelayMs], the remaining eligible channels are launched concurrently and the first
 * successful snapshot wins, cancelling losing channel probes.
 *
 * In background mode ([SnapshotFetchRequest.allowBluetooth] = false), Bluetooth GATT is skipped
 * while local Wi-Fi (LAN) still runs when Wi-Fi is active and `hostId` is present before hedging
 * to Tailscale HTTPS.
 */
class CompanionSnapshotFetcher(
    private val vault: SecretVault,
    private val api: CompanionApiClient,
    private val lanClient: LanCompanionClient? = null,
    private val bluetoothClient: BluetoothCompanionClient? = null,
    private val isWifiConnected: () -> Boolean = { true },
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val hedgeDelayMs: Long = DEFAULT_HEDGE_DELAY_MS,
) : Closeable {
    @Volatile
    private var closed = false
    private val activeCancellations = Collections.newSetFromMap(ConcurrentHashMap<CompanionCallCancellation, Boolean>())

    override fun close() {
        closed = true
        val toCancel = activeCancellations.toList()
        activeCancellations.clear()
        for (cancellation in toCancel) {
            cancellation.cancel()
        }
    }

    private sealed interface ChannelProbeResult {
        data class Success(
            val rawJson: String,
            val channel: ActiveChannel,
        ) : ChannelProbeResult

        data class Failure(
            val revokedIssue: ConnectionIssue.Revoked? = null,
            val transportError: ConnectionIssue.TransportError? = null,
            val notice: String? = null,
            val bleError: String? = null,
        ) : ChannelProbeResult
    }

    fun inspectCredentials(): CredentialAvailability {
        val tailscaleToken = vault.readToken()?.takeIf { it.isNotBlank() }
        val bluetoothToken = vault.readBluetoothToken()?.takeIf { it.isNotBlank() }
        return CredentialAvailability(
            hasTailscaleToken = tailscaleToken != null,
            hasBluetoothToken = bluetoothToken != null,
            hasLanToken = bluetoothToken != null || tailscaleToken != null,
        )
    }

    suspend fun fetch(request: SnapshotFetchRequest): SnapshotFetchOutcome {
        val tailscaleToken = vault.readToken()?.takeIf { it.isNotBlank() }
        val bluetoothToken = vault.readBluetoothToken()?.takeIf { it.isNotBlank() }
        val lanTokens = listOfNotNull(bluetoothToken, tailscaleToken).distinct()
        val credentials =
            CredentialAvailability(
                hasTailscaleToken = tailscaleToken != null,
                hasBluetoothToken = bluetoothToken != null,
                hasLanToken = lanTokens.isNotEmpty(),
            )

        val hasBle =
            request.allowBluetooth &&
                request.bluetoothDeviceAddress.isNotBlank() &&
                bluetoothClient != null &&
                bluetoothToken != null
        val hasTailscale = request.hostUrl.isNotBlank() && tailscaleToken != null
        val hasLan = lanClient != null && request.hostId.isNotBlank() && lanTokens.isNotEmpty()

        if (!hasBle && !hasTailscale && !hasLan) {
            return SnapshotFetchOutcome.Failure(
                issue = ConnectionIssue.MissingCredentials,
                credentials = credentials,
            )
        }

        val channels =
            when (request.transportMode) {
                TransportMode.AUTO -> {
                    val baseChannels =
                        listOfNotNull(
                            ActiveChannel.WIFI.takeIf { hasLan && isWifiConnected() },
                            ActiveChannel.BLUETOOTH.takeIf { hasBle },
                            ActiveChannel.TAILSCALE.takeIf { hasTailscale },
                        )
                    val preferred =
                        request.preferredChannel?.takeIf {
                            it != ActiveChannel.LAST_READING && it in baseChannels
                        }
                    if (preferred != null) {
                        listOf(preferred) + baseChannels.filterNot { it == preferred }
                    } else {
                        baseChannels
                    }
                }
                TransportMode.BLUETOOTH -> listOfNotNull(ActiveChannel.BLUETOOTH.takeIf { hasBle })
                TransportMode.TAILSCALE -> listOfNotNull(ActiveChannel.TAILSCALE.takeIf { hasTailscale })
                TransportMode.WIFI -> listOfNotNull(ActiveChannel.WIFI.takeIf { hasLan })
            }

        if (channels.isEmpty()) {
            val issue =
                if (request.transportMode == TransportMode.AUTO && hasLan) {
                    ConnectionIssue.TransportError(
                        ActiveChannel.WIFI,
                        "Wi-Fi local indisponível neste aparelho.",
                    )
                } else {
                    ConnectionIssue.UnpairedTransportMode(request.transportMode)
                }
            return SnapshotFetchOutcome.Failure(
                issue = issue,
                credentials = credentials,
            )
        }

        if (request.transportMode != TransportMode.AUTO || channels.size == 1) {
            val channel = channels.first()
            return when (
                val result =
                    probeChannel(
                        channel = channel,
                        request = request,
                        lanTokens = lanTokens,
                        bluetoothToken = bluetoothToken,
                        tailscaleToken = tailscaleToken,
                        interruptOnCancel = false,
                    )
            ) {
                is ChannelProbeResult.Success ->
                    SnapshotFetchOutcome.Success(
                        rawJson = result.rawJson,
                        channel = result.channel,
                        credentials = credentials,
                    )
                is ChannelProbeResult.Failure ->
                    aggregateFailures(
                        channels = channels,
                        failuresByChannel = mapOf(channel to result),
                        credentials = credentials,
                    )
            }
        }

        return fetchHedged(
            channels = channels,
            request = request,
            lanTokens = lanTokens,
            bluetoothToken = bluetoothToken,
            tailscaleToken = tailscaleToken,
            credentials = credentials,
        )
    }

    private suspend fun fetchHedged(
        channels: List<ActiveChannel>,
        request: SnapshotFetchRequest,
        lanTokens: List<String>,
        bluetoothToken: String?,
        tailscaleToken: String?,
        credentials: CredentialAvailability,
    ): SnapshotFetchOutcome =
        coroutineScope {
            val results = Channel<Pair<ActiveChannel, ChannelProbeResult>>(capacity = channels.size)
            val primaryDeferred = CompletableDeferred<ChannelProbeResult>()
            val activeJobs = mutableListOf<Job>()
            val activeProbeCancellations = mutableListOf<CompanionCallCancellation>()

            fun launchProbe(
                channel: ActiveChannel,
                isPrimary: Boolean,
            ) {
                val probeCancellation = CompanionCallCancellation()
                activeProbeCancellations += probeCancellation
                val job =
                    launch(ioDispatcher) {
                        val probeResult =
                            probeChannel(
                                channel = channel,
                                request = request,
                                lanTokens = lanTokens,
                                bluetoothToken = bluetoothToken,
                                tailscaleToken = tailscaleToken,
                                interruptOnCancel = true,
                                externalCancellation = probeCancellation,
                            )
                        if (isPrimary) {
                            primaryDeferred.complete(probeResult)
                        }
                        results.trySend(channel to probeResult)
                    }
                activeJobs += job
            }

            val failuresByChannel = LinkedHashMap<ActiveChannel, ChannelProbeResult.Failure>(channels.size)
            try {
                val primaryChannel = channels.first()
                val fallbackChannels = channels.drop(1)
                launchProbe(primaryChannel, isPrimary = true)

                val earlyPrimary =
                    if (hedgeDelayMs > 0L) {
                        withTimeoutOrNull(hedgeDelayMs) {
                            primaryDeferred.await()
                        }
                    } else {
                        null
                    }

                if (earlyPrimary is ChannelProbeResult.Success) {
                    return@coroutineScope SnapshotFetchOutcome.Success(
                        rawJson = earlyPrimary.rawJson,
                        channel = earlyPrimary.channel,
                        credentials = credentials,
                    )
                }

                for (fallback in fallbackChannels) {
                    launchProbe(fallback, isPrimary = false)
                }

                var completedCount = 0
                while (completedCount < channels.size) {
                    val (channel, result) = results.receive()
                    completedCount++
                    when (result) {
                        is ChannelProbeResult.Success -> {
                            return@coroutineScope SnapshotFetchOutcome.Success(
                                rawJson = result.rawJson,
                                channel = result.channel,
                                credentials = credentials,
                            )
                        }
                        is ChannelProbeResult.Failure -> {
                            failuresByChannel[channel] = result
                        }
                    }
                }

                aggregateFailures(channels, failuresByChannel, credentials)
            } finally {
                withContext(NonCancellable) {
                    for (c in activeProbeCancellations) {
                        c.cancel()
                    }
                    for (job in activeJobs) {
                        job.cancel()
                    }
                    for (job in activeJobs) {
                        job.join()
                    }
                }
                results.close()
            }
        }

    private suspend fun probeChannel(
        channel: ActiveChannel,
        request: SnapshotFetchRequest,
        lanTokens: List<String>,
        bluetoothToken: String?,
        tailscaleToken: String?,
        interruptOnCancel: Boolean,
        externalCancellation: CompanionCallCancellation? = null,
    ): ChannelProbeResult =
        when (channel) {
            ActiveChannel.WIFI -> {
                // LAN errors are unauthenticated, so they never mark the phone as revoked.
                val lanRes =
                    runCancellableIo(interruptOnCancel, externalCancellation) { cancellation ->
                        lanClient!!.fetchSnapshot(request.hostId, lanTokens, cancellation)
                    }
                when (lanRes) {
                    is LanSnapshotResult.Success ->
                        ChannelProbeResult.Success(
                            rawJson = lanRes.rawJson,
                            channel = ActiveChannel.WIFI,
                        )
                    LanSnapshotResult.WarmingUp ->
                        ChannelProbeResult.Failure(
                            notice = "OpenUsage Windows ainda iniciando coleta.",
                        )
                    is LanSnapshotResult.Error ->
                        ChannelProbeResult.Failure(
                            transportError = ConnectionIssue.TransportError(ActiveChannel.WIFI, lanRes.message),
                        )
                    LanSnapshotResult.NotFound ->
                        ChannelProbeResult.Failure(
                            transportError =
                                ConnectionIssue.TransportError(
                                    ActiveChannel.WIFI,
                                    "PC não encontrado na rede Wi-Fi local.",
                                ),
                        )
                    LanSnapshotResult.Unauthorized ->
                        ChannelProbeResult.Failure(
                            transportError =
                                ConnectionIssue.TransportError(
                                    ActiveChannel.WIFI,
                                    "Acesso Wi-Fi local recusado pelo PC.",
                                ),
                        )
                }
            }

            ActiveChannel.BLUETOOTH -> {
                when (
                    val bleRes =
                        bluetoothClient!!.fetchSnapshot(
                            request.bluetoothDeviceAddress,
                            bluetoothToken!!,
                            request.hostId,
                        )
                ) {
                    is BluetoothSnapshotResult.Success ->
                        ChannelProbeResult.Success(
                            rawJson = bleRes.rawJson,
                            channel = ActiveChannel.BLUETOOTH,
                        )
                    BluetoothSnapshotResult.Unauthorized ->
                        ChannelProbeResult.Failure(
                            revokedIssue = ConnectionIssue.Revoked(ActiveChannel.BLUETOOTH),
                            bleError = "Bluetooth revogado ou não autorizado no Windows.",
                        )
                    BluetoothSnapshotResult.WarmingUp ->
                        ChannelProbeResult.Failure(
                            notice = "OpenUsage Windows ainda iniciando coleta.",
                        )
                    is BluetoothSnapshotResult.HostMismatch -> {
                        val err = "Identidade Bluetooth não corresponde ao notebook pareado."
                        ChannelProbeResult.Failure(
                            transportError = ConnectionIssue.TransportError(ActiveChannel.BLUETOOTH, err),
                            bleError = err,
                        )
                    }
                    is BluetoothSnapshotResult.Error ->
                        ChannelProbeResult.Failure(
                            transportError = ConnectionIssue.TransportError(ActiveChannel.BLUETOOTH, bleRes.message),
                            bleError = bleRes.message,
                        )
                }
            }

            ActiveChannel.TAILSCALE -> {
                val remote =
                    runCancellableIo(interruptOnCancel, externalCancellation) { cancellation ->
                        api.fetchSnapshot(request.hostUrl, tailscaleToken!!, cancellation)
                    }
                when (remote) {
                    is RemoteSnapshotResult.Success ->
                        ChannelProbeResult.Success(
                            rawJson = remote.rawJson,
                            channel = ActiveChannel.TAILSCALE,
                        )
                    RemoteSnapshotResult.Unauthorized ->
                        ChannelProbeResult.Failure(
                            revokedIssue = ConnectionIssue.Revoked(ActiveChannel.TAILSCALE),
                        )
                    RemoteSnapshotResult.WarmingUp ->
                        ChannelProbeResult.Failure(
                            notice = "OpenUsage Windows ainda iniciando coleta.",
                        )
                    is RemoteSnapshotResult.Error ->
                        ChannelProbeResult.Failure(
                            transportError = ConnectionIssue.TransportError(ActiveChannel.TAILSCALE, remote.message),
                        )
                }
            }

            ActiveChannel.LAST_READING -> ChannelProbeResult.Failure()
        }

    private suspend fun <T> runCancellableIo(
        interruptOnCancel: Boolean,
        externalCancellation: CompanionCallCancellation? = null,
        block: (CompanionCallCancellation) -> T,
    ): T {
        if (closed) throw CancellationException("CompanionSnapshotFetcher is closed")
        val cancellation = externalCancellation ?: CompanionCallCancellation()
        activeCancellations.add(cancellation)
        if (closed) {
            activeCancellations.remove(cancellation)
            cancellation.cancel()
            throw CancellationException("CompanionSnapshotFetcher is closed")
        }
        val handle =
            currentCoroutineContext().job.invokeOnCompletion { cause ->
                if (cause != null) {
                    cancellation.cancel()
                }
            }
        return try {
            withContext(ioDispatcher) {
                if (interruptOnCancel) {
                    runInterruptible { block(cancellation) }
                } else {
                    block(cancellation)
                }
            }
        } finally {
            handle.dispose()
            activeCancellations.remove(cancellation)
        }
    }

    private fun aggregateFailures(
        channels: List<ActiveChannel>,
        failuresByChannel: Map<ActiveChannel, ChannelProbeResult.Failure>,
        credentials: CredentialAvailability,
    ): SnapshotFetchOutcome.Failure {
        var revokedIssue: ConnectionIssue.Revoked? = null
        var transportError: ConnectionIssue.TransportError? = null
        var lastNotice: String? = null
        var lastBleError: String? = null

        for (channel in channels) {
            val failure = failuresByChannel[channel] ?: continue
            failure.revokedIssue?.let { revokedIssue = it }
            failure.transportError?.let { transportError = it }
            failure.notice?.let { lastNotice = it }
            failure.bleError?.let { lastBleError = it }
        }

        return SnapshotFetchOutcome.Failure(
            issue = revokedIssue ?: transportError,
            notice = lastNotice,
            bluetoothError = lastBleError,
            credentials = credentials,
        )
    }

    companion object {
        const val DEFAULT_HEDGE_DELAY_MS: Long = 350L
    }
}

internal fun isWifiTransportActive(context: Context): Boolean {
    val connectivityManager = context.getSystemService(ConnectivityManager::class.java) ?: return false
    return try {
        val activeNetwork = connectivityManager.activeNetwork ?: return false
        val capabilities = connectivityManager.getNetworkCapabilities(activeNetwork) ?: return false
        capabilities.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
    } catch (_: SecurityException) {
        true
    }
}
