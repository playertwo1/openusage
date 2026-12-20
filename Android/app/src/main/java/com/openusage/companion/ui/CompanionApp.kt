package com.openusage.companion.ui

import androidx.activity.compose.BackHandler
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.network.PairingQrPayload
import com.openusage.companion.ui.alerts.AlertsScreen
import com.openusage.companion.ui.cotas.CotasScreen
import com.openusage.companion.ui.detail.AccountDetailScreen
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.FavoritesScreen
import com.openusage.companion.ui.settings.PairingScreen
import com.openusage.companion.ui.settings.SettingsScreen

sealed interface CompanionRoute {
    data object Cotas : CompanionRoute
    data class AccountDetail(val accountId: String) : CompanionRoute
    data object Alerts : CompanionRoute
    data object Settings : CompanionRoute
    data object Pairing : CompanionRoute
    data object BluetoothPairing : CompanionRoute
    data object Favorites : CompanionRoute
}

@Composable
fun CompanionRouteRoot(
    viewModel: CompanionViewModel,
    modifier: Modifier = Modifier,
    initialRoute: CompanionRoute = CompanionRoute.Cotas,
    externalAccountId: String? = null,
    externalPairing: PairingQrPayload? = null,
    onExternalNavigationHandled: () -> Unit = {},
) {
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()
    CompanionApp(
        uiState = uiState,
        onEvent = viewModel::onEvent,
        modifier = modifier,
        initialRoute = initialRoute,
        externalAccountId = externalAccountId,
        externalPairing = externalPairing,
        onExternalNavigationHandled = onExternalNavigationHandled,
    )
}

@Composable
fun CompanionApp(
    uiState: CompanionUiState,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    initialRoute: CompanionRoute = CompanionRoute.Cotas,
    externalAccountId: String? = null,
    externalPairing: PairingQrPayload? = null,
    onExternalNavigationHandled: () -> Unit = {},
) {
    val backStack = remember(initialRoute) { mutableStateListOf(initialRoute) }
    val currentRoute = backStack.lastOrNull() ?: CompanionRoute.Cotas
    val previousRoute = if (backStack.size >= 2) backStack[backStack.lastIndex - 1] else null

    LaunchedEffect(externalAccountId, externalPairing) {
        if (externalPairing != null) {
            if (backStack.lastOrNull() != CompanionRoute.Pairing) {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(CompanionRoute.Settings)
                backStack.add(CompanionRoute.Pairing)
            }
        } else if (!externalAccountId.isNullOrBlank()) {
            val target = CompanionRoute.AccountDetail(externalAccountId)
            if (backStack.lastOrNull() != target) {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(target)
            }
            onExternalNavigationHandled()
        }
    }

    fun popToParent() {
        if (backStack.size > 1) {
            backStack.removeAt(backStack.lastIndex)
        }
    }

    fun navigateTo(route: CompanionRoute) {
        if (backStack.lastOrNull() != route) {
            backStack.add(route)
        }
    }

    BackHandler(enabled = backStack.size > 1) {
        popToParent()
    }

    when (currentRoute) {
        CompanionRoute.Cotas -> {
            CotasScreen(
                uiState = uiState,
                onOpenAccount = { accountId -> navigateTo(CompanionRoute.AccountDetail(accountId)) },
                onOpenAlerts = { navigateTo(CompanionRoute.Alerts) },
                onOpenSettings = { navigateTo(CompanionRoute.Settings) },
                onOpenPairing = { navigateTo(CompanionRoute.Pairing) },
                onOpenBluetoothPairing = { navigateTo(CompanionRoute.BluetoothPairing) },
                onEvent = onEvent,
                modifier = modifier,
            )
        }

        is CompanionRoute.AccountDetail -> {
            val targetAccount = uiState.findAccount(currentRoute.accountId)
            if (targetAccount == null) {
                if (uiState.isHydrated) {
                    LaunchedEffect(currentRoute.accountId, uiState.snapshot) {
                        backStack.clear()
                        backStack.add(CompanionRoute.Cotas)
                        onEvent(CompanionEvent.MissingAccountRedirected)
                    }
                }
            } else {
                AccountDetailScreen(
                    account = targetAccount,
                    uiState = uiState,
                    onBackToCotas = {
                        backStack.clear()
                        backStack.add(CompanionRoute.Cotas)
                    },
                    modifier = modifier,
                )
            }
        }

        CompanionRoute.Alerts -> {
            AlertsScreen(
                uiState = uiState,
                onBackToCotas = ::popToParent,
                onOpenAccount = { accountId -> navigateTo(CompanionRoute.AccountDetail(accountId)) },
                onEvent = onEvent,
                parentLabel = previousRoute?.backLabel() ?: "Cotas",
                modifier = modifier,
            )
        }

        CompanionRoute.Settings -> {
            SettingsScreen(
                uiState = uiState,
                onBackToCotas = ::popToParent,
                onOpenPairing = { navigateTo(CompanionRoute.Pairing) },
                onOpenBluetoothPairing = { navigateTo(CompanionRoute.BluetoothPairing) },
                onOpenFavorites = { navigateTo(CompanionRoute.Favorites) },
                onOpenAlerts = { navigateTo(CompanionRoute.Alerts) },
                onEvent = onEvent,
                modifier = modifier,
            )
        }

        CompanionRoute.BluetoothPairing -> {
            BluetoothPairingScreen(
                uiState = uiState,
                onBackToSettings = ::popToParent,
                onPairedSuccess = {
                    backStack.clear()
                    backStack.add(CompanionRoute.Cotas)
                },
                onEvent = onEvent,
                parentLabel = previousRoute?.backLabel() ?: "Ajustes",
                modifier = modifier,
            )
        }

        CompanionRoute.Pairing -> {
            PairingScreen(
                uiState = uiState,
                onBackToSettings = ::popToParent,
                onPairedSuccess = {
                    backStack.clear()
                    backStack.add(CompanionRoute.Cotas)
                },
                onEvent = onEvent,
                parentLabel = previousRoute?.backLabel() ?: "Ajustes",
                prefilledHost = externalPairing?.hostUrl,
                prefilledCode = externalPairing?.code,
                onPrefillConsumed = onExternalNavigationHandled,
                modifier = modifier,
            )
        }

        CompanionRoute.Favorites -> {
            FavoritesScreen(
                uiState = uiState,
                onBackToSettings = ::popToParent,
                onEvent = onEvent,
                modifier = modifier,
            )
        }
    }
}

private fun CompanionRoute.backLabel(): String = when (this) {
    CompanionRoute.Cotas -> "Cotas"
    CompanionRoute.Settings -> "Ajustes"
    CompanionRoute.Alerts -> "Alertas"
    CompanionRoute.Pairing -> "Conectar ao PC"
    CompanionRoute.BluetoothPairing -> "Bluetooth"
    CompanionRoute.Favorites -> "Favoritos"
    is CompanionRoute.AccountDetail -> "Conta"
}
