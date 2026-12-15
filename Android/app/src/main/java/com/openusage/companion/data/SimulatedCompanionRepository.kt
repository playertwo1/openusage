package com.openusage.companion.data

import android.content.Context
import com.openusage.companion.model.AccountSnapshot
import com.openusage.companion.model.DEFAULT_SNAPSHOT_TTL
import com.openusage.companion.model.LimitSnapshot
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.network.DiscoveredBluetoothHost
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.net.URI
import java.time.Duration
import java.time.Instant
import java.time.ZoneId

enum class SimulationScenario(val title: String, val assetPath: String) {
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
    data class Revoked(val channel: ActiveChannel) : ConnectionIssue
    data class UnpairedTransportMode(val mode: TransportMode) : ConnectionIssue
    data class TransportError(val channel: ActiveChannel, val message: String) : ConnectionIssue
}

data class CompanionUiState(
    val activeScenario: SimulationScenario = SimulationScenario.VALID,
    val isPaired: Boolean = true,
    val demoMode: Boolean = true,
    val isRefreshing: Boolean = false,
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
    val isBluetoothPaired: Boolean
        get() = bluetoothDeviceAddress.isNotBlank()

    val isTailscalePaired: Boolean
        get() = hostUrl.isNotBlank()

    val isLanAvailable: Boolean
        get() = hostId.isNotBlank() && (hasLanToken ?: (isTailscalePaired || isBluetoothPaired))

    fun isTransportModeAvailable(mode: TransportMode): Boolean = when (mode) {
        TransportMode.AUTO -> true
        TransportMode.TAILSCALE -> isTailscalePaired && (hasTailscaleToken ?: true)
        TransportMode.BLUETOOTH -> isBluetoothPaired && (hasBluetoothToken ?: true)
        TransportMode.WIFI -> isLanAvailable
    }

    val canonicalHostKey: String
        get() = hostId.ifBlank { hostUrl }
    fun findAccount(accountId: String): AccountSnapshot? =
        snapshot?.accounts?.firstOrNull { it.accountId == accountId }

    fun resolvedFavorites(): List<ResolvedFavoriteItem> = favorites.map { ref ->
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
        val DEFAULT_FAVORITES = listOf(
            FavoriteMetricRef("test-co-1", "5h"),
            FavoriteMetricRef("test-cl-1", "5h"),
            FavoriteMetricRef("test-anti-2", "claude"),
        )
    }
}

/**
 * Simulated state store for M1 prototype without network, Tailscale sockets, or real credentials.
 * shortcut: in-memory state only for M1 prototype, upgrade to Room/DataStore + Android Keystore in M2/M3.
 */
