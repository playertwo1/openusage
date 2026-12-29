package com.openusage.companion.data

import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.DEFAULT_SNAPSHOT_TTL
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.network.DiscoveredBluetoothHost
import java.time.Duration
import java.time.Instant
import java.time.ZoneId

enum class SimulationScenario(
    val title: String,
    val assetPath: String,
) {
    VALID("Snapshot válido (6 contas)", "fixtures/snapshot-valid.json"),
    OFFLINE_STALE("PC indisponível (cache desatualizado)", "fixtures/snapshot-stale.json"),
    EMPTY("Sem contas compartilhadas", "fixtures/snapshot-empty.json"),
}

data class FavoriteMetricRef(
    val accountId: String,
    val metricId: String,
)

data class ResolvedFavoriteItem(
    val ref: FavoriteMetricRef,
    val account: AccountSnapshot?,
    val limit: LimitSnapshot?,
)

sealed interface ConnectionIssue {
    data object MissingCredentials : ConnectionIssue

    data class Revoked(
        val channel: ActiveChannel,
    ) : ConnectionIssue

    data class UnpairedTransportMode(
        val mode: TransportMode,
    ) : ConnectionIssue

    data class TransportError(
        val channel: ActiveChannel,
        val message: String,
    ) : ConnectionIssue
}

data class CompanionUiState(
    val activeScenario: SimulationScenario = SimulationScenario.VALID,
    val isPaired: Boolean = true,
    val demoMode: Boolean = true,
    val isRefreshing: Boolean = false,
    val isPairing: Boolean = false,
    val hostUrl: String = DEFAULT_SIMULATED_HOST,
    val hostId: String = "",
    val bluetoothDeviceAddress: String = "",
    val bluetoothHostLabel: String = "",
    val transportMode: TransportMode = TransportMode.AUTO,
    val activeChannel: ActiveChannel = ActiveChannel.TAILSCALE,
    val connectionOnline: Boolean = true,
    val snapshot: SnapshotV1? = null,
    val connectionIssue: ConnectionIssue? = null,
    val schemaWarning: String? = null,
    val pairingError: String? = null,
    val bluetoothError: String? = null,
    val hasTailscaleToken: Boolean? = null,
    val hasBluetoothToken: Boolean? = null,
    val hasLanToken: Boolean? = null,
    val isScanningBluetooth: Boolean = false,
    val discoveredBluetoothHosts: List<DiscoveredBluetoothHost> = emptyList(),
    val transientNotice: String? = null,
    val alertPrefs: AlertPreferences = AlertPreferences(),
    val alertHistory: List<LocalAlertRecord> = emptyList(),
    val favorites: List<FavoriteMetricRef> = DEFAULT_FAVORITES,
    val now: Instant = VALID_FIXTURE_NOW,
    val zoneId: ZoneId = DEFAULT_DISPLAY_ZONE,
    val ttl: Duration = DEFAULT_SNAPSHOT_TTL,
) {
    val effectiveTtl: Duration?
        get() = snapshot?.effectiveTtl(ttl) ?: ttl

    val isBluetoothPaired: Boolean
        get() = bluetoothDeviceAddress.isNotBlank()

    val isTailscalePaired: Boolean
        get() = hostUrl.isNotBlank()

    val isLanAvailable: Boolean
        get() = hostId.isNotBlank() && (hasLanToken ?: (isTailscalePaired || isBluetoothPaired))

    fun isTransportModeAvailable(mode: TransportMode): Boolean =
        when (mode) {
            TransportMode.AUTO -> true
            TransportMode.TAILSCALE -> isTailscalePaired && (hasTailscaleToken ?: true)
            TransportMode.BLUETOOTH -> isBluetoothPaired && (hasBluetoothToken ?: true)
            TransportMode.WIFI -> isLanAvailable
        }

    val canonicalHostKey: String
        get() = hostId.ifBlank { hostUrl }

    fun findAccount(accountId: String): AccountSnapshot? = snapshot?.accounts?.firstOrNull { it.accountId == accountId }

    fun resolvedFavorites(): List<ResolvedFavoriteItem> =
        favorites.map { ref ->
            val acc = findAccount(ref.accountId)
            val lim = acc?.limits?.firstOrNull { it.metricId == ref.metricId }
            ResolvedFavoriteItem(ref = ref, account = acc, limit = lim)
        }

    companion object {
        const val MAX_FAVORITES = 3
        const val DEFAULT_SIMULATED_HOST = "https://seu-pc.sua-rede.ts.net"
        val VALID_FIXTURE_NOW: Instant = Instant.parse("2026-12-01T12:41:00Z")
        val STALE_FIXTURE_NOW: Instant = Instant.parse("2026-12-01T13:41:00Z")
        val DEFAULT_DISPLAY_ZONE: ZoneId = ZoneId.of("America/Sao_Paulo")
        val DEFAULT_FAVORITES =
            listOf(
                FavoriteMetricRef("test-co-1", "5h"),
                FavoriteMetricRef("test-cl-1", "5h"),
                FavoriteMetricRef("test-anti-2", "claude"),
            )
    }
}
