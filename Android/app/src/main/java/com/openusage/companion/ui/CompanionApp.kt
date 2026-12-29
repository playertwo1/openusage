package com.openusage.companion.ui

import androidx.activity.compose.BackHandler
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.snapshots.SnapshotStateList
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

enum class ExternalDestination(
    val wireValue: String,
) {
    COTAS("cotas"),
    PAIRING("pairing"),
    FAVORITES("favorites"),
    ACCOUNT_DETAIL("account_detail"),
    ;

    companion object {
        fun fromWire(value: String?): ExternalDestination? = entries.firstOrNull { it.wireValue == value }
    }
}

sealed interface CompanionRoute {
    data object Cotas : CompanionRoute

    data class AccountDetail(
        val accountId: String,
    ) : CompanionRoute

    data object Alerts : CompanionRoute

    data object Settings : CompanionRoute

    data object Pairing : CompanionRoute

    data object BluetoothPairing : CompanionRoute

    data object Favorites : CompanionRoute
}

internal fun CompanionRoute.navigationLabel(): String =
    when (this) {
        CompanionRoute.Cotas -> "Cotas"
        is CompanionRoute.AccountDetail -> "Detalhes"
        CompanionRoute.Alerts -> "Alertas"
        CompanionRoute.Settings -> "Ajustes"
        CompanionRoute.Pairing -> "Conectar ao PC"
        CompanionRoute.BluetoothPairing -> "Bluetooth"
        CompanionRoute.Favorites -> "Favoritos"
    }

private const val ROUTE_COTAS = "cotas"
private const val ROUTE_ACCOUNT_DETAIL_PREFIX = "account_detail:"
private const val ROUTE_ALERTS = "alerts"
private const val ROUTE_SETTINGS = "settings"
private const val ROUTE_PAIRING = "pairing"
private const val ROUTE_BLUETOOTH_PAIRING = "bluetooth_pairing"
private const val ROUTE_FAVORITES = "favorites"

private fun CompanionRoute.encodeRoute(): String =
    when (this) {
        CompanionRoute.Cotas -> ROUTE_COTAS
        is CompanionRoute.AccountDetail -> "$ROUTE_ACCOUNT_DETAIL_PREFIX$accountId"
        CompanionRoute.Alerts -> ROUTE_ALERTS
        CompanionRoute.Settings -> ROUTE_SETTINGS
        CompanionRoute.Pairing -> ROUTE_PAIRING
        CompanionRoute.BluetoothPairing -> ROUTE_BLUETOOTH_PAIRING
        CompanionRoute.Favorites -> ROUTE_FAVORITES
    }

private fun decodeRoute(encoded: String): CompanionRoute =
    when {
        encoded == ROUTE_COTAS -> CompanionRoute.Cotas
        encoded.startsWith(ROUTE_ACCOUNT_DETAIL_PREFIX) ->
            CompanionRoute.AccountDetail(encoded.removePrefix(ROUTE_ACCOUNT_DETAIL_PREFIX))
        encoded == ROUTE_ALERTS -> CompanionRoute.Alerts
        encoded == ROUTE_SETTINGS -> CompanionRoute.Settings
        encoded == ROUTE_PAIRING -> CompanionRoute.Pairing
        encoded == ROUTE_BLUETOOTH_PAIRING -> CompanionRoute.BluetoothPairing
        encoded == ROUTE_FAVORITES -> CompanionRoute.Favorites
        else -> CompanionRoute.Cotas
    }

private val CompanionBackStackSaver =
    listSaver<SnapshotStateList<CompanionRoute>, String>(
        save = { stack -> stack.map { it.encodeRoute() } },
        restore = { encodedRoutes ->
            mutableStateListOf<CompanionRoute>().apply {
                if (encodedRoutes.isEmpty()) {
                    add(CompanionRoute.Cotas)
                } else {
                    addAll(encodedRoutes.map(::decodeRoute))
                }
            }
        },
    )

@Composable
fun CompanionRouteRoot(
    viewModel: CompanionViewModel,
    modifier: Modifier = Modifier,
    initialRoute: CompanionRoute = CompanionRoute.Cotas,
    externalDestination: ExternalDestination? = null,
    externalAccountId: String? = null,
    externalPairing: PairingQrPayload? = null,
    externalNavigationToken: Long = 0L,
    onExternalNavigationHandled: () -> Unit = {},
) {
    val uiState by viewModel.uiState.collectAsStateWithLifecycle()
    CompanionApp(
        uiState = uiState,
        onEvent = viewModel::onEvent,
        modifier = modifier,
        initialRoute = initialRoute,
        externalDestination = externalDestination,
        externalAccountId = externalAccountId,
        externalPairing = externalPairing,
        externalNavigationToken = externalNavigationToken,
        onExternalNavigationHandled = onExternalNavigationHandled,
    )
}

@Composable
fun CompanionApp(
    uiState: CompanionUiState,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
    initialRoute: CompanionRoute = CompanionRoute.Cotas,
    externalDestination: ExternalDestination? = null,
    externalAccountId: String? = null,
    externalPairing: PairingQrPayload? = null,
    externalNavigationToken: Long = 0L,
    onExternalNavigationHandled: () -> Unit = {},
) {
    val backStack =
        rememberSaveable(initialRoute, saver = CompanionBackStackSaver) {
            mutableStateListOf(initialRoute)
        }
    val currentRoute = backStack.lastOrNull() ?: CompanionRoute.Cotas
    val previousRoute = backStack.getOrNull(backStack.lastIndex - 1)

    LaunchedEffect(externalNavigationToken, externalDestination, externalAccountId, externalPairing) {
        when {
            externalPairing != null -> {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(CompanionRoute.Settings)
                backStack.add(CompanionRoute.Pairing)
            }
            externalDestination == ExternalDestination.COTAS -> {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                onExternalNavigationHandled()
            }
            externalDestination == ExternalDestination.PAIRING -> {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(CompanionRoute.Settings)
                backStack.add(CompanionRoute.Pairing)
                onExternalNavigationHandled()
            }
            externalDestination == ExternalDestination.FAVORITES -> {
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(CompanionRoute.Settings)
                backStack.add(CompanionRoute.Favorites)
                onExternalNavigationHandled()
            }
            (externalDestination == null || externalDestination == ExternalDestination.ACCOUNT_DETAIL) &&
                !externalAccountId.isNullOrBlank() -> {
                val target = CompanionRoute.AccountDetail(externalAccountId)
                backStack.clear()
                backStack.add(CompanionRoute.Cotas)
                backStack.add(target)
                onExternalNavigationHandled()
            }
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
                LaunchedEffect(currentRoute.accountId, uiState.snapshot) {
                    backStack.clear()
                    backStack.add(CompanionRoute.Cotas)
                    onEvent(CompanionEvent.MissingAccountRedirected)
                }
            } else {
                AccountDetailScreen(
                    account = targetAccount,
                    uiState = uiState,
                    onBackToCotas = ::popToParent,
                    parentLabel = previousRoute?.navigationLabel() ?: "Cotas",
                    onRefresh = { onEvent(CompanionEvent.RetryConnection) },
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
                parentLabel = previousRoute?.navigationLabel() ?: "Cotas",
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
                parentLabel = previousRoute?.navigationLabel() ?: "Ajustes",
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
                parentLabel = previousRoute?.navigationLabel() ?: "Ajustes",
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
