package com.openusage.companion.data

import android.content.Context
import android.util.Log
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

    private data class PersistedConfigSnapshot(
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

    private sealed interface PersistenceOp {
        data class SaveConfig(
            val epoch: Long,
            val version: Long,
            val config: PersistedConfigSnapshot,
        ) : PersistenceOp

        data class WipeAll(
            val epoch: Long,
            val done: CompletableDeferred<Unit>,
        ) : PersistenceOp

        data class UpdateWidgets(val epoch: Long) : PersistenceOp

        data class Barrier(val done: CompletableDeferred<Unit>) : PersistenceOp
    }

    private val scope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val closed = AtomicBoolean(false)
    private val sessionLock = Any()
    @Volatile
    private var sessionEpoch = 0L
    private var configVersion = 0L
    private var lastWrittenConfigVersion = 0L
    private var permissionOverridden = false
    private var pendingWipe: CompletableDeferred<Unit>? = null
    private val activeSessionJobs = mutableSetOf<Job>()
    private val persistenceChannel = Channel<PersistenceOp>(Channel.UNLIMITED)
    private val refreshInFlight = AtomicBoolean(false)
    private val pairingInFlight = AtomicBoolean(false)
    private val snapshotFetcher = CompanionSnapshotFetcher(
        vault = vault,
        api = api,
        lanClient = lanClient,
        bluetoothClient = bluetoothClient,
        isWifiConnected = isWifiConnected,
    )
    private val _state: MutableStateFlow<CompanionUiState>
    override val state: StateFlow<CompanionUiState>
    private val hydrationJob: Job

    init {
        _state = MutableStateFlow(
            CompanionUiState(
                isHydrated = false,
                isPaired = false,
                demoMode = false,
                hostUrl = "",
                activeChannel = ActiveChannel.LAST_READING,
                connectionOnline = false,
                snapshot = null,
                favorites = emptyList(),
                now = clock(),
                zoneId = ZoneId.systemDefault(),
            ),
        )
        state = _state.asStateFlow()

        scope.launch {
            for (op in persistenceChannel) {
                try {
                    when (op) {
                        is PersistenceOp.SaveConfig -> {
                            synchronized(sessionLock) {
                                if (!isSessionCurrent(op.epoch) || op.version <= lastWrittenConfigVersion) return@synchronized
                                writeConfigLocked(op.config, op.version)
                            }
                        }

                        is PersistenceOp.WipeAll -> {
                            try {
                                synchronized(sessionLock) {
                                    if (closed.get() || sessionEpoch != op.epoch) return@synchronized
                                    runPersistenceStep("cancelWork") { cancelWork() }
                                    runPersistenceStep("vault.clear") { vault.clear() }
                                    runPersistenceStep("sqliteStore.wipeAll") { sqliteStore.wipeAll() }
                                }
                                if (isSessionCurrent(op.epoch)) {
                                    runPersistenceStep("updateWidgets") { updateWidgets() }
                                }
                            } finally {
                                op.done.complete(Unit)
                            }
                        }

                        is PersistenceOp.UpdateWidgets -> {
                            if (isSessionCurrent(op.epoch)) {
                                updateWidgets()
                            }
                        }

                        is PersistenceOp.Barrier -> {
                            op.done.complete(Unit)
                        }
                    }
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    Log.w(TAG, "Persistence operation failed: ${op::class.simpleName}", e)
                }
            }
        }

        hydrationJob = launchSessionJob { epoch ->
            val persisted = synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                sqliteStore.load(includeWindowStates = false)
            }
            val parsedSnapshot = persisted.lastSnapshotJson
                ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
                ?.snapshot
            val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
            val credentials = snapshotFetcher.inspectCredentials()
            val shouldSelectDemo = synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                _state.update { prev ->
                    prev.copy(
                        isHydrated = true,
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
                            notificationsPermissionGranted = if (permissionOverridden) {
                                prev.alertPrefs.notificationsPermissionGranted
                            } else {
                                hasPerm
                            },
                        ),
                        alertHistory = persisted.alertHistory,
                        favorites = persisted.favorites,
                        now = clock(),
                        zoneId = ZoneId.systemDefault(),
                    )
                }
                persisted.demoMode
            }
            if (shouldSelectDemo) {
                selectScenarioInternal(SimulationScenario.VALID, expectedEpoch = epoch)
            }
        }!!
    }

    override fun selectScenario(scenario: SimulationScenario) {
        launchSessionJob { epoch ->
            selectScenarioInternal(scenario, expectedEpoch = epoch)
        }
    }

    private suspend fun selectScenarioInternal(scenario: SimulationScenario, expectedEpoch: Long) {
        val coroutineContext = currentCoroutineContext()
        val raw = fixtureReader(scenario.assetPath)
        val now = when (scenario) {
            SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
            SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
            SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
        }
        val online = scenario != SimulationScenario.OFFLINE_STALE
        val parsed = (SnapshotParser.parse(raw) as? SnapshotParseResult.Success)?.snapshot

        var shouldUpdateWidgets = false
        synchronized(sessionLock) {
            if (!isSessionCurrent(expectedEpoch) || !coroutineContext.isActive) return
            if (scenario == SimulationScenario.VALID) {
                sqliteStore.clearWindowStatesForHost(CompanionUiState.DEFAULT_SIMULATED_HOST)
            }
            val favorites = _state.value.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES }
            _state.update { prev ->
                prev.copy(
                    isHydrated = true,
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
            persistConfigLocked()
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
                shouldUpdateWidgets = true
            }
        }
        if (shouldUpdateWidgets && isSessionCurrent(expectedEpoch) && coroutineContext.isActive) {
            updateWidgets()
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
            try {
                when (val result = api.pair(validatedUrl, trimmedCode)) {
                    is PairResult.Success -> {
                        val wipeToAwait = synchronized(sessionLock) { pendingWipe }
                        wipeToAwait?.await()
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
                            _state.update {
                                it.copy(
                                    isHydrated = true,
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
                            persistConfigLocked()
                            sqliteStore.saveLastReachableChannel(ActiveChannel.TAILSCALE)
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
            try {
                when (val result = ble.pair(deviceAddress, rawCode)) {
                    is BluetoothPairResult.Success -> {
                        val wipeToAwait = synchronized(sessionLock) { pendingWipe }
                        wipeToAwait?.await()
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
                            _state.update {
                                it.copy(
                                    isHydrated = true,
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
                            persistConfigLocked()
                            sqliteStore.saveLastReachableChannel(ActiveChannel.BLUETOOTH)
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
        val shouldRefresh = synchronized(sessionLock) {
            _state.update { it.copy(transportMode = mode) }
            enqueuePersistConfigLocked()
            val current = _state.value
            current.isPaired && !current.demoMode
        }
        if (shouldRefresh) {
            launchSessionJob { epoch -> refreshNowInternal(expectedEpoch = epoch) }
        }
    }

    override fun clearBluetoothPairing() {
        launchSessionJob { epoch ->
            hydrationJob.join()
            synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@synchronized
                vault.clearBluetoothToken()
                val credentials = snapshotFetcher.inspectCredentials()
                _state.update { prev ->
                    val stillHasTailscale = prev.hostUrl.isNotBlank() && credentials.hasTailscaleToken
                    val updatedMode = when (prev.transportMode) {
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
                persistConfigLocked()
                val updatedState = _state.value
                if (!updatedState.isPaired || sqliteStore.loadLastReachableChannel() == ActiveChannel.BLUETOOTH) {
                    sqliteStore.saveLastReachableChannel(null)
                }
            }
        }
    }

    override fun disconnectAndClearLocalData() {
        val jobsToCancel: List<Job>
        synchronized(sessionLock) {
            sessionEpoch += 1
            val wipeEpoch = sessionEpoch
            refreshInFlight.set(false)
            pairingInFlight.set(false)
            jobsToCancel = activeSessionJobs.toList()
            activeSessionJobs.clear()
            _state.update {
                it.copy(
                    isHydrated = true,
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
            if (!closed.get()) {
                val wipeDone = CompletableDeferred<Unit>()
                pendingWipe = wipeDone
                persistenceChannel.trySend(PersistenceOp.WipeAll(wipeEpoch, wipeDone))
            }
        }
        jobsToCancel.forEach { it.cancel() }
    }

    override fun retryConnection() {
        launchSessionJob { epoch ->
            hydrationJob.join()
            val current = synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                _state.value
            }
            if (current.demoMode) {
                selectScenarioInternal(SimulationScenario.VALID, expectedEpoch = epoch)
                return@launchSessionJob
            }
            if (!current.isPaired) return@launchSessionJob
            refreshNowInternal(expectedEpoch = epoch)
        }
    }

    override fun refreshOnForeground() {
        launchSessionJob { epoch ->
            hydrationJob.join()
            val current = synchronized(sessionLock) {
                if (!isSessionCurrent(epoch) || !isActive) return@launchSessionJob
                val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
                val latest = _state.value
                if (latest.alertPrefs.notificationsPermissionGranted != hasPerm && !latest.demoMode) {
                    _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = hasPerm)) }
                }
                _state.value
            }
            if (!current.isPaired || current.demoMode) return@launchSessionJob
            refreshNowInternal(expectedEpoch = epoch)
        }
    }

    internal suspend fun refreshNowForTest() = refreshNowInternal()

    internal suspend fun awaitPendingPersistenceForTest() {
        hydrationJob.join()
        val barrier = CompletableDeferred<Unit>()
        if (persistenceChannel.trySend(PersistenceOp.Barrier(barrier)).isSuccess) {
            barrier.await()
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
        if (expectedEpoch == null) {
            hydrationJob.join()
        }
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
                val commit = sqliteStore.evaluateAndCommitSnapshot(
                    host = prev.canonicalHostKey,
                    snapshotJson = rawJson,
                    incomingSnapshot = parsed.snapshot,
                    now = now,
                    connectionOnline = true,
                    ttl = prev.ttl,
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
        synchronized(sessionLock) {
            _state.update { it.copy(alertPrefs = it.alertPrefs.copy(alertsEnabled = enabled)) }
            enqueuePersistConfigLocked()
        }
    }

    override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {
        synchronized(sessionLock) {
            _state.update { prev ->
                val updated = when (window) {
                    AlertWindow.FIVE_HOURS -> prev.alertPrefs.copy(enable5hWindow = enabled)
                    AlertWindow.WEEKLY -> prev.alertPrefs.copy(enableWeeklyWindow = enabled)
                }
                prev.copy(alertPrefs = updated)
            }
            enqueuePersistConfigLocked()
        }
    }

    override fun updateAlertBand(band: AlertBand, enabled: Boolean) {
        synchronized(sessionLock) {
            _state.update { prev ->
                val updatedBands = if (enabled) {
                    prev.alertPrefs.enabledRemainingBands + band
                } else {
                    prev.alertPrefs.enabledRemainingBands - band
                }
                prev.copy(alertPrefs = prev.alertPrefs.copy(enabledRemainingBands = updatedBands))
            }
            enqueuePersistConfigLocked()
        }
    }

    override fun updateNotificationPermission(granted: Boolean) {
        synchronized(sessionLock) {
            permissionOverridden = true
            _state.update { it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = granted)) }
        }
    }

    override fun addOrReplaceFavorite(candidate: FavoriteMetricRef, replaceIndex: Int?) {
        synchronized(sessionLock) {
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
            enqueuePersistConfigLocked(updateWidgetsAfter = true)
        }
    }

    override fun removeFavorite(target: FavoriteMetricRef) {
        synchronized(sessionLock) {
            _state.update { current ->
                current.copy(favorites = current.favorites.filterNot { it == target })
            }
            enqueuePersistConfigLocked(updateWidgetsAfter = true)
        }
    }

    override fun moveFavorite(fromIndex: Int, toIndex: Int) {
        synchronized(sessionLock) {
            _state.update { current ->
                if (fromIndex !in current.favorites.indices || toIndex !in current.favorites.indices) return@update current
                val list = current.favorites.toMutableList()
                val item = list.removeAt(fromIndex)
                list.add(toIndex, item)
                current.copy(favorites = list)
            }
            enqueuePersistConfigLocked(updateWidgetsAfter = true)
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
            pendingWipe?.complete(Unit)
            persistenceChannel.close()
            sqliteStore.close()
        }
        jobsToCancel.forEach { it.cancel() }
        scope.cancel()
    }

    private fun captureConfigSnapshot(): PersistedConfigSnapshot {
        val current = _state.value
        return PersistedConfigSnapshot(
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

    private fun enqueuePersistConfigLocked(updateWidgetsAfter: Boolean = false) {
        if (closed.get()) return
        val epoch = sessionEpoch
        configVersion += 1
        val version = configVersion
        persistenceChannel.trySend(
            PersistenceOp.SaveConfig(
                epoch = epoch,
                version = version,
                config = captureConfigSnapshot(),
            ),
        )
        if (updateWidgetsAfter) {
            persistenceChannel.trySend(PersistenceOp.UpdateWidgets(epoch))
        }
    }

    private fun persistConfigLocked() {
        if (closed.get()) return
        configVersion += 1
        writeConfigLocked(captureConfigSnapshot(), configVersion)
    }

    private fun writeConfigLocked(config: PersistedConfigSnapshot, version: Long) {
        sqliteStore.saveConfig(
            isPaired = config.isPaired,
            demoMode = config.demoMode,
            hostUrl = config.hostUrl,
            hostId = config.hostId,
            bluetoothDeviceAddress = config.bluetoothDeviceAddress,
            bluetoothHostLabel = config.bluetoothHostLabel,
            transportMode = config.transportMode,
            alertsEnabled = config.alertsEnabled,
            enable5hWindow = config.enable5hWindow,
            enableWeeklyWindow = config.enableWeeklyWindow,
            enabledRemainingBands = config.enabledRemainingBands,
            favorites = config.favorites,
        )
        lastWrittenConfigVersion = maxOf(lastWrittenConfigVersion, version)
    }

    private inline fun runPersistenceStep(stepName: String, block: () -> Unit) {
        try {
            block()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.w(TAG, "Persistence step failed: $stepName", e)
        }
    }

    companion object {
        private const val TAG = "LiveCompanionRepository"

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
