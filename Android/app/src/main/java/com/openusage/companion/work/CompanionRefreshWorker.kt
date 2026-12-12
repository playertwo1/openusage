package com.openusage.companion.work

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.RemoteSnapshotResult
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.security.KeystoreSecretVault
import com.openusage.companion.widget.CompanionGlanceWidget
import java.time.Instant
import java.util.concurrent.TimeUnit

/**
 * Periodic 15-minute WorkManager job (minimum Android interval). Reads /companion/v1/snapshot
 * over Tailscale HTTPS, preserves last valid cache on errors, evaluates local remaining-quota
 * alerts atomically with foreground/manual refreshes, and updates the Glance widget.
 */
class CompanionRefreshWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        val store = CompanionSqliteStore(applicationContext)
        return try {
            val persisted = store.load()
            if (!persisted.isPaired || persisted.demoMode || persisted.hostUrl.isBlank()) {
                return Result.success()
            }
            val token = KeystoreSecretVault(applicationContext).readToken()
            if (token.isNullOrBlank()) return Result.success()

            val api = CompanionApiClient()
            val remote = api.fetchSnapshot(persisted.hostUrl, token)
            if (remote !is RemoteSnapshotResult.Success) {
                CompanionGlanceWidget.updateAll(applicationContext)
                return Result.success()
            }

            val parsed = SnapshotParser.parse(remote.rawJson)
            if (parsed !is SnapshotParseResult.Success) {
                // Invalid or unsupported schema keeps the previous valid snapshot and emits no alerts.
                return Result.success()
            }

            val now = Instant.now()
            val commit = store.evaluateAndCommitSnapshot(
                host = persisted.hostId.ifBlank { persisted.hostUrl },
                snapshotJson = remote.rawJson,
                incomingSnapshot = parsed.snapshot,
                now = now,
                connectionOnline = true,
                notificationsPermissionGranted = CompanionNotificationHelper.hasPermission(applicationContext),
            )
            CompanionNotificationHelper.postAlerts(applicationContext, commit.newAlerts, now = now)
            CompanionGlanceWidget.updateAll(applicationContext)
            Result.success()
        } finally {
            store.close()
        }
    }

    companion object {
        private const val WORK_NAME = "openusage_companion_periodic_refresh"

        fun schedule(context: Context) {
            val constraints = Constraints.Builder()
                .setRequiredNetworkType(NetworkType.CONNECTED)
                .build()
            val request = PeriodicWorkRequestBuilder<CompanionRefreshWorker>(15, TimeUnit.MINUTES)
                .setConstraints(constraints)
                .build()
            WorkManager.getInstance(context.applicationContext).enqueueUniquePeriodicWork(
                WORK_NAME,
                ExistingPeriodicWorkPolicy.KEEP,
                request,
            )
        }

        fun cancel(context: Context) {
            WorkManager.getInstance(context.applicationContext).cancelUniqueWork(WORK_NAME)
        }
    }
}
