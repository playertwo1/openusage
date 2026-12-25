package com.openusage.companion.ui

import android.content.Context
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.CompanionRepository
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.data.TransportMode
import kotlinx.coroutines.flow.StateFlow

sealed interface CompanionEvent {
    data class SelectScenario(
        val scenario: SimulationScenario,
    ) : CompanionEvent

    data class SubmitPairing(
        val hostUrl: String,
        val code: String,
        val onSuccess: () -> Unit,
    ) : CompanionEvent

    data class SubmitBluetoothPairing(
        val deviceAddress: String,
        val hostLabel: String,
        val code: String,
        val onSuccess: () -> Unit,
    ) : CompanionEvent

    data object ScanBluetoothHosts : CompanionEvent

    data class SetTransportMode(
        val mode: TransportMode,
    ) : CompanionEvent

    data object ClearBluetoothPairing : CompanionEvent

    data object DisconnectAndWipe : CompanionEvent

    data object RetryConnection : CompanionEvent

    data object RefreshOnForeground : CompanionEvent

    data class SetAlertsEnabled(
        val enabled: Boolean,
    ) : CompanionEvent

    data class SetResetNotifications(
        val enabled: Boolean,
    ) : CompanionEvent

    data class SetAlertWindow(
        val window: AlertWindow,
        val enabled: Boolean,
    ) : CompanionEvent

    data class SetAlertBand(
        val band: AlertBand,
        val enabled: Boolean,
    ) : CompanionEvent

    data class SetNotificationPermission(
        val granted: Boolean,
    ) : CompanionEvent

    data class AddOrReplaceFavorite(
        val ref: FavoriteMetricRef,
        val replaceIndex: Int? = null,
    ) : CompanionEvent

    data class RemoveFavorite(
        val ref: FavoriteMetricRef,
    ) : CompanionEvent

    data class MoveFavorite(
        val fromIndex: Int,
        val toIndex: Int,
    ) : CompanionEvent

    data object MissingAccountRedirected : CompanionEvent

    data object DismissNotice : CompanionEvent
}

class CompanionViewModel(
    private val repository: CompanionRepository,
) : ViewModel() {
    val uiState: StateFlow<CompanionUiState> = repository.state

    fun onEvent(event: CompanionEvent) {
        when (event) {
            is CompanionEvent.SelectScenario -> repository.selectScenario(event.scenario)
            is CompanionEvent.SubmitPairing -> repository.pairWithHost(event.hostUrl, event.code, event.onSuccess)
            is CompanionEvent.SubmitBluetoothPairing ->
                repository.pairWithBluetooth(
                    event.deviceAddress,
                    event.hostLabel,
                    event.code,
                    event.onSuccess,
                )
            CompanionEvent.ScanBluetoothHosts -> repository.scanBluetoothHosts()
            is CompanionEvent.SetTransportMode -> repository.setTransportMode(event.mode)
            CompanionEvent.ClearBluetoothPairing -> repository.clearBluetoothPairing()
            CompanionEvent.DisconnectAndWipe -> repository.disconnectAndClearLocalData()
            CompanionEvent.RetryConnection -> repository.retryConnection()
            CompanionEvent.RefreshOnForeground -> repository.refreshOnForeground()
            is CompanionEvent.SetAlertsEnabled -> repository.updateAlertsEnabled(event.enabled)
            is CompanionEvent.SetResetNotifications -> repository.updateResetNotifications(event.enabled)
            is CompanionEvent.SetAlertWindow -> repository.updateAlertWindow(event.window, event.enabled)
            is CompanionEvent.SetAlertBand -> repository.updateAlertBand(event.band, event.enabled)
            is CompanionEvent.SetNotificationPermission -> repository.updateNotificationPermission(event.granted)
            is CompanionEvent.AddOrReplaceFavorite -> repository.addOrReplaceFavorite(event.ref, event.replaceIndex)
            is CompanionEvent.RemoveFavorite -> repository.removeFavorite(event.ref)
            is CompanionEvent.MoveFavorite -> repository.moveFavorite(event.fromIndex, event.toIndex)
            CompanionEvent.MissingAccountRedirected -> repository.notifyMissingAccountRedirect()
            CompanionEvent.DismissNotice -> repository.clearNotice()
        }
    }

    override fun onCleared() {
        super.onCleared()
        repository.close()
    }

    companion object {
        fun factory(context: Context): ViewModelProvider.Factory =
            object : ViewModelProvider.Factory {
                @Suppress("UNCHECKED_CAST")
                override fun <T : ViewModel> create(modelClass: Class<T>): T = CompanionViewModel(LiveCompanionRepository.fromContext(context)) as T
            }
    }
}
