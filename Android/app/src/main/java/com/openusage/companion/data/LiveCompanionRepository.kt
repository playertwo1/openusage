package com.openusage.companion.data

import android.content.Context
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.AndroidBleGattTransport
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothPairResult
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.PairResult
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.security.SecretVault
import com.openusage.companion.widget.CompanionGlanceWidget
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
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
    private val isWifiConnected: () -> Boolean = { true },
) : CompanionRepository {
    private val scope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val closed = AtomicBoolean(false)
    private val sessionLock = Any()

    @Volatile
    private var sessionEpoch = 0L
    private val activeSessionJobs = mutableSetOf<Job>()
    private val refreshInFlight = AtomicBoolean(false)
    private val pairingInFlight = AtomicBoolean(false)
    private val snapshotFetcher =
        CompanionSnapshotFetcher(
            vault = vault,
            api = api,
            lanClient = lanClient,
            bluetoothClient = bluetoothClient,
            isWifiConnected = isWifiConnected,
            ioDispatcher = ioDispatcher,
        )
    private val _state: MutableStateFlow<CompanionUiState>
    override val state: StateFlow<CompanionUiState>

    init {
        val persisted = sqliteStore.load(includeWindowStates = false)
        val parsedSnapshot =
            persisted.lastSnapshotJson
                ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
                ?.snapshot
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        val credentials = snapshotFetcher.inspectCredentials()
        _state =
            MutableStateFlow(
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
                    hasTailscaleToken = credentials.hasTailscaleToken,
                    hasBluetoothToken = credentials.hasBluetoothToken,
                    hasLanToken = credentials.hasLanToken,
                    alertPrefs =
                        AlertPreferences(
                            alertsEnabled = persisted.alertsEnabled,
                            enable5hWindow = persisted.enable5hWindow,
                            enableWeeklyWindow = persisted.enableWeeklyWindow,
                            enabledRemainingBands = persisted.enabledRemainingBands,
                            enableResetNotifications = persisted.enableResetNotifications,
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
        val now =
            when (scenario) {
                SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
                SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
                SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
            }
        val online = scenario != SimulationScenario.OFFLINE_STALE
        val parsed = (SnapshotParser.parse(raw) as? SnapshotParseResult.Success)?.snapshot
        if (scenario == SimulationScenario.VALID) {
            sqliteStore.clearWindowStatesForHost(CompanionUiState.DEFAULT_SIMULATED_HOST)
        }

        val favorites = _state.value.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES }

        _state.update { prev ->
            prev.copy(
                activeScenario = scenario,
                isPaired = true,
                demoMode = true,
                hostUrl = CompanionUiState.DEFAULT_SIMULATED_HOST,
                activeChannel = if (online) ActiveChannel.TAILSCALE else ActiveChannel.LAST_READING,
                connectionOnline = online,
                snapshot = parsed,
                connectionIssue = null,
                schemaWarning = null,
                pairingError = null,
                bluetoothError = null,
                hasTailscaleToken = true,
                hasBluetoothToken = false,
                hasLanToken = false,
                transientNotice = null,
                favorites = favorites,
                now = now,
            )
        }
        persistConfig()
        if (parsed != null) {
            val commit =
                sqliteStore.evaluateAndCommitSnapshot(
                    host = CompanionUiState.DEFAULT_SIMULATED_HOST,
                    incomingSnapshot = parsed,
                    now = now,
                    connectionOnline = online,
                    ttl = parsed.effectiveTtl(_state.value.ttl),
                    notificationsPermissionGranted = _state.value.alertPrefs.notificationsPermissionGranted,
                )
            _state.update { it.copy(alertHistory = commit.alertHistory) }
            scope.launch { updateWidgets() }
        }
    }

    override fun pairWithHost(
        rawUrl: String,
        rawCode: String,
        onSuccess: () -> Unit,
    ): Boolean {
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

        launchPairing(
            channel = ActiveChannel.TAILSCALE,
            performPair = {
                when (val result = api.pair(validatedUrl, trimmedCode)) {
                    is PairResult.Success -> PairOutcome.Success(token = result.token, hostId = result.hostId)
                    is PairResult.Failed -> PairOutcome.Failed(result.message)
                }
            },
            setError = { state, error -> state.copy(pairingError = error) },
            isHostConflict = { prev, hostId ->
                prev.isPaired &&
                    !prev.demoMode &&
                    prev.hostId.isNotBlank() &&
                    hostId.isNotBlank() &&
                    prev.hostId != hostId
            },
            hostConflictMessage = "Este endereço pertence a outro notebook. Desconecte o PC atual antes de trocar.",
            saveToken = vault::saveToken,
            keystoreErrorMessage = "Não foi possível proteger a credencial no Android Keystore. Tente parear novamente.",
            applyPairedState = { state, result ->
                state.copy(
                    hostUrl = validatedUrl,
                    hostId = result.hostId.ifBlank { state.hostId },
                    transientNotice = "Conectado ao OpenUsage Windows.",
                )
            },
            onSuccess = onSuccess,
        )
        return false
    }

    override fun scanBluetoothHosts() {
        val ble =
            bluetoothClient ?: run {
                _state.update { it.copy(bluetoothError = "Bluetooth indisponível neste aparelho.") }
                return
            }
        launchSessionJob(
            onBeforeStart = {
                _state.update { it.copy(isScanningBluetooth = true, bluetoothError = null) }
            },
        ) { epoch ->
            val result = ble.scanHosts()
            synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@synchronized
                result.fold(
                    onSuccess = { hosts ->
                        _state.update {
                            it.copy(
                                isScanningBluetooth = false,
                                discoveredBluetoothHosts = hosts,
                                bluetoothError =
                                    if (hosts.isEmpty()) {
                                        "Nenhum notebook com OpenUsage Bluetooth ativo encontrado."
                                    } else {
                                        null
                                    },
                            )
                        }
                    },
                    onFailure = { error ->
                        if (error is CancellationException) throw error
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
    }

    override fun pairWithBluetooth(
        deviceAddress: String,
        hostLabel: String,
        rawCode: String,
        onSuccess: () -> Unit,
    ) {
        val ble =
            bluetoothClient ?: run {
                _state.update { it.copy(bluetoothError = "Bluetooth indisponível neste aparelho.") }
                return
            }
        if (deviceAddress.isBlank()) {
            _state.update { it.copy(bluetoothError = "Selecione o notebook encontrado por Bluetooth.") }
            return
        }
        launchPairing(
            channel = ActiveChannel.BLUETOOTH,
            performPair = {
                when (val result = ble.pair(deviceAddress, rawCode)) {
                    is BluetoothPairResult.Success -> PairOutcome.Success(token = result.token, hostId = result.hostId)
                    is BluetoothPairResult.Failed -> PairOutcome.Failed(result.message)
                }
            },
            setError = { state, error -> state.copy(bluetoothError = error) },
            isHostConflict = { prev, hostId ->
                prev.isPaired && !prev.demoMode && prev.hostId.isNotBlank() && prev.hostId != hostId
            },
            hostConflictMessage = "Identidade diferente do PC já pareado. Desconecte antes de trocar de notebook.",
            saveToken = vault::saveBluetoothToken,
            keystoreErrorMessage = "Não foi possível proteger a credencial Bluetooth no Android Keystore. Tente parear novamente.",
            applyPairedState = { state, result ->
                state.copy(
                    hostId = result.hostId,
                    bluetoothDeviceAddress = deviceAddress,
                    bluetoothHostLabel = hostLabel.ifBlank { "Notebook Windows" },
                    transientNotice = "Bluetooth pareado (${result.hostId}).",
                )
            },
            onSuccess = onSuccess,
        )
    }

    private sealed interface PairOutcome {
        data class Success(
            val token: String,
            val hostId: String,
        ) : PairOutcome

        data class Failed(
            val message: String,
        ) : PairOutcome
    }

    private fun launchPairing(
        channel: ActiveChannel,
        performPair: suspend () -> PairOutcome,
        setError: (CompanionUiState, String?) -> CompanionUiState,
        isHostConflict: (prev: CompanionUiState, hostId: String) -> Boolean,
        hostConflictMessage: String,
        saveToken: (String) -> Unit,
        keystoreErrorMessage: String,
        applyPairedState: (CompanionUiState, PairOutcome.Success) -> CompanionUiState,
        onSuccess: () -> Unit,
    ) {
        launchSessionJob(
            canStart = { pairingInFlight.compareAndSet(false, true) },
            onBeforeStart = {
                _state.update { setError(it.copy(isPairing = true), null) }
            },
        ) { epoch ->
            var committed = false
            try {
                when (val result = performPair()) {
                    is PairOutcome.Success -> {
                        committed =
                            synchronized(sessionLock) {
                                if (!isSessionCurrent(epoch) || !isActive) return@synchronized false
                                val prev = _state.value
                                if (isHostConflict(prev, result.hostId)) {
                                    _state.update { setError(it, hostConflictMessage) }
                                    return@synchronized false
                                }
                                try {
                                    saveToken(result.token)
                                } catch (e: CancellationException) {
                                    throw e
                                } catch (_: Exception) {
                                    _state.update { setError(it, keystoreErrorMessage) }
                                    return@synchronized false
                                }
                                val credentials = snapshotFetcher.inspectCredentials()
                                _state.update { current ->
                                    setError(
                                        applyPairedState(current, result).copy(
                                            isPaired = true,
                                            demoMode = false,
                                            activeChannel = channel,
                                            connectionOnline = true,
                                            connectionIssue = null,
                                            schemaWarning = null,
                                            hasTailscaleToken = credentials.hasTailscaleToken,
                                            hasBluetoothToken = credentials.hasBluetoothToken,
                                            hasLanToken = credentials.hasLanToken,
                                        ),
                                        null,
                                    )
                                }
                                persistConfig()
                                sqliteStore.saveLastReachableChannel(channel)
                                scheduleWork()
                                true
                            }
                    }

                    is PairOutcome.Failed -> {
                        synchronized(sessionLock) {
                            if (!isSessionCurrent(epoch) || !isActive) return@synchronized
                            _state.update { setError(it, result.message) }
                        }
                    }
                }
            } finally {
                synchronized(sessionLock) {
                    if (isSessionCurrent(epoch)) {
                        pairingInFlight.set(false)
                        _state.update { it.copy(isPairing = false) }
                    }
                }
            }
            if (!committed) return@launchSessionJob
            withContext(mainDispatcher) {
                val shouldNotifySuccess =
                    synchronized(sessionLock) {
                        isSessionCurrent(epoch) && isActive
                    }
                if (shouldNotifySuccess) {
                    onSuccess()
                }
            }
            refreshNowInternal(expectedEpoch = epoch)
        }
    }

    override fun setTransportMode(mode: TransportMode) {
        _state.update { it.copy(transportMode = mode) }
        persistConfig()
        val current = _state.value
        if (current.isPaired && !current.demoMode) {
            launchSessionJob { epoch -> refreshNowInternal(expectedEpoch = epoch) }
        }
    }

    override fun clearBluetoothPairing() {
        vault.clearBluetoothToken()
        val credentials = snapshotFetcher.inspectCredentials()
        _state.update { prev ->
            val stillHasTailscale = prev.hostUrl.isNotBlank() && credentials.hasTailscaleToken
            val updatedMode =
                when (prev.transportMode) {
                    TransportMode.BLUETOOTH -> TransportMode.AUTO
                    TransportMode.WIFI -> if (prev.hostId.isNotBlank() && credentials.hasLanToken) prev.transportMode else TransportMode.AUTO
                    else -> prev.transportMode
                }
            prev.copy(
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                bluetoothError = null,
                isPaired = stillHasTailscale,
                transportMode = updatedMode,
                hasTailscaleToken = credentials.hasTailscaleToken,
                hasBluetoothToken = credentials.hasBluetoothToken,
                hasLanToken = credentials.hasLanToken,
                connectionIssue =
                    if (prev.connectionIssue is ConnectionIssue.Revoked &&
                        prev.connectionIssue.channel == ActiveChannel.BLUETOOTH
                    ) {
                        null
                    } else {
                        prev.connectionIssue
                    },
                activeChannel =
                    if (prev.activeChannel == ActiveChannel.BLUETOOTH) {
                        ActiveChannel.LAST_READING
                    } else {
                        prev.activeChannel
                    },
                connectionOnline = if (prev.activeChannel == ActiveChannel.BLUETOOTH) false else prev.connectionOnline,
                transientNotice = "Pareamento Bluetooth removido.",
            )
        }
        persistConfig()
        val updatedState = _state.value
        if (!updatedState.isPaired || sqliteStore.loadLastReachableChannel() == ActiveChannel.BLUETOOTH) {
            sqliteStore.saveLastReachableChannel(null)
        }
    }

    override fun disconnectAndClearLocalData() {
        val jobsToCancel: List<Job>
        synchronized(sessionLock) {
            sessionEpoch += 1
            refreshInFlight.set(false)
            pairingInFlight.set(false)
            jobsToCancel = activeSessionJobs.toList()
            activeSessionJobs.clear()
            cancelWork()
            vault.clear()
            sqliteStore.wipeAll()
            _state.update {
                it.copy(
                    isPaired = false,
                    demoMode = false,
                    isRefreshing = false,
                    isPairing = false,
                    isScanningBluetooth = false,
                    hostUrl = "",
                    hostId = "",
                    bluetoothDeviceAddress = "",
                    bluetoothHostLabel = "",
                    transportMode = TransportMode.AUTO,
                    activeChannel = ActiveChannel.LAST_READING,
                    connectionOnline = false,
                    snapshot = null,
                    connectionIssue = null,
                    schemaWarning = null,
                    pairingError = null,
                    bluetoothError = null,
                    hasTailscaleToken = false,
                    hasBluetoothToken = false,
                    hasLanToken = false,
                    discoveredBluetoothHosts = emptyList(),
                    alertHistory = emptyList(),
                    favorites = emptyList(),
                    transientNotice = "Credencial, cache e favoritos removidos.",
                )
            }
        }
        jobsToCancel.forEach { it.cancel() }
        scope.launch { updateWidgets() }
    }

    override fun retryConnection() {
        val current = _state.value
        if (current.demoMode) {
            selectScenario(SimulationScenario.VALID)
            return
        }
        if (!current.isPaired) return
        launchSessionJob { epoch -> refreshNowInternal(expectedEpoch = epoch) }
    }

    override fun refreshOnForeground() {
        val current = _state.value
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        if (current.alertPrefs.notificationsPermissionGranted != hasPerm && !current.demoMode) {
            _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = hasPerm)) }
        }
        if (!current.isPaired || current.demoMode) return
        launchSessionJob { epoch -> refreshNowInternal(expectedEpoch = epoch) }
    }

    internal suspend fun refreshNowForTest() = refreshNowInternal()

    private fun isSessionCurrent(epoch: Long): Boolean = !closed.get() && sessionEpoch == epoch

    private fun launchSessionJob(
        canStart: () -> Boolean = { true },
        onBeforeStart: () -> Unit = {},
        block: suspend CoroutineScope.(Long) -> Unit,
    ): Job? {
        val epoch: Long
        val job: Job
        synchronized(sessionLock) {
            if (closed.get() || !canStart()) return null
            epoch = sessionEpoch
            onBeforeStart()
            job =
                scope.launch(start = CoroutineStart.LAZY) {
                    block(epoch)
                }
            activeSessionJobs.add(job)
        }
        job.invokeOnCompletion {
            synchronized(sessionLock) {
                activeSessionJobs.remove(job)
            }
        }
        job.start()
        return job
    }

    private suspend fun refreshNowInternal(expectedEpoch: Long? = null) {
        val coroutineContext = currentCoroutineContext()
        val epoch: Long
        val current: CompanionUiState
        val preferredChannel: ActiveChannel?
        synchronized(sessionLock) {
            if (closed.get() || !coroutineContext.isActive) return
            epoch = expectedEpoch ?: sessionEpoch
            if (epoch != sessionEpoch) return
            current = _state.value
            if (!current.isPaired || current.demoMode) return
            if (!refreshInFlight.compareAndSet(false, true)) return
            preferredChannel = sqliteStore.loadLastReachableChannel()
            _state.update {
                it.copy(
                    isRefreshing = true,
                    connectionIssue = null,
                    schemaWarning = null,
                )
            }
        }
        try {
            val now = clock()
            val outcome =
                snapshotFetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = current.hostUrl,
                        hostId = current.hostId,
                        bluetoothDeviceAddress = current.bluetoothDeviceAddress,
                        transportMode = current.transportMode,
                        allowBluetooth = true,
                        preferredChannel = preferredChannel,
                    ),
                )

            var shouldUpdateWidgets = false
            synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !coroutineContext.isActive) return
                when (outcome) {
                    is SnapshotFetchOutcome.Success -> {
                        _state.update {
                            it.copy(
                                hasTailscaleToken = outcome.credentials.hasTailscaleToken,
                                hasBluetoothToken = outcome.credentials.hasBluetoothToken,
                                hasLanToken = outcome.credentials.hasLanToken,
                            )
                        }
                        applyRemoteSnapshot(outcome.rawJson, outcome.channel, now)
                    }

                    is SnapshotFetchOutcome.Failure -> {
                        sqliteStore.saveSyncHealth(
                            online = false,
                            syncedAt = now,
                            issue = outcome.issue,
                        )
                        _state.update {
                            it.copy(
                                now = now,
                                connectionOnline = false,
                                activeChannel = ActiveChannel.LAST_READING,
                                connectionIssue = outcome.issue,
                                schemaWarning = null,
                                bluetoothError = outcome.bluetoothError,
                                hasTailscaleToken = outcome.credentials.hasTailscaleToken,
                                hasBluetoothToken = outcome.credentials.hasBluetoothToken,
                                hasLanToken = outcome.credentials.hasLanToken,
                                transientNotice = outcome.notice ?: it.transientNotice,
                            )
                        }
                    }
                }
                shouldUpdateWidgets = true
            }
            if (shouldUpdateWidgets && isSessionCurrent(epoch) && coroutineContext.isActive) {
                updateWidgets()
            }
        } finally {
            synchronized(sessionLock) {
                if (isSessionCurrent(epoch)) {
                    refreshInFlight.set(false)
                    _state.update { it.copy(isRefreshing = false) }
                }
            }
        }
    }

    private fun applyRemoteSnapshot(
        rawJson: String,
        channel: ActiveChannel,
        now: Instant,
    ) {
        when (val parsed = SnapshotParser.parse(rawJson)) {
            is SnapshotParseResult.Success -> {
                val prev = _state.value
                val commit =
                    sqliteStore.evaluateAndCommitSnapshot(
                        host = prev.canonicalHostKey,
                        incomingSnapshot = parsed.snapshot,
                        now = now,
                        connectionOnline = true,
                        ttl = parsed.snapshot.effectiveTtl(prev.ttl),
                        notificationsPermissionGranted = prev.alertPrefs.notificationsPermissionGranted,
                    )
                sqliteStore.saveLastReachableChannel(channel)
                notifyAlerts(commit.newAlerts)
                _state.update { current ->
                    current.copy(
                        snapshot = commit.mergedSnapshot,
                        now = now,
                        activeChannel = channel,
                        connectionOnline = true,
                        connectionIssue = null,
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

    override fun updateResetNotifications(enabled: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(enableResetNotifications = enabled)) }
        persistConfig()
    }

    override fun updateAlertWindow(
        window: AlertWindow,
        enabled: Boolean,
    ) {
        _state.update { prev ->
            val updated =
                when (window) {
                    AlertWindow.FIVE_HOURS -> prev.alertPrefs.copy(enable5hWindow = enabled)
                    AlertWindow.WEEKLY -> prev.alertPrefs.copy(enableWeeklyWindow = enabled)
                }
            prev.copy(alertPrefs = updated)
        }
        persistConfig()
    }

    override fun updateAlertBand(
        band: AlertBand,
        enabled: Boolean,
    ) {
        _state.update { prev ->
            val updatedBands =
                if (enabled) {
                    prev.alertPrefs.enabledRemainingBands + band
                } else {
                    prev.alertPrefs.enabledRemainingBands - band
                }
            prev.copy(alertPrefs = prev.alertPrefs.copy(enabledRemainingBands = updatedBands))
        }
        persistConfig()
    }

    override fun updateNotificationPermission(granted: Boolean) {
        _state.update { current ->
            val effectiveGranted =
                when {
                    current.demoMode -> granted
                    granted -> true
                    else -> CompanionNotificationHelper.hasPermission(appContext)
                }
            current.copy(
                alertPrefs =
                    current.alertPrefs.copy(
                        notificationsPermissionGranted = effectiveGranted,
                    ),
            )
        }
    }

    override fun addOrReplaceFavorite(
        candidate: FavoriteMetricRef,
        replaceIndex: Int?,
    ) {
        _state.update { current ->
            if (current.favorites.contains(candidate)) return@update current
            val updated =
                when {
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

    override fun moveFavorite(
        fromIndex: Int,
        toIndex: Int,
    ) {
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
        val jobsToCancel: List<Job>
        synchronized(sessionLock) {
            sessionEpoch += 1
            refreshInFlight.set(false)
            pairingInFlight.set(false)
            jobsToCancel = activeSessionJobs.toList()
            activeSessionJobs.clear()
        }
        runCatching { snapshotFetcher.close() }
        jobsToCancel.forEach { it.cancel() }
        scope.cancel()
        synchronized(sessionLock) {
            sqliteStore.close()
        }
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
            enableResetNotifications = current.alertPrefs.enableResetNotifications,
            favorites = current.favorites,
        )
    }

    companion object {
        fun fromContext(context: Context): LiveCompanionRepository {
            val app = context.applicationContext
            val sqliteStore = CompanionSqliteStore(app)
            return LiveCompanionRepository(
                appContext = app,
                sqliteStore = sqliteStore,
                vault = KeystoreSecretVault(app),
                api = CompanionApiClient(),
                bluetoothClient = BluetoothCompanionClient(AndroidBleGattTransport(app)),
                lanClient =
                    LanCompanionClient(
                        loadCachedAddress = sqliteStore::loadLastLanHostAddress,
                        saveCachedAddress = sqliteStore::saveLastLanHostAddress,
                    ),
                fixtureReader = { path ->
                    app.assets
                        .open(path)
                        .bufferedReader(Charsets.UTF_8)
                        .use { it.readText() }
                },
                isWifiConnected = { isWifiTransportActive(app) },
            )
        }
    }
}
