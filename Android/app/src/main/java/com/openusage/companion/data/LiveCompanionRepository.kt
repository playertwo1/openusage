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
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.flow.updateAndGet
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

    private data class PersistedConfigPayload(
        val isPaired: Boolean,
        val demoMode: Boolean,
        val hostUrl: String,
        val hostId: String,
        val bluetoothDeviceAddress: String,
        val bluetoothHostLabel: String,
        val transportMode: TransportMode,
        val alertsEnabled: Boolean,
        val enable5hWindow: Boolean,
        val enableWeeklyWindow: Boolean,
        val enabledRemainingBands: Set<AlertBand>,
        val favorites: List<FavoriteMetricRef>,
    )

    private sealed interface PersistenceCommand {
        val ack: CompletableDeferred<Unit>?

        data class SaveConfig(
            val payload: PersistedConfigPayload,
            val updateWidgetsAfter: Boolean = false,
            val lastReachableChannel: ActiveChannel? = null,
            override val ack: CompletableDeferred<Unit>? = null,
        ) : PersistenceCommand

        data class ApplyAndSaveConfig(
            val transform: (CompanionUiState) -> CompanionUiState,
            val updateWidgetsAfter: Boolean = false,
            override val ack: CompletableDeferred<Unit>? = null,
        ) : PersistenceCommand

        data class SelectScenario(
            val scenario: SimulationScenario,
            override val ack: CompletableDeferred<Unit>? = null,
        ) : PersistenceCommand

        data class ClearBluetoothPairing(
            override val ack: CompletableDeferred<Unit>? = null,
        ) : PersistenceCommand

        data class DisconnectAndWipe(
            val expectedEpoch: Long,
            override val ack: CompletableDeferred<Unit>? = null,
        ) : PersistenceCommand

        data class Fence(
            override val ack: CompletableDeferred<Unit>,
        ) : PersistenceCommand
    }

    private val scope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val closed = AtomicBoolean(false)
    private val stateLock = Any()
    private val storeAccessLock = Any()
    private val sessionLock = Any()
    @Volatile
    private var sessionEpoch = 0L
    private val activeSessionJobs = mutableSetOf<Job>()
    private var hydrated = false
    private var notificationPermissionOverride: Boolean? = null
    private val hydrationComplete = CompletableDeferred<Unit>()
    private val persistenceChannel = Channel<PersistenceCommand>(Channel.UNLIMITED)
    private val refreshInFlight = AtomicBoolean(false)
    private val pairingInFlight = AtomicBoolean(false)
    private val snapshotFetcher = CompanionSnapshotFetcher(
        vault = vault,
        api = api,
        lanClient = lanClient,
        bluetoothClient = bluetoothClient,
        isWifiConnected = isWifiConnected,
    )
    private val _state: MutableStateFlow<CompanionUiState> = MutableStateFlow(
        CompanionUiState(
            now = clock(),
            zoneId = ZoneId.systemDefault(),
        ),
    )
    override val state: StateFlow<CompanionUiState> = _state.asStateFlow()

    init {
        scope.launch {
            hydrateAndProcessPersistenceQueue()
        }
    }

    private suspend fun hydrateAndProcessPersistenceQueue() {
        try {
            hydrateFromStorage()
        } finally {
            if (!hydrationComplete.isCompleted) {
                hydrationComplete.complete(Unit)
            }
        }
        for (command in persistenceChannel) {
            if (closed.get()) {
                command.ack?.complete(Unit)
                break
            }
            try {
                when (command) {
                    is PersistenceCommand.SaveConfig -> {
                        saveConfigDirect(command.payload)
                        command.lastReachableChannel?.let { channel ->
                            withOpenStore { sqliteStore.saveLastReachableChannel(channel) }
                        }
                        if (command.updateWidgetsAfter && !closed.get()) {
                            scope.launch { updateWidgets() }
                        }
                    }

                    is PersistenceCommand.ApplyAndSaveConfig -> {
                        val updated = synchronized(stateLock) {
                            _state.updateAndGet(command.transform)
                        }
                        saveConfigDirect(updated.toConfigPayload())
                        if (command.updateWidgetsAfter && !closed.get()) {
                            scope.launch { updateWidgets() }
                        }
                    }

                    is PersistenceCommand.SelectScenario -> {
                        executeSelectScenario(command.scenario)
                    }

                    is PersistenceCommand.ClearBluetoothPairing -> {
                        executeClearBluetoothPairing()
                    }

                    is PersistenceCommand.DisconnectAndWipe -> {
                        executeDisconnectAndWipe(command.expectedEpoch)
                    }

                    is PersistenceCommand.Fence -> Unit
                }
            } finally {
                command.ack?.complete(Unit)
            }
        }
    }

    private fun hydrateFromStorage() {
        val persisted = withOpenStore { sqliteStore.load(includeWindowStates = false) } ?: return
        val parsedSnapshot = persisted.lastSnapshotJson
            ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
            ?.snapshot
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        val credentials = snapshotFetcher.inspectCredentials()
        synchronized(stateLock) {
            val effectivePerm = notificationPermissionOverride ?: hasPerm
            _state.update { current ->
                current.copy(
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
                    alertPrefs = AlertPreferences(
                        alertsEnabled = persisted.alertsEnabled,
                        enable5hWindow = persisted.enable5hWindow,
                        enableWeeklyWindow = persisted.enableWeeklyWindow,
                        enabledRemainingBands = persisted.enabledRemainingBands,
                        notificationsPermissionGranted = effectivePerm,
                    ),
                    alertHistory = persisted.alertHistory,
                    favorites = persisted.favorites,
                    now = clock(),
                    zoneId = ZoneId.systemDefault(),
                )
            }
            hydrated = true
        }
        if (persisted.demoMode && !closed.get()) {
            executeSelectScenario(SimulationScenario.VALID)
        }
        hydrationComplete.complete(Unit)
    }

    override fun selectScenario(scenario: SimulationScenario) {
        val online = scenario != SimulationScenario.OFFLINE_STALE
        val now = when (scenario) {
            SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
            SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
            SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
        }
        synchronized(stateLock) {
            _state.update { prev ->
                prev.copy(
                    activeScenario = scenario,
                    isPaired = true,
                    demoMode = true,
                    hostUrl = CompanionUiState.DEFAULT_SIMULATED_HOST,
                    activeChannel = if (online) ActiveChannel.TAILSCALE else ActiveChannel.LAST_READING,
                    connectionOnline = online,
                    connectionIssue = null,
                    schemaWarning = null,
                    pairingError = null,
                    bluetoothError = null,
                    hasTailscaleToken = true,
                    hasBluetoothToken = false,
                    hasLanToken = false,
                    transientNotice = null,
                    favorites = prev.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES },
                    now = now,
                )
            }
        }
        enqueuePersistence(PersistenceCommand.SelectScenario(scenario))
    }

    private fun executeSelectScenario(scenario: SimulationScenario) {
        if (closed.get()) return
        val raw = fixtureReader(scenario.assetPath)
        val now = when (scenario) {
            SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
            SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
            SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
        }
        val online = scenario != SimulationScenario.OFFLINE_STALE
        val parsed = (SnapshotParser.parse(raw) as? SnapshotParseResult.Success)?.snapshot
        if (scenario == SimulationScenario.VALID) {
            withOpenStore { sqliteStore.clearWindowStatesForHost(CompanionUiState.DEFAULT_SIMULATED_HOST) }
        }

        val favorites = _state.value.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES }

        val updated = synchronized(stateLock) {
            _state.updateAndGet { prev ->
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
        }
        saveConfigDirect(updated.toConfigPayload())
        if (parsed != null) {
            val commit = withOpenStore {
                sqliteStore.evaluateAndCommitSnapshot(
                    host = CompanionUiState.DEFAULT_SIMULATED_HOST,
                    snapshotJson = raw,
                    incomingSnapshot = parsed,
                    now = now,
                    connectionOnline = online,
                    ttl = updated.ttl,
                    notificationsPermissionGranted = updated.alertPrefs.notificationsPermissionGranted,
                )
            } ?: return
            _state.update { it.copy(alertHistory = commit.alertHistory) }
            if (!closed.get()) {
                scope.launch { updateWidgets() }
            }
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

        launchSessionJob(
            canStart = { pairingInFlight.compareAndSet(false, true) },
            onBeforeStart = {
                _state.update { it.copy(isPairing = true, pairingError = null) }
            },
        ) { epoch ->
            var committed = false
            val persistAck = CompletableDeferred<Unit>()
            try {
                hydrationComplete.await()
                flushPersistenceQueue()
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                when (val result = api.pair(validatedUrl, trimmedCode)) {
                    is PairResult.Success -> {
                        committed = synchronized(sessionLock) {
                            if (!isSessionCurrent(epoch) || !isActive) return@synchronized false
                            val prev = _state.value
                            if (prev.isPaired && !prev.demoMode && prev.hostId.isNotBlank() &&
                                result.hostId.isNotBlank() && prev.hostId != result.hostId
                            ) {
                                _state.update {
                                    it.copy(
                                        pairingError = "Este endereço pertence a outro notebook. Desconecte o PC atual antes de trocar.",
                                    )
                                }
                                return@synchronized false
                            }
                            try {
                                vault.saveToken(result.token)
                            } catch (e: Exception) {
                                if (e is CancellationException) throw e
                                _state.update {
                                    it.copy(
                                        pairingError = "Não foi possível proteger a credencial no Android Keystore. Tente parear novamente.",
                                    )
                                }
                                return@synchronized false
                            }
                            val credentials = snapshotFetcher.inspectCredentials()
                            val updated = synchronized(stateLock) {
                                _state.updateAndGet {
                                    it.copy(
                                        isPaired = true,
                                        demoMode = false,
                                        hostUrl = validatedUrl,
                                        hostId = result.hostId.ifBlank { it.hostId },
                                        activeChannel = ActiveChannel.TAILSCALE,
                                        connectionOnline = true,
                                        connectionIssue = null,
                                        pairingError = null,
                                        schemaWarning = null,
                                        hasTailscaleToken = credentials.hasTailscaleToken,
                                        hasBluetoothToken = credentials.hasBluetoothToken,
                                        hasLanToken = credentials.hasLanToken,
                                        transientNotice = "Conectado ao OpenUsage Windows.",
                                    )
                                }
                            }
                            enqueuePersistence(
                                PersistenceCommand.SaveConfig(
                                    payload = updated.toConfigPayload(),
                                    lastReachableChannel = ActiveChannel.TAILSCALE,
                                    ack = persistAck,
                                ),
                            )
                            scheduleWork()
                            true
                        }
                    }

                    is PairResult.Failed -> {
                        synchronized(sessionLock) {
                            if (!isSessionCurrent(epoch) || !isActive) return@synchronized
                            _state.update { it.copy(pairingError = result.message) }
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
            persistAck.await()
            withContext(mainDispatcher) {
                val shouldNotifySuccess = synchronized(sessionLock) {
                    isSessionCurrent(epoch) && isActive
                }
                if (shouldNotifySuccess) {
                    onSuccess()
                }
            }
            refreshNowInternal(expectedEpoch = epoch)
        }
        return false
    }

    override fun scanBluetoothHosts() {
        val ble = bluetoothClient ?: run {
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
                                bluetoothError = if (hosts.isEmpty()) {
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
        val ble = bluetoothClient ?: run {
            _state.update { it.copy(bluetoothError = "Bluetooth indisponível neste aparelho.") }
            return
        }
        if (deviceAddress.isBlank()) {
            _state.update { it.copy(bluetoothError = "Selecione o notebook encontrado por Bluetooth.") }
            return
        }
        launchSessionJob(
            canStart = { pairingInFlight.compareAndSet(false, true) },
            onBeforeStart = {
                _state.update { it.copy(isPairing = true, bluetoothError = null) }
            },
        ) { epoch ->
            var committed = false
            val persistAck = CompletableDeferred<Unit>()
            try {
                hydrationComplete.await()
                flushPersistenceQueue()
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                when (val result = ble.pair(deviceAddress, rawCode)) {
                    is BluetoothPairResult.Success -> {
                        committed = synchronized(sessionLock) {
                            if (!isSessionCurrent(epoch) || !isActive) return@synchronized false
                            val prev = _state.value
                            if (prev.isPaired && !prev.demoMode && prev.hostId.isNotBlank() && prev.hostId != result.hostId) {
                                _state.update {
                                    it.copy(
                                        bluetoothError = "Identidade diferente do PC já pareado. Desconecte antes de trocar de notebook.",
                                    )
                                }
                                return@synchronized false
                            }
                            try {
                                vault.saveBluetoothToken(result.token)
                            } catch (e: Exception) {
                                if (e is CancellationException) throw e
                                _state.update {
                                    it.copy(
                                        bluetoothError = "Não foi possível proteger a credencial Bluetooth no Android Keystore. Tente parear novamente.",
                                    )
                                }
                                return@synchronized false
                            }
                            val credentials = snapshotFetcher.inspectCredentials()
                            val updated = synchronized(stateLock) {
                                _state.updateAndGet {
                                    it.copy(
                                        isPaired = true,
                                        demoMode = false,
                                        hostId = result.hostId,
                                        bluetoothDeviceAddress = deviceAddress,
                                        bluetoothHostLabel = hostLabel.ifBlank { "Notebook Windows" },
                                        activeChannel = ActiveChannel.BLUETOOTH,
                                        connectionOnline = true,
                                        connectionIssue = null,
                                        bluetoothError = null,
                                        schemaWarning = null,
                                        hasTailscaleToken = credentials.hasTailscaleToken,
                                        hasBluetoothToken = credentials.hasBluetoothToken,
                                        hasLanToken = credentials.hasLanToken,
                                        transientNotice = "Bluetooth pareado (${result.hostId}).",
                                    )
                                }
                            }
                            enqueuePersistence(
                                PersistenceCommand.SaveConfig(
                                    payload = updated.toConfigPayload(),
                                    lastReachableChannel = ActiveChannel.BLUETOOTH,
                                    ack = persistAck,
                                ),
                            )
                            scheduleWork()
                            true
                        }
                    }

                    is BluetoothPairResult.Failed -> {
                        synchronized(sessionLock) {
                            if (!isSessionCurrent(epoch) || !isActive) return@synchronized
                            _state.update { it.copy(bluetoothError = result.message) }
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
            persistAck.await()
            withContext(mainDispatcher) {
                val shouldNotifySuccess = synchronized(sessionLock) {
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
        mutateConfigAndPersist { it.copy(transportMode = mode) }
        launchSessionJob { epoch ->
            hydrationComplete.await()
            val current = _state.value
            if (current.isPaired && !current.demoMode) {
                refreshNowInternal(expectedEpoch = epoch)
            }
        }
    }

    override fun clearBluetoothPairing() {
        synchronized(stateLock) {
            _state.update { prev ->
                val hasTailscale = prev.hasTailscaleToken == true
                applyClearBluetoothState(
                    prev = prev,
                    hasTailscaleToken = hasTailscale,
                    hasBluetoothToken = false,
                    hasLanToken = hasTailscale,
                )
            }
        }
        enqueuePersistence(PersistenceCommand.ClearBluetoothPairing())
    }

    private fun executeClearBluetoothPairing() {
        if (closed.get()) return
        vault.clearBluetoothToken()
        val credentials = snapshotFetcher.inspectCredentials()
        val updated = synchronized(stateLock) {
            _state.updateAndGet { prev ->
                applyClearBluetoothState(
                    prev = prev,
                    hasTailscaleToken = credentials.hasTailscaleToken,
                    hasBluetoothToken = credentials.hasBluetoothToken,
                    hasLanToken = credentials.hasLanToken,
                )
            }
        }
        saveConfigDirect(updated.toConfigPayload())
        withOpenStore {
            if (!updated.isPaired || sqliteStore.loadLastReachableChannel() == ActiveChannel.BLUETOOTH) {
                sqliteStore.saveLastReachableChannel(null)
            }
        }
    }

    private fun applyClearBluetoothState(
        prev: CompanionUiState,
        hasTailscaleToken: Boolean,
        hasBluetoothToken: Boolean,
        hasLanToken: Boolean,
    ): CompanionUiState {
        val stillHasTailscale = prev.hostUrl.isNotBlank() && hasTailscaleToken
        val updatedMode = when (prev.transportMode) {
            TransportMode.BLUETOOTH -> TransportMode.AUTO
            TransportMode.WIFI -> if (prev.hostId.isNotBlank() && hasLanToken) prev.transportMode else TransportMode.AUTO
            else -> prev.transportMode
        }
        return prev.copy(
            bluetoothDeviceAddress = "",
            bluetoothHostLabel = "",
            bluetoothError = null,
            isPaired = stillHasTailscale,
            transportMode = updatedMode,
            hasTailscaleToken = hasTailscaleToken,
            hasBluetoothToken = hasBluetoothToken,
            hasLanToken = hasLanToken,
            connectionIssue = if (prev.connectionIssue is ConnectionIssue.Revoked &&
                prev.connectionIssue.channel == ActiveChannel.BLUETOOTH
            ) {
                null
            } else {
                prev.connectionIssue
            },
            activeChannel = if (prev.activeChannel == ActiveChannel.BLUETOOTH) {
                ActiveChannel.LAST_READING
            } else {
                prev.activeChannel
            },
            connectionOnline = if (prev.activeChannel == ActiveChannel.BLUETOOTH) false else prev.connectionOnline,
            transientNotice = "Pareamento Bluetooth removido.",
        )
    }

    override fun disconnectAndClearLocalData() {
        val jobsToCancel: List<Job>
        synchronized(sessionLock) {
            sessionEpoch += 1
            refreshInFlight.set(false)
            pairingInFlight.set(false)
            jobsToCancel = activeSessionJobs.toList()
            activeSessionJobs.clear()
            synchronized(stateLock) {
                _state.update(::resetStateForDisconnect)
            }
            enqueuePersistence(PersistenceCommand.DisconnectAndWipe(expectedEpoch = sessionEpoch))
        }
        jobsToCancel.forEach { it.cancel() }
    }

    private fun executeDisconnectAndWipe(expectedEpoch: Long) {
        if (closed.get()) return
        cancelWork()
        vault.clear()
        withOpenStore { sqliteStore.wipeAll() }
        synchronized(sessionLock) {
            if (!isSessionCurrent(expectedEpoch)) return
            synchronized(stateLock) {
                _state.update(::resetStateForDisconnect)
            }
        }
        if (isSessionCurrent(expectedEpoch)) {
            scope.launch { updateWidgets() }
        }
    }

    private fun resetStateForDisconnect(prev: CompanionUiState): CompanionUiState = prev.copy(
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

    override fun retryConnection() {
        launchSessionJob { epoch ->
            hydrationComplete.await()
            if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
            val current = _state.value
            if (current.demoMode) {
                selectScenario(SimulationScenario.VALID)
                return@launchSessionJob
            }
            if (!current.isPaired) return@launchSessionJob
            refreshNowInternal(expectedEpoch = epoch)
        }
    }

    override fun refreshOnForeground() {
        launchSessionJob { epoch ->
            hydrationComplete.await()
            if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
            val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
            val current = synchronized(stateLock) {
                val cur = _state.value
                if (cur.alertPrefs.notificationsPermissionGranted != hasPerm && !cur.demoMode) {
                    _state.updateAndGet {
                        it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = hasPerm))
                    }
                } else {
                    cur
                }
            }
            if (!current.isPaired || current.demoMode) return@launchSessionJob
            refreshNowInternal(expectedEpoch = epoch)
        }
    }

    internal suspend fun refreshNowForTest() {
        hydrationComplete.await()
        refreshNowInternal()
    }

    internal suspend fun awaitIdleForTest() {
        hydrationComplete.await()
        flushPersistenceQueue()
    }

    private suspend fun flushPersistenceQueue() {
        if (closed.get()) return
        val ack = CompletableDeferred<Unit>()
        val result = persistenceChannel.trySend(PersistenceCommand.Fence(ack))
        if (result.isSuccess) {
            ack.await()
        }
    }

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
            job = scope.launch(start = CoroutineStart.LAZY) {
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
        hydrationComplete.await()
        flushPersistenceQueue()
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
            preferredChannel = withOpenStore { sqliteStore.loadLastReachableChannel() }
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
            val outcome = snapshotFetcher.fetch(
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

    private fun applyRemoteSnapshot(rawJson: String, channel: ActiveChannel, now: Instant) {
        when (val parsed = SnapshotParser.parse(rawJson)) {
            is SnapshotParseResult.Success -> {
                val prev = _state.value
                val commit = withOpenStore {
                    val result = sqliteStore.evaluateAndCommitSnapshot(
                        host = prev.canonicalHostKey,
                        snapshotJson = rawJson,
                        incomingSnapshot = parsed.snapshot,
                        now = now,
                        connectionOnline = true,
                        ttl = prev.ttl,
                        notificationsPermissionGranted = prev.alertPrefs.notificationsPermissionGranted,
                    )
                    sqliteStore.saveLastReachableChannel(channel)
                    result
                } ?: return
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
        mutateConfigAndPersist { it.copy(alertPrefs = it.alertPrefs.copy(alertsEnabled = enabled)) }
    }

    override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {
        mutateConfigAndPersist { prev ->
            val updated = when (window) {
                AlertWindow.FIVE_HOURS -> prev.alertPrefs.copy(enable5hWindow = enabled)
                AlertWindow.WEEKLY -> prev.alertPrefs.copy(enableWeeklyWindow = enabled)
            }
            prev.copy(alertPrefs = updated)
        }
    }

    override fun updateAlertBand(band: AlertBand, enabled: Boolean) {
        mutateConfigAndPersist { prev ->
            val updatedBands = if (enabled) {
                prev.alertPrefs.enabledRemainingBands + band
            } else {
                prev.alertPrefs.enabledRemainingBands - band
            }
            prev.copy(alertPrefs = prev.alertPrefs.copy(enabledRemainingBands = updatedBands))
        }
    }

    override fun updateNotificationPermission(granted: Boolean) {
        synchronized(stateLock) {
            notificationPermissionOverride = granted
            _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = granted)) }
        }
    }

    override fun addOrReplaceFavorite(candidate: FavoriteMetricRef, replaceIndex: Int?) {
        mutateConfigAndPersist(updateWidgetsAfter = true) { current ->
            if (current.favorites.contains(candidate)) return@mutateConfigAndPersist current
            val updated = when {
                current.favorites.size < CompanionUiState.MAX_FAVORITES -> current.favorites + candidate
                replaceIndex != null && replaceIndex in current.favorites.indices ->
                    current.favorites.toMutableList().also { list -> list[replaceIndex] = candidate }
                else -> current.favorites
            }
            current.copy(favorites = updated)
        }
    }

    override fun removeFavorite(target: FavoriteMetricRef) {
        mutateConfigAndPersist(updateWidgetsAfter = true) { current ->
            current.copy(favorites = current.favorites.filterNot { it == target })
        }
    }

    override fun moveFavorite(fromIndex: Int, toIndex: Int) {
        mutateConfigAndPersist(updateWidgetsAfter = true) { current ->
            if (fromIndex !in current.favorites.indices || toIndex !in current.favorites.indices) {
                return@mutateConfigAndPersist current
            }
            val list = current.favorites.toMutableList()
            val item = list.removeAt(fromIndex)
            list.add(toIndex, item)
            current.copy(favorites = list)
        }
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
        jobsToCancel.forEach { it.cancel() }
        persistenceChannel.close()
        hydrationComplete.cancel()
        scope.cancel()
        synchronized(storeAccessLock) {
            sqliteStore.close()
        }
    }

    private inline fun <T> withOpenStore(block: () -> T): T? = synchronized(storeAccessLock) {
        if (closed.get()) return null
        block()
    }

    private fun enqueuePersistence(command: PersistenceCommand) {
        if (closed.get()) {
            command.ack?.complete(Unit)
            return
        }
        val result = persistenceChannel.trySend(command)
        if (!result.isSuccess) {
            command.ack?.complete(Unit)
        }
    }

    private fun mutateConfigAndPersist(
        updateWidgetsAfter: Boolean = false,
        transform: (CompanionUiState) -> CompanionUiState,
    ) {
        val command = synchronized(stateLock) {
            val updated = _state.updateAndGet(transform)
            if (hydrated) {
                PersistenceCommand.SaveConfig(
                    payload = updated.toConfigPayload(),
                    updateWidgetsAfter = updateWidgetsAfter,
                )
            } else {
                PersistenceCommand.ApplyAndSaveConfig(
                    transform = transform,
                    updateWidgetsAfter = updateWidgetsAfter,
                )
            }
        }
        enqueuePersistence(command)
    }

    private fun CompanionUiState.toConfigPayload(): PersistedConfigPayload = PersistedConfigPayload(
        isPaired = isPaired,
        demoMode = demoMode,
        hostUrl = hostUrl,
        hostId = hostId,
        bluetoothDeviceAddress = bluetoothDeviceAddress,
        bluetoothHostLabel = bluetoothHostLabel,
        transportMode = transportMode,
        alertsEnabled = alertPrefs.alertsEnabled,
        enable5hWindow = alertPrefs.enable5hWindow,
        enableWeeklyWindow = alertPrefs.enableWeeklyWindow,
        enabledRemainingBands = alertPrefs.enabledRemainingBands.toSet(),
        favorites = favorites.toList(),
    )

    private fun saveConfigDirect(payload: PersistedConfigPayload) {
        withOpenStore {
            sqliteStore.saveConfig(
                isPaired = payload.isPaired,
                demoMode = payload.demoMode,
                hostUrl = payload.hostUrl,
                hostId = payload.hostId,
                bluetoothDeviceAddress = payload.bluetoothDeviceAddress,
                bluetoothHostLabel = payload.bluetoothHostLabel,
                transportMode = payload.transportMode,
                alertsEnabled = payload.alertsEnabled,
                enable5hWindow = payload.enable5hWindow,
                enableWeeklyWindow = payload.enableWeeklyWindow,
                enabledRemainingBands = payload.enabledRemainingBands,
                favorites = payload.favorites,
            )
        }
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
                isWifiConnected = { isWifiTransportActive(app) },
            )
        }
    }
}