class SimulatedCompanionRepository(
    private val fixtureReader: (String) -> String,
    initialZoneId: ZoneId = CompanionUiState.DEFAULT_DISPLAY_ZONE,
) : CompanionRepository {
    private val alertEvaluator = AlertEvaluator()
    private val _state = MutableStateFlow(CompanionUiState(zoneId = initialZoneId))
    override val state: StateFlow<CompanionUiState> = _state.asStateFlow()

    init {
        selectScenario(SimulationScenario.VALID)
    }

    override fun selectScenario(scenario: SimulationScenario) {
        val raw = fixtureReader(scenario.assetPath)
        val now = when (scenario) {
            SimulationScenario.VALID -> CompanionUiState.VALID_FIXTURE_NOW
            SimulationScenario.OFFLINE_STALE -> CompanionUiState.STALE_FIXTURE_NOW
            SimulationScenario.EMPTY -> CompanionUiState.VALID_FIXTURE_NOW
        }
        val online = scenario != SimulationScenario.OFFLINE_STALE
        if (scenario == SimulationScenario.VALID) {
            alertEvaluator.clear()
        }
        _state.update {
            it.copy(
                activeScenario = scenario,
                isPaired = true,
                hostUrl = it.hostUrl.ifBlank { CompanionUiState.DEFAULT_SIMULATED_HOST },
                activeChannel = if (online) ActiveChannel.TAILSCALE else ActiveChannel.LAST_READING,
                connectionOnline = online,
                connectionIssue = null,
                schemaWarning = null,
                pairingError = null,
                transientNotice = null,
                now = now,
            )
        }
        applySnapshotJson(rawJson = raw, now = now, connectionOnline = online, allowReplaceOlder = true)
    }

    fun applySnapshotJson(
        rawJson: String,
        now: Instant = _state.value.now,
        connectionOnline: Boolean = _state.value.connectionOnline,
        allowReplaceOlder: Boolean = false,
    ) {
        when (val parsed = SnapshotParser.parse(rawJson)) {
            is SnapshotParseResult.UnsupportedMajorVersion -> {
                _state.update {
                    it.copy(
                        now = now,
                        connectionOnline = connectionOnline,
                        schemaWarning = "Versão incompatível do contrato (v${parsed.version}). Atualize o aplicativo.",
                    )
                }
            }

            is SnapshotParseResult.Invalid -> {
                _state.update {
                    it.copy(
                        now = now,
                        connectionOnline = connectionOnline,
                        schemaWarning = "Leitura rejeitada pelo contrato; preservando último cache válido.",
                    )
                }
            }

            is SnapshotParseResult.Success -> {
                val merged = if (allowReplaceOlder) {
                    parsed.snapshot
                } else {
                    preventTemporalRetraction(_state.value.snapshot, parsed.snapshot)
                }
                val current = _state.value
                val newAlerts = alertEvaluator.evaluate(
                    host = current.hostUrl,
                    snapshot = merged,
                    prefs = current.alertPrefs,
                    now = now,
                    connectionOnline = connectionOnline,
                    ttl = current.ttl,
                )
                _state.update { prev ->
                    prev.copy(
                        snapshot = merged,
                        now = now,
                        connectionOnline = connectionOnline,
                        schemaWarning = null,
                        alertHistory = (newAlerts + prev.alertHistory).distinctBy { rec -> rec.id }.take(20),
                    )
                }
            }
        }
    }

    override fun pairWithHost(rawUrl: String, rawCode: String, onSuccess: () -> Unit): Boolean {
        val trimmedUrl = rawUrl.trim().trimEnd('/')
        val trimmedCode = rawCode.trim()
        val validationError = validatePairingInput(trimmedUrl, trimmedCode)
        if (validationError != null) {
            _state.update { it.copy(pairingError = validationError) }
            return false
        }
        alertEvaluator.clear()
        val rawValid = fixtureReader(SimulationScenario.VALID.assetPath)
        _state.update {
            it.copy(
                isPaired = true,
                hostUrl = trimmedUrl,
                connectionOnline = true,
                activeScenario = SimulationScenario.VALID,
                connectionIssue = null,
                pairingError = null,
                schemaWarning = null,
                transientNotice = "Conectado em modo simulado.",
                favorites = it.favorites.ifEmpty { CompanionUiState.DEFAULT_FAVORITES },
                now = CompanionUiState.VALID_FIXTURE_NOW,
            )
        }
        applySnapshotJson(
            rawJson = rawValid,
            now = CompanionUiState.VALID_FIXTURE_NOW,
            connectionOnline = true,
            allowReplaceOlder = true,
        )
        onSuccess()
        return true
    }

    override fun setTransportMode(mode: TransportMode) {
        _state.update { it.copy(transportMode = mode) }
    }

    override fun disconnectAndClearLocalData() {
        alertEvaluator.clear()
        _state.update {
            it.copy(
                isPaired = false,
                hostUrl = "",
                hostId = "",
                bluetoothDeviceAddress = "",
                bluetoothHostLabel = "",
                activeChannel = ActiveChannel.LAST_READING,
                connectionOnline = false,
                snapshot = null,
                connectionIssue = null,
                schemaWarning = null,
                pairingError = null,
                bluetoothError = null,
                transportMode = TransportMode.AUTO,
                discoveredBluetoothHosts = emptyList(),
                alertHistory = emptyList(),
                favorites = emptyList(),
                transientNotice = "Dados locais e favoritos removidos.",
            )
        }
    }

    override fun retryConnection() = retrySimulatedConnection()

    override fun refreshOnForeground() = Unit

    fun retrySimulatedConnection() {
        val current = _state.value
        if (!current.isPaired) return
        selectScenario(SimulationScenario.VALID)
    }

    override fun updateAlertsEnabled(enabled: Boolean) {
        _state.update { it.copy(alertPrefs = it.alertPrefs.copy(alertsEnabled = enabled)) }
        reevaluateCurrentAlerts()
    }

    override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {
        _state.update { prev ->
            val updated = when (window) {
                AlertWindow.FIVE_HOURS -> prev.alertPrefs.copy(enable5hWindow = enabled)
                AlertWindow.WEEKLY -> prev.alertPrefs.copy(enableWeeklyWindow = enabled)
            }
            prev.copy(alertPrefs = updated)
        }
        reevaluateCurrentAlerts()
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
        reevaluateCurrentAlerts()
    }

    override fun updateNotificationPermission(granted: Boolean) {
        _state.update {
            it.copy(alertPrefs = it.alertPrefs.copy(notificationsPermissionGranted = granted))
        }
        reevaluateCurrentAlerts()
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
    }

    override fun removeFavorite(target: FavoriteMetricRef) {
        _state.update { current ->
            current.copy(favorites = current.favorites.filterNot { it == target })
        }
    }

    override fun moveFavorite(fromIndex: Int, toIndex: Int) {
        _state.update { current ->
            if (fromIndex !in current.favorites.indices || toIndex !in current.favorites.indices) {
                return@update current
            }
            val list = current.favorites.toMutableList()
            val item = list.removeAt(fromIndex)
            list.add(toIndex, item)
            current.copy(favorites = list)
        }
    }

    override fun notifyMissingAccountRedirect() {
        _state.update {
            it.copy(transientNotice = "A conta selecionada não está mais compartilhada.")
        }
    }

    override fun clearNotice() {
        _state.update { it.copy(transientNotice = null) }
    }

    private fun reevaluateCurrentAlerts() {
        val current = _state.value
        val snap = current.snapshot ?: return
        val newAlerts = alertEvaluator.evaluate(
            host = current.hostUrl,
            snapshot = snap,
            prefs = current.alertPrefs,
            now = current.now,
            connectionOnline = current.connectionOnline,
            ttl = current.ttl,
        )
        if (newAlerts.isNotEmpty()) {
            _state.update { prev ->
                prev.copy(
                    alertHistory = (newAlerts + prev.alertHistory).distinctBy { rec -> rec.id }.take(20),
                )
            }
        }
    }

    private fun validatePairingInput(url: String, code: String): String? {
        if (url.isBlank()) return "Informe o endereço HTTPS do PC na tailnet."
        val uri = try {
            URI(url)
        } catch (_: Exception) {
            return "Endereço inválido."
        }
        if (uri.scheme?.lowercase() != "https") {
            return "Use apenas HTTPS privado do Tailscale Serve (sem HTTP)."
        }
        if (uri.userInfo != null || uri.rawQuery != null || uri.rawFragment != null) {
            return "O endereço não deve conter credenciais, query string ou parâmetros."
        }
        val host = uri.host?.lowercase().orEmpty()
        if (host.isBlank() || !host.contains('.')) {
            return "Informe o hostname válido da sua rede Tailscale (ex.: pc.sua-rede.ts.net)."
        }
        if (code.length < 4 || code.length > 32 || !code.all { it.isLetterOrDigit() || it == '-' }) {
            return "Informe o código descartável exibido no OpenUsage do Windows."
        }
        return null
    }

    companion object {
        fun fromContext(context: Context): SimulatedCompanionRepository {
            val appContext = context.applicationContext
            return SimulatedCompanionRepository(
                fixtureReader = { assetPath ->
                    appContext.assets.open(assetPath).bufferedReader(Charsets.UTF_8).use { it.readText() }
                },
            )
        }
    }
}
