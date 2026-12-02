package com.openusage.companion.data

import android.content.Context
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.PairResult
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.security.SecretVault
import com.openusage.companion.widget.CompanionGlanceWidget
import com.openusage.companion.work.CompanionRefreshWorker
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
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
    private val clock: () -> Instant = { Instant.now() },
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val mainDispatcher: CoroutineDispatcher = Dispatchers.Main,
    private val scheduleWork: () -> Unit = { CompanionRefreshWorker.schedule(appContext) },
    private val cancelWork: () -> Unit = { CompanionRefreshWorker.cancel(appContext) },
    private val notifyAlerts: (List<LocalAlertRecord>) -> Unit = { CompanionNotificationHelper.postAlerts(appContext, it) },
    private val updateWidgets: suspend () -> Unit = { CompanionGlanceWidget.updateAll(appContext) },
) : CompanionRepository {

    private val scope = CoroutineScope(SupervisorJob() + ioDispatcher)
    private val alertEvaluator = AlertEvaluator()
    private val refreshInFlight = AtomicBoolean(false)
    private val _state: MutableStateFlow<CompanionUiState>
    override val state: StateFlow<CompanionUiState>

    init {
        val persisted = sqliteStore.load()
        alertEvaluator.restoreCovered(persisted.dedupKeys)
        val parsedSnapshot = persisted.lastSnapshotJson
            ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
            ?.snapshot
        val hasPerm = CompanionNotificationHelper.hasPermission(appContext)
        _state = MutableStateFlow(
            CompanionUiState(
                isPaired = persisted.isPaired,
                demoMode = persisted.demoMode,
                hostUrl = persisted.hostUrl,
                connectionOnline = persisted.isPaired && parsedSnapshot != null,
                snapshot = parsedSnapshot,
                alertPrefs = AlertPreferences(
                    enable80 = persisted.enable80,
                    enable95 = persisted.enable95,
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
        if (scenario == SimulationScenario.VALID) alertEvaluator.clear()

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
                connectionOnline = online,
                snapshot = parsed,
                schemaWarning = null,
                pairingError = null,
                transientNotice = null,
                favorites = favorites,
                alertHistory = (newAlerts + prev.alertHistory).distinctBy { it.id }.take(20),
                now = now,
            )
        }
        persistConfig()
        if (parsed != null) {
            sqliteStore.saveSnapshotAndAlerts(raw, alertEvaluator.coveredSnapshot(), newAlerts, now.toEpochMilli())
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
                    vault.saveToken(result.token)
                    alertEvaluator.clear()
                    _state.update {
                        it.copy(
                            isPaired = true,
                            demoMode = false,
                            hostUrl = validatedUrl,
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
                connectionOnline = false,
                snapshot = null,
                schemaWarning = null,
                pairingError = null,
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

    private suspend fun refreshNowInternal() {
        val current = _state.value
        if (!current.isPaired || current.demoMode || current.hostUrl.isBlank()) return
        val token = vault.readToken()
        if (token.isNullOrBlank()) {
            _state.update {
                it.copy(
                    connectionOnline = false,
                    schemaWarning = "Credencial ausente. Conecte este celular novamente.",
                )
            }
            return
        }
        if (!refreshInFlight.compareAndSet(false, true)) return
        _state.update { it.copy(isRefreshing = true) }
        try {
            val now = clock()
            when (val remote = api.fetchSnapshot(current.hostUrl, token)) {
                is RemoteSnapshotResult.Success -> {
                    when (val parsed = SnapshotParser.parse(remote.rawJson)) {
                        is SnapshotParseResult.Success -> {
                            val merged = preventTemporalRetraction(_state.value.snapshot, parsed.snapshot)
                            val newAlerts = alertEvaluator.evaluate(
                                host = current.hostUrl,
                                snapshot = merged,
                                prefs = _state.value.alertPrefs,
                                now = now,
                                connectionOnline = true,
                                ttl = _state.value.ttl,
                            )
                            sqliteStore.saveSnapshotAndAlerts(
                                snapshotJson = remote.rawJson,
                                dedupKeys = alertEvaluator.coveredSnapshot(),
                                newAlerts = newAlerts,
                                nowMs = now.toEpochMilli(),
                            )
                            notifyAlerts(newAlerts)
                            _state.update { prev ->
                                prev.copy(
                                    snapshot = merged,
                                    now = now,
                                    connectionOnline = true,
                                    schemaWarning = null,
                                    alertHistory = (newAlerts + prev.alertHistory).distinctBy { it.id }.take(20),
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
                RemoteSnapshotResult.Unauthorized -> {
                    _state.update {
                        it.copy(
                            now = now,
                            connectionOnline = false,
                            schemaWarning = "Dispositivo revogado ou não autorizado. Pareie novamente.",
                        )
                    }
                }
                RemoteSnapshotResult.WarmingUp -> {
                    _state.update {
                        it.copy(
                            now = now,
                            connectionOnline = false,
                            transientNotice = "OpenUsage Windows ainda iniciando coleta.",
                        )
                    }
                }
                is RemoteSnapshotResult.Error -> {
                    _state.update { it.copy(now = now, connectionOnline = false) }
                }
            }
            updateWidgets()
        } finally {
            refreshInFlight.set(false)
            _state.update { it.copy(isRefreshing = false) }
        }
    }

    override fun updateAlert80(enabled: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(enable80 = enabled)) }
        persistConfig()
    }

    override fun updateAlert95(enabled: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(enable95 = enabled)) }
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

    private fun persistConfig() {
        val current = _state.value
        sqliteStore.saveConfig(
            isPaired = current.isPaired,
            demoMode = current.demoMode,
            hostUrl = current.hostUrl,
            enable80 = current.alertPrefs.enable80,
            enable95 = current.alertPrefs.enable95,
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
                fixtureReader = { path -> app.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() } },
            )
        }
    }
}
