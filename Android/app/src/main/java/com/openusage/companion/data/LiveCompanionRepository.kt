package com.openusage.companion.data

import android.content.Context
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.AndroidBleGattTransport
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothPairResult
import com.openusage.companion.network.BluetoothSnapshotResult
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.LanSnapshotResult
import com.openusage.companion.network.PairResult
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.security.SecretVault
import com.openusage.companion.widget.CompanionGlanceWidget
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.time.Instant
import java.time.ZoneId
import java.util.concurrent.atomic.AtomicBoolean

class LiveCompanionRepository(
    private val appContext: Context,
    private val sqliteStore: CompanionSqliteStore,
    private val vault: SecretVault,
    private val api: CompanionApiClient,
    private val fixtureReader: (String) -> String,
    private val bluetoothClient: BluetoothCompanionClient? = null,
    private val lanClient: LanCompanionClient? = null,
    private val clock: () -> Instant = { Instant.now() },
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val mainDispatcher: CoroutineDispatcher = Dispatchers.Main,
    private val scheduleWork: () -> Unit = { CompanionRefreshWorker.schedule(appContext) },
    private val cancelWork: () -> Unit = { CompanionRefreshWorker.cancel(appContext) },
    private val notifyAlerts: (List<LocalAlertRecord>) -> Unit = { CompanionNotificationHelper.postAlerts(appContext, it) },
    private val updateWidgets: suspend () -> Unit = { CompanionGlanceWidget.updateAll(appContext) },
) : CompanionRepository {

    private val scope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val closed = AtomicBoolean(false)
    private val alertEvaluator = AlertEvaluator()
    private val refreshInFlight = AtomicBoolean(false)
    private val _state: MutableStateFlow<CompanionUiState>
    override val state: StateFlow<CompanionUiState>

    init {
        val persisted = sqliteStore.load()
        alertEvaluator.restoreStates(persisted.windowStates)
        val parsedSnapshot = persisted.lastSnapshotJson
            ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
            ?.snapshot
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        _state = MutableStateFlow(
            CompanionUiState(
                isPaired = persisted.isPaired,
                demoMode = persisted.demoMode,
                hostUrl = persisted.hostUrl,
                hostId = persisted.hostId,
                bluetoothDeviceAddress = persisted.bluetoothDeviceAddress,
                bluetoothHostLabel = persisted.bluetoothHostLabel,
                transportMode = persisted.transportMode,
                activeChannel = ActiveChannel.LAST_READING,
                connectionOnline = false,
                snapshot = parsedSnapshot,
                alertPrefs = AlertPreferences(
                    alertsEnabled = persisted.alertsEnabled,
                    enable5hWindow = persisted.enable5hWindow,
                    enableWeeklyWindow = persisted.enableWeeklyWindow,
                    enabledRemainingBands = persisted.enabledRemainingBands,
                    notificationsPermissionGranted = hasPerm,
                ),
                alertHistory = persisted.alertHistory,
                favorites = persisted.favorites,
                now = clock(),
                zoneId = ZoneId.systemDefault(),
            ),
        )
        state = _state.asStateFlow()
        if (persisted.demoMode) {
            selectScenario(SimulationScenario.VALID)
        }
    }

    override fun selectScenario(scenario: SimulationScenario) {
        val raw = fixtureReader(scenario.assetPath)
        val now = when (scenario) {
            SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
            SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
            SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
        }
        val online = scenario != SimulationScenario.OFFLINE_STALE
        val parsed = (SnapshotParser.parse(raw) as? SnapshotParseResult.Success)?.snapshot
        if (scenario == SimulationScenario.VALID) {
            alertEvaluator.clear()
            sqliteStore.clearWindowStatesForHost(CompanionUiState.DEFAULT_SIMULATED_HOST)
        }

        val favorites = _state.value.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES }
        val newAlerts = if (parsed != null) {
            alertEvaluator.evaluate(
                host = CompanionUiState.DEFAULT_SIMULATED_HOST,
                snapshot = parsed,
                prefs = _state.value.alertPrefs,
                now = now,
                connectionOnline = online,
                ttl = _state.value.ttl,
            )
        } else {
            emptyList()
        }

        _state.update { prev ->
            prev.copy(
                activeScenario = scenario,
                isPaired = true,
                demoMode = true,
                hostUrl = CompanionUiState.DEFAULT_SIMULATED_HOST,
                activeChannel = if (online) ActiveChannel.TAILSCALE else ActiveChannel.LAST_READING,
                connectionOnline = online,
                snapshot = parsed,
                schemaWarning = null,
                pairingError = null,
                bluetoothError = null,
                transientNotice = null,
                favorites = favorites,
                alertHistory = (newAlerts + prev.alertHistory).distinctBy { it.id }.take(20),
                now = now,
            )
        }
        persistConfig()
        if (parsed != null) {
            val commit = sqliteStore.evaluateAndCommitSnapshot(
                host = CompanionUiState.DEFAULT_SIMULATED_HOST,
                snapshotJson = raw,
                incomingSnapshot = parsed,
                now = now,
                connectionOnline = online,
                ttl = _state.value.ttl,
                notificationsPermissionGranted = _state.value.alertPrefs.notificationsPermissionGranted,
            )
            _state.update { it.copy(alertHistory = commit.alertHistory) }
            scope.launch { updateWidgets() }
        }
    }

    override fun pairWithHost(rawUrl: String, rawCode: String, onSuccess: () -> Unit): Boolean {
        val validatedUrl = api.validateHostUrl(rawUrl)
        if (validatedUrl == null) {
            _state.update {
                it.copy(pairingError = "Use apenas HTTPS válido do Tailscale Serve (ex.: https://pc.tailnet.ts.net).")
            }
            return false
        }
        val trimmedCode = rawCode.trim()
        if (trimmedCode.length < 4 || trimmedCode.length > 32 || !trimmedCode.all { it.isLetterOrDigit() || it == '-' }) {
            _state.update { it.copy(pairingError = "Informe o código exibido no OpenUsage do Windows.") }
            return false
        }

        _state.update { it.copy(isRefreshing = true, pairingError = null) }
        scope.launch {
            when (val result = api.pair(validatedUrl, trimmedCode)) {
                is PairResult.Success -> {
                    val prev = _state.value
                    if (prev.isPaired && !prev.demoMode && prev.hostId.isNotBlank() &&
                        result.hostId.isNotBlank() && prev.hostId != result.hostId
                    ) {
                        _state.update {
                            it.copy(
                                isRefreshing = false,
                                pairingError = "Este endereço pertence a outro notebook. Desconecte o PC atual antes de trocar.",
                            )
                        }
                        return@launch
                    }
                    val sameHost = prev.isPaired && !prev.demoMode &&
                        (prev.hostId.isNotBlank() && prev.hostId == result.hostId || prev.hostUrl == validatedUrl)
                    try {
                        vault.saveToken(result.token)
                    } catch (e: Exception) {
                        if (e is CancellationException) throw e
                        _state.update {
                            it.copy(
                                isRefreshing = false,
                                pairingError = "Não foi possível proteger a credencial no Android Keystore. Tente parear novamente.",
                            )
                        }
                        return@launch
                    }
                    if (!sameHost) {
                        alertEvaluator.clear()
                    }
                    _state.update {
                        it.copy(
                            isPaired = true,
                            demoMode = false,
                            hostUrl = validatedUrl,
                            hostId = result.hostId.ifBlank { it.hostId },
                            activeChannel = ActiveChannel.TAILSCALE,
                            connectionOnline = true,
                            pairingError = null,
                            schemaWarning = null,
                            transientNotice = "Conectado ao OpenUsage Windows.",
                            isRefreshing = false,
                        )
                    }
                    persistConfig()
                    scheduleWork()
                    withContext(mainDispatcher) { onSuccess() }
                    refreshNowInternal()
                }

                is PairResult.Failed -> {
                    _state.update { it.copy(isRefreshing = false, pairingError = result.message) }
                }
            }
        }
        return false
    }

    override fun scanBluetoothHosts() {
        val ble = bluetoothClient ?: run {
            _state.update { it.copy(bluetoothError = "Bluetooth indisponível neste aparelho.") }
            return
        }
        _state.update { it.copy(isScanningBluetooth = true, bluetoothError = null) }
        scope.launch {
            val result = ble.scanHosts()
            result.fold(
                onSuccess = { hosts ->
                    _state.update {
                        it.copy(
                            isScanningBluetooth = false,
                            discoveredBluetoothHosts = hosts,
                            bluetoothError = if (hosts.isEmpty()) {
                                "Nenhum notebook com OpenUsage Bluetooth ativo encontrado."
                            } else {
                                null
                            },
                        )
                    }
                },
                onFailure = { error ->
                    _state.update {
                        it.copy(
                            isScanningBluetooth = false,
                            bluetoothError = error.message ?: "Não foi possível buscar por Bluetooth.",
                        )
                    }
                },
            )
        }
    }

    override fun pairWithBluetooth(
        deviceAddress: String,
        hostLabel: String,
        rawCode: String,
        onSuccess: () -> Unit,
    ) {
        val ble = bluetoothClient ?: run {
            _state.update { it.copy(bluetoothError = "Bluetooth indisponível neste aparelho.") }
            return
        }
        if (deviceAddress.isBlank()) {
            _state.update { it.copy(bluetoothError = "Selecione o notebook encontrado por Bluetooth.") }
            return
        }
        _state.update { it.copy(isRefreshing = true, bluetoothError = null) }
        scope.launch {
            when (val result = ble.pair(deviceAddress, rawCode)) {
                is BluetoothPairResult.Success -> {
                    val prev = _state.value
                    if (prev.isPaired && !prev.demoMode && prev.hostId.isNotBlank() && prev.hostId != result.hostId) {
                        _state.update {
                            it.copy(
                                isRefreshing = false,
                                bluetoothError = "Identidade diferente do PC já pareado. Desconecte antes de trocar de notebook.",
                            )
                        }
                        return@launch
                    }
                    val sameHost = prev.isPaired && !prev.demoMode &&
                        (prev.hostId.isBlank() || prev.hostId == result.hostId)
                    try {
                        vault.saveBluetoothToken(result.token)
                    } catch (e: Exception) {
                        if (e is CancellationException) throw e
                        _state.update {
                            it.copy(
                                isRefreshing = false,
                                bluetoothError = "Não foi possível proteger a credencial Bluetooth no Android Keystore. Tente parear novamente.",
                            )
                        }
                        return@launch
                    }
                    if (!sameHost) {
                        alertEvaluator.clear()
                    }
                    _state.update {
                        it.copy(
                            isPaired = true,
                            demoMode = false,
                            hostId = result.hostId,
                            bluetoothDeviceAddress = deviceAddress,
                            bluetoothHostLabel = hostLabel.ifBlank { "Notebook Windows" },
                            activeChannel = ActiveChannel.BLUETOOTH,
                            connectionOnline = true,
                            bluetoothError = null,
                            schemaWarning = null,
                            transientNotice = "Bluetooth pareado (${result.hostId}).",
                            isRefreshing = false,
                        )
                    }
                    persistConfig()
                    withContext(mainDispatcher) { onSuccess() }
                    refreshNowInternal()
                }

                is BluetoothPairResult.Failed -> {
                    _state.update { it.copy(isRefreshing = false, bluetoothError = result.message) }
                }
            }
        }
    }

    override fun setTransportMode(mode: TransportMode) {
        _state.update { it.copy(transportMode = mode) }
        persistConfig()
        val current = _state.value
        if (current.isPaired && !current.demoMode) {
            scope.launch { refreshNowInternal() }
        }
    }

    override fun clearBluetoothPairing() {
        vault.clearBluetoothToken()
        _state.update { prev ->
            val stillHasTailscale = prev.hostUrl.isNotBlank() && !vault.readToken().isNullOrBlank()
            prev.copy(
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                bluetoothError = null,
                isPaired = stillHasTailscale,
                activeChannel = if (prev.activeChannel == ActiveChannel.BLUETOOTH) {
                    ActiveChannel.LAST_READING
                } else {
                    prev.activeChannel
                },
                connectionOnline = if (prev.activeChannel == ActiveChannel.BLUETOOTH) false else prev.connectionOnline,
                transientNotice = "Pareamento Bluetooth removido.",
            )
        }
        persistConfig()
    }

    override fun disconnectAndClearLocalData() {
        cancelWork()
        vault.clear()
        sqliteStore.wipeAll()
        alertEvaluator.clear()
        _state.update {
            it.copy(
                isPaired = false,
                demoMode = false,
                isRefreshing = false,
                hostUrl = "",
                hostId = "",
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                activeChannel = ActiveChannel.LAST_READING,
                connectionOnline = false,
                snapshot = null,
                schemaWarning = null,
                pairingError = null,
                bluetoothError = null,
                discoveredBluetoothHosts = emptyList(),
                alertHistory = emptyList(),
                favorites = emptyList(),
                transientNotice = "Credencial, cache e favoritos removidos.",
            )
        }
        scope.launch { updateWidgets() }
    }

    override fun retryConnection() {
        val current = _state.value
        if (current.demoMode) {
            selectScenario(SimulationScenario.VALID)
            return
        }
        if (!current.isPaired) return
        scope.launch { refreshNowInternal() }
    }

    override fun refreshOnForeground() {
        val current = _state.value
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        if (current.alertPrefs.notificationsPermissionGranted != hasPerm && !current.demoMode) {
            _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = hasPerm)) }
        }
        if (!current.isPaired || current.demoMode) return
        scope.launch { refreshNowInternal() }
    }

    internal suspend fun refreshNowForTest() = refreshNowInternal()

    private suspend fun refreshNowInternal() {
        val current = _state.value
        if (!current.isPaired || current.demoMode) return
        val hasBle = current.bluetoothDeviceAddress.isNotBlank() && bluetoothClient != null && !vault.readBluetoothToken().isNullOrBlank()
        val hasTailscale = current.hostUrl.isNotBlank() && !vault.readToken().isNullOrBlank()
        val lanTokens = listOfNotNull(vault.readBluetoothToken(), vault.readToken()).filter { it.isNotBlank() }
        val hasLan = lanClient != null && current.hostId.isNotBlank() && lanTokens.isNotEmpty()
        if (!hasBle && !hasTailscale && !hasLan) {
            _state.update {
                it.copy(
                    connectionOnline = false,
                    activeChannel = ActiveChannel.LAST_READING,
                    schemaWarning = "Credencial ausente. Conecte este celular novamente.",
                )
            }
            return
        }
        if (!refreshInFlight.compareAndSet(false, true)) return
        _state.update { it.copy(isRefreshing = true) }
        try {
            val now = clock()
            val channels = when (current.transportMode) {
                TransportMode.AUTO -> listOfNotNull(
                    ActiveChannel.WIFI.takeIf { hasLan },
                    ActiveChannel.BLUETOOTH.takeIf { hasBle },
                    ActiveChannel.TAILSCALE.takeIf { hasTailscale },
                )
                TransportMode.BLUETOOTH -> listOfNotNull(ActiveChannel.BLUETOOTH.takeIf { hasBle })
                TransportMode.TAILSCALE -> listOfNotNull(ActiveChannel.TAILSCALE.takeIf { hasTailscale })
                TransportMode.WIFI -> listOfNotNull(ActiveChannel.WIFI.takeIf { hasLan })
            }

            var handled = false
            var lastWarning: String? = null
            var lastNotice: String? = null
            var lastBleError: String? = null

            for (channel in channels) {
                if (channel == ActiveChannel.WIFI) {
                    // LAN errors are unauthenticated, so they never mark the phone as revoked.
                    when (val lanRes = lanClient!!.fetchSnapshot(current.hostId, lanTokens)) {
                        is LanSnapshotResult.Success -> {
                            applyRemoteSnapshot(lanRes.rawJson, ActiveChannel.WIFI, now)
                            handled = true
                            break
                        }
                        LanSnapshotResult.WarmingUp -> lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        else -> Unit
                    }
                } else if (channel == ActiveChannel.BLUETOOTH) {
                    val bleToken = vault.readBluetoothToken().orEmpty()
                    when (val bleRes = bluetoothClient!!.fetchSnapshot(current.bluetoothDeviceAddress, bleToken, current.hostId)) {
                        is BluetoothSnapshotResult.Success -> {
                            applyRemoteSnapshot(bleRes.rawJson, ActiveChannel.BLUETOOTH, now)
                            handled = true
                            break
                        }
                        BluetoothSnapshotResult.Unauthorized -> {
                            lastBleError = "Bluetooth revogado ou não autorizado no Windows."
                            lastWarning = lastBleError
                        }
                        BluetoothSnapshotResult.WarmingUp -> {
                            lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        }
                        is BluetoothSnapshotResult.HostMismatch -> {
                            lastBleError = "Identidade Bluetooth não corresponde ao notebook pareado."
                            lastWarning = lastBleError
                        }
                        is BluetoothSnapshotResult.Error -> {
                            lastBleError = bleRes.message
                        }
                    }
                } else if (channel == ActiveChannel.TAILSCALE) {
                    val token = vault.readToken().orEmpty()
                    when (val remote = api.fetchSnapshot(current.hostUrl, token)) {
                        is RemoteSnapshotResult.Success -> {
                            applyRemoteSnapshot(remote.rawJson, ActiveChannel.TAILSCALE, now)
                            handled = true
                            break
                        }
                        RemoteSnapshotResult.Unauthorized -> {
                            lastWarning = "Dispositivo revogado ou não autorizado. Pareie novamente."
                        }
                        RemoteSnapshotResult.WarmingUp -> {
                            lastNotice = "OpenUsage Windows ainda iniciando coleta."
                        }
                        is RemoteSnapshotResult.Error -> Unit
                    }
                }
            }

            if (!handled) {
                _state.update {
                    it.copy(
                        now = now,
                        connectionOnline = false,
                        activeChannel = ActiveChannel.LAST_READING,
                        bluetoothError = lastBleError,
                        schemaWarning = lastWarning ?: it.schemaWarning,
                        transientNotice = lastNotice ?: it.transientNotice,
                    )
                }
            }
            updateWidgets()
        } finally {
            refreshInFlight.set(false)
            _state.update { it.copy(isRefreshing = false) }
        }
    }

    private fun applyRemoteSnapshot(rawJson: String, channel: ActiveChannel, now: Instant) {
        when (val parsed = SnapshotParser.parse(rawJson)) {
            is SnapshotParseResult.Success -> {
                val prev = _state.value
                val commit = sqliteStore.evaluateAndCommitSnapshot(
                    host = prev.canonicalHostKey,
                    snapshotJson = rawJson,
                    incomingSnapshot = parsed.snapshot,
                    now = now,
                    connectionOnline = true,
                    ttl = prev.ttl,
                    notificationsPermissionGranted = prev.alertPrefs.notificationsPermissionGranted,
                )
                notifyAlerts(commit.newAlerts)
                _state.update { current ->
                    current.copy(
                        snapshot = commit.mergedSnapshot,
                        now = now,
                        activeChannel = channel,
                        connectionOnline = true,
                        schemaWarning = null,
                        bluetoothError = if (channel == ActiveChannel.BLUETOOTH) null else current.bluetoothError,
                        alertHistory = commit.alertHistory,
                    )
                }
            }

            is SnapshotParseResult.UnsupportedMajorVersion -> {
                _state.update {
                    it.copy(
                        now = now,
                        schemaWarning = "Versão incompatível do contrato (v${parsed.version}). Atualize o app.",
                    )
                }
            }

            is SnapshotParseResult.Invalid -> {
                _state.update {
                    it.copy(
                        now = now,
                        schemaWarning = "Leitura rejeitada pelo contrato; preservando cache anterior.",
                    )
                }
            }
        }
    }

    override fun updateAlertsEnabled(enabled: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(alertsEnabled = enabled)) }
        persistConfig()
    }

    override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {
        _state.update { prev ->
            val updated = when (window) {
                AlertWindow.FIVE_HOURS -> prev.alertPrefs.copy(enable5hWindow = enabled)
                AlertWindow.WEEKLY -> prev.alertPrefs.copy(enableWeeklyWindow = enabled)
            }
            prev.copy(alertPrefs = updated)
        }
        persistConfig()
    }

    override fun updateAlertBand(band: AlertBand, enabled: Boolean) {
        _state.update { prev ->
            val updatedBands = if (enabled) {
                prev.alertPrefs.enabledRemainingBands + band
            } else {
                prev.alertPrefs.enabledRemainingBands - band
            }
            prev.copy(alertPrefs = prev.alertPrefs.copy(enabledRemainingBands = updatedBands))
        }
        persistConfig()
    }

    override fun updateNotificationPermission(granted: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = granted)) }
    }

    override fun addOrReplaceFavorite(candidate: FavoriteMetricRef, replaceIndex: Int?) {
        _state.update { current ->
            if (current.favorites.contains(candidate)) return@update current
            val updated = when {
                current.favorites.size < CompanionUiState.MAX_FAVORITES -> current.favorites + candidate
                replaceIndex != null && replaceIndex in current.favorites.indices ->
                    current.favorites.toMutableList().also { list -> list[replaceIndex] = candidate }
                else -> current.favorites
            }
            current.copy(favorites = updated)
        }
        persistConfig()
        scope.launch { updateWidgets() }
    }

    override fun removeFavorite(target: FavoriteMetricRef) {
        _state.update { current ->
            current.copy(favorites = current.favorites.filterNot { it == target })
        }
        persistConfig()
        scope.launch { updateWidgets() }
    }

    override fun moveFavorite(fromIndex: Int, toIndex: Int) {
        _state.update { current ->
            if (fromIndex !in current.favorites.indices || toIndex !in current.favorites.indices) return@update current
            val list = current.favorites.toMutableList()
            val item = list.removeAt(fromIndex)
            list.add(toIndex, item)
            current.copy(favorites = list)
        }
        persistConfig()
        scope.launch { updateWidgets() }
    }

    override fun notifyMissingAccountRedirect() {
        _state.update { it.copy(transientNotice = "A conta selecionada não está mais compartilhada.") }
    }

    override fun clearNotice() {
        _state.update { it.copy(transientNotice = null) }
    }

    internal val isScopeActive: Boolean
        get() = scope.isActive

    override fun close() {
        if (!closed.compareAndSet(false, true)) return
        scope.cancel()
        sqliteStore.close()
    }

    private fun persistConfig() {
        val current = _state.value
        sqliteStore.saveConfig(
            isPaired = current.isPaired,
            demoMode = current.demoMode,
            hostUrl = current.hostUrl,
            hostId = current.hostId,
            bluetoothDeviceAddress = current.bluetoothDeviceAddress,
            bluetoothHostLabel = current.bluetoothHostLabel,
            transportMode = current.transportMode,
            alertsEnabled = current.alertPrefs.alertsEnabled,
            enable5hWindow = current.alertPrefs.enable5hWindow,
            enableWeeklyWindow = current.alertPrefs.enableWeeklyWindow,
            enabledRemainingBands = current.alertPrefs.enabledRemainingBands,
            favorites = current.favorites,
        )
    }

    companion object {
        fun fromContext(context: Context): LiveCompanionRepository {
            val app = context.applicationContext
            return LiveCompanionRepository(
                appContext = app,
                sqliteStore = CompanionSqliteStore(app),
                vault = KeystoreSecretVault(app),
                api = CompanionApiClient(),
                bluetoothClient = BluetoothCompanionClient(AndroidBleGattTransport(app)),
                lanClient = LanCompanionClient(),
                fixtureReader = { path -> app.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() } },
            )
        }
    }
}
