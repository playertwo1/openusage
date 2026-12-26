package com.openusage.companion.data

import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.SnapshotV1
import kotlinx.coroutines.flow.StateFlow

enum class TransportMode(
    val label: String,
) {
    AUTO("Automático"),
    BLUETOOTH("Bluetooth"),
    TAILSCALE("Tailscale"),
    WIFI("Wi-Fi local"),
}

enum class ActiveChannel(
    val label: String,
) {
    WIFI("Wi-Fi local"),
    BLUETOOTH("Bluetooth"),
    TAILSCALE("Tailscale"),
    LAST_READING("Última leitura"),
}

interface CompanionRepository : AutoCloseable {
    val state: StateFlow<CompanionUiState>

    fun selectScenario(scenario: SimulationScenario)

    fun pairWithHost(
        rawUrl: String,
        rawCode: String,
        onSuccess: () -> Unit = {},
    ): Boolean

    fun pairWithBluetooth(
        deviceAddress: String,
        hostLabel: String,
        rawCode: String,
        onSuccess: () -> Unit = {},
    ) {}

    fun scanBluetoothHosts() {}

    fun setTransportMode(mode: TransportMode) {}

    fun clearBluetoothPairing() {}

    fun disconnectAndClearLocalData()

    fun retryConnection()

    fun refreshOnForeground()

    fun updateAlertsEnabled(enabled: Boolean)

    fun updateResetNotifications(enabled: Boolean) {}

    fun updateAlertWindow(
        window: AlertWindow,
        enabled: Boolean,
    )

    fun updateAlertBand(
        band: AlertBand,
        enabled: Boolean,
    )

    fun updateNotificationPermission(granted: Boolean)

    fun addOrReplaceFavorite(
        candidate: FavoriteMetricRef,
        replaceIndex: Int? = null,
    )

    fun removeFavorite(target: FavoriteMetricRef)

    fun moveFavorite(
        fromIndex: Int,
        toIndex: Int,
    )

    fun notifyMissingAccountRedirect()

    fun clearNotice()

    override fun close() {}
}

internal fun preventTemporalRetraction(
    previous: SnapshotV1?,
    incoming: SnapshotV1,
): SnapshotV1 {
    if (previous == null) return incoming
    val previousLimits = HashMap<Pair<String, String>, LimitSnapshot>()
    for (acc in previous.accounts) {
        for (lim in acc.limits) {
            previousLimits[acc.accountId to lim.metricId] = lim
        }
    }
    val mergedAccounts =
        incoming.accounts.map { acc ->
            val mergedLimits =
                acc.limits.map { incLim ->
                    val prevLim = previousLimits[acc.accountId to incLim.metricId]
                    val prevObs = prevLim?.observedAt
                    val incObs = incLim.observedAt
                    if (prevObs != null && incObs != null && incObs.isBefore(prevObs)) {
                        prevLim
                    } else {
                        incLim
                    }
                }
            acc.copy(limits = mergedLimits)
        }
    return incoming.copy(accounts = mergedAccounts)
}
