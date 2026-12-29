package com.openusage.companion.work

import android.content.Context
import androidx.annotation.VisibleForTesting
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.openusage.companion.data.CompanionSnapshotFetcher
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.data.SnapshotFetchOutcome
import com.openusage.companion.data.SnapshotFetchRequest
import com.openusage.companion.data.isWifiTransportActive
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.widget.CompanionGlanceWidget
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import java.time.Instant
import java.util.concurrent.TimeUnit

/**
 * Periodic 15-minute WorkManager job (minimum Android interval). Reads snapshots using the
 * shared [CompanionSnapshotFetcher] over local Wi-Fi (LAN) and Tailscale HTTPS (without
 * background Bluetooth GATT scanning), preserves last valid cache on errors, evaluates local
 * remaining-quota alerts atomically with foreground/manual refreshes, and updates the Glance widget.
 */
class CompanionRefreshWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {
    internal data class Dependencies(
        val store: CompanionSqliteStore,
        val fetcher: CompanionSnapshotFetcher,
        val clock: () -> Instant,
        val hasNotificationPermission: () -> Boolean,
        val postAlerts: (List<LocalAlertRecord>, Instant) -> Unit,
        val updateWidgets: suspend () -> Unit,
        val clearWidgetRefreshing: suspend () -> Unit = {},
    )

    override suspend fun doWork(): Result {
        val deps = dependencyProvider(applicationContext)
        return try {
            val persisted = deps.store.load(includeWindowStates = false, includeAlertHistory = false)
            if (!persisted.isPaired || persisted.demoMode) {
                return Result.success()
            }

            val outcome =
                deps.fetcher.fetch(
                    SnapshotFetchRequest(
                        hostUrl = persisted.hostUrl,
                        hostId = persisted.hostId,
                        bluetoothDeviceAddress = persisted.bluetoothDeviceAddress,
                        transportMode = persisted.transportMode,
                        allowBluetooth = false,
                        preferredChannel = persisted.lastReachableChannel,
                    ),
                )
            val now = deps.clock()
            if (outcome !is SnapshotFetchOutcome.Success) {
                val failure = outcome as? SnapshotFetchOutcome.Failure
                deps.store.saveSyncHealth(
                    online = false,
                    syncedAt = now,
                    issue = failure?.issue,
                )
                deps.updateWidgets()
                return Result.success()
            }

            val parsed = SnapshotParser.parse(outcome.rawJson)
            if (parsed !is SnapshotParseResult.Success) {
                // Invalid or unsupported schema keeps the previous valid snapshot and emits no alerts,
                // while persisting offline sync health and refreshing widgets so stale/offline badges show.
                val message =
                    when (parsed) {
                        is SnapshotParseResult.UnsupportedMajorVersion ->
                            "Versão incompatível do OpenUsage Windows (esquema v${parsed.version})."
                        is SnapshotParseResult.Invalid -> parsed.reason
                        is SnapshotParseResult.Success -> ""
                    }
                deps.store.saveSyncHealth(
                    online = false,
                    syncedAt = now,
                    issue = ConnectionIssue.TransportError(outcome.channel, message),
                )
                deps.updateWidgets()
                return Result.success()
            }

            val commit =
                deps.store.evaluateAndCommitSnapshot(
                    host = persisted.hostId.ifBlank { persisted.hostUrl },
                    incomingSnapshot = parsed.snapshot,
                    now = now,
                    connectionOnline = true,
                    ttl = parsed.snapshot.effectiveTtl(),
                    notificationsPermissionGranted = deps.hasNotificationPermission(),
                    includeAlertHistory = false,
                )
            deps.store.saveLastReachableChannel(outcome.channel)
            deps.postAlerts(commit.newAlerts, now)
            deps.updateWidgets()
            Result.success()
        } finally {
            withContext(NonCancellable) {
                runCatching { deps.clearWidgetRefreshing() }
            }
            runCatching { deps.fetcher.close() }
            deps.store.close()
        }
    }

    companion object {
        private const val WORK_NAME = "openusage_companion_periodic_refresh"
        internal const val IMMEDIATE_WORK_NAME = "openusage_companion_immediate_refresh"

        @VisibleForTesting
        internal var dependencyProvider: (Context) -> Dependencies = ::defaultDependencies

        internal fun resetDependencyProvider() {
            dependencyProvider = ::defaultDependencies
        }

        private fun defaultDependencies(context: Context): Dependencies {
            val app = context.applicationContext
            val store = CompanionSqliteStore(app)
            return Dependencies(
                store = store,
                fetcher =
                    CompanionSnapshotFetcher(
                        vault = KeystoreSecretVault(app),
                        api = CompanionApiClient(),
                        lanClient =
                            LanCompanionClient(
                                loadCachedAddress = store::loadLastLanHostAddress,
                                saveCachedAddress = store::saveLastLanHostAddress,
                            ),
                        bluetoothClient = null,
                        isWifiConnected = { isWifiTransportActive(app) },
                    ),
                clock = { Instant.now() },
                hasNotificationPermission = { CompanionNotificationHelper.hasPermission(app) },
                postAlerts = { alerts, now -> CompanionNotificationHelper.postAlerts(app, alerts, now = now) },
                updateWidgets = { CompanionGlanceWidget.updateAll(app) },
                clearWidgetRefreshing = { CompanionGlanceWidget.setRefreshing(app, false) },
            )
        }

        fun schedule(context: Context) {
            val constraints =
                Constraints
                    .Builder()
                    .setRequiredNetworkType(NetworkType.CONNECTED)
                    .build()
            val request =
                PeriodicWorkRequestBuilder<CompanionRefreshWorker>(15, TimeUnit.MINUTES)
                    .setConstraints(constraints)
                    .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniquePeriodicWork(
                WORK_NAME,
                ExistingPeriodicWorkPolicy.KEEP,
                request,
            )
        }

        fun enqueueImmediate(context: Context) {
            val request = OneTimeWorkRequestBuilder<CompanionRefreshWorker>().build()
            WorkManager.getInstance(context.applicationContext).enqueueUniqueWork(
                IMMEDIATE_WORK_NAME,
                ExistingWorkPolicy.KEEP,
                request,
            )
        }

        fun cancel(context: Context) {
            WorkManager.getInstance(context.applicationContext).cancelUniqueWork(WORK_NAME)
            WorkManager.getInstance(context.applicationContext).cancelUniqueWork(IMMEDIATE_WORK_NAME)
        }
    }
}
