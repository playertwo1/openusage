package com.openusage.companion.data

import android.content.Context
import android.net.ConnectivityManager
import android.net.NetworkCapabilities
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothSnapshotResult
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.LanSnapshotResult
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.security.SecretVault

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
 * tries [SnapshotFetchRequest.preferredChannel] first when eligible, falling back sequentially
 * through the remaining eligible channels in `[WIFI, BLUETOOTH, TAILSCALE]` order.
 *
 * In background mode ([SnapshotFetchRequest.allowBluetooth] = false), Bluetooth GATT is skipped
 * while local Wi-Fi (LAN) still runs when Wi-Fi is active and `hostId` is present before falling
 * back to Tailscale HTTPS.
 */
class CompanionSnapshotFetcher(
    private val vault: SecretVault,
    private val api: CompanionApiClient,
    private val lanClient: LanCompanionClient? = null,
    private val bluetoothClient: BluetoothCompanionClient? = null,
    private val isWifiConnected: () -> Boolean = { true },
) {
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

        var revokedIssue: ConnectionIssue.Revoked? = null
        var transportError: ConnectionIssue.TransportError? = null
        var lastNotice: String? = null
        var lastBleError: String? = null

        for (channel in channels) {
            when (channel) {
                ActiveChannel.WIFI -> {
                    // LAN errors are unauthenticated, so they never mark the phone as revoked.
                    when (val lanRes = lanClient!!.fetchSnapshot(request.hostId, lanTokens)) {
                        is LanSnapshotResult.Success -> {
                            return SnapshotFetchOutcome.Success(
                                rawJson = lanRes.rawJson,
                                channel = ActiveChannel.WIFI,
                                credentials = credentials,
                            )
                        }
                        LanSnapshotResult.WarmingUp -> {
                            lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        }
                        is LanSnapshotResult.Error -> {
                            transportError = ConnectionIssue.TransportError(ActiveChannel.WIFI, lanRes.message)
                        }
                        LanSnapshotResult.NotFound -> {
                            transportError =
                                ConnectionIssue.TransportError(
                                    ActiveChannel.WIFI,
                                    "PC não encontrado na rede Wi-Fi local.",
                                )
                        }
                        LanSnapshotResult.Unauthorized -> {
                            transportError =
                                ConnectionIssue.TransportError(
                                    ActiveChannel.WIFI,
                                    "Acesso Wi-Fi local recusado pelo PC.",
                                )
                        }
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
                        is BluetoothSnapshotResult.Success -> {
                            return SnapshotFetchOutcome.Success(
                                rawJson = bleRes.rawJson,
                                channel = ActiveChannel.BLUETOOTH,
                                credentials = credentials,
                            )
                        }
                        BluetoothSnapshotResult.Unauthorized -> {
                            lastBleError = "Bluetooth revogado ou não autorizado no Windows."
                            revokedIssue = ConnectionIssue.Revoked(ActiveChannel.BLUETOOTH)
                        }
                        BluetoothSnapshotResult.WarmingUp -> {
                            lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        }
                        is BluetoothSnapshotResult.HostMismatch -> {
                            lastBleError = "Identidade Bluetooth não corresponde ao notebook pareado."
                            transportError = ConnectionIssue.TransportError(ActiveChannel.BLUETOOTH, lastBleError)
                        }
                        is BluetoothSnapshotResult.Error -> {
                            lastBleError = bleRes.message
                            transportError = ConnectionIssue.TransportError(ActiveChannel.BLUETOOTH, bleRes.message)
                        }
                    }
                }

                ActiveChannel.TAILSCALE -> {
                    when (val remote = api.fetchSnapshot(request.hostUrl, tailscaleToken!!)) {
                        is RemoteSnapshotResult.Success -> {
                            return SnapshotFetchOutcome.Success(
                                rawJson = remote.rawJson,
                                channel = ActiveChannel.TAILSCALE,
                                credentials = credentials,
                            )
                        }
                        RemoteSnapshotResult.Unauthorized -> {
                            revokedIssue = ConnectionIssue.Revoked(ActiveChannel.TAILSCALE)
                        }
                        RemoteSnapshotResult.WarmingUp -> {
                            lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        }
                        is RemoteSnapshotResult.Error -> {
                            transportError = ConnectionIssue.TransportError(ActiveChannel.TAILSCALE, remote.message)
                        }
                    }
                }

                ActiveChannel.LAST_READING -> Unit
            }
        }

        return SnapshotFetchOutcome.Failure(
            issue = revokedIssue ?: transportError,
            notice = lastNotice,
            bluetoothError = lastBleError,
            credentials = credentials,
        )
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
