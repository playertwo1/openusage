package com.openusage.companion.work

import android.content.Context
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.openusage.companion.data.AlertEvaluator
import com.openusage.companion.data.AlertPreferences
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.preventTemporalRetraction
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
 * over Tailscale HTTPS, preserves last valid cache on errors, evaluates local 80/95 alerts,
 * and updates the Glance widget.
 */
class CompanionRefreshWorker(
    appContext: Context,
    params: WorkerParameters,
) : CoroutineWorker(appContext, params) {

    override suspend fun doWork(): Result {
        val store = CompanionSqliteStore(applicationContext)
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

        val previous = persisted.lastSnapshotJson
            ?.let { SnapshotParser.parse(it) as? SnapshotParseResult.Success }
            ?.snapshot
        val merged = preventTemporalRetraction(previous, parsed.snapshot)
        val now = Instant.now()
        val evaluator = AlertEvaluator().apply { restoreCovered(persisted.dedupKeys) }
        val prefs = AlertPreferences(
            enable80 = persisted.enable80,
            enable95 = persisted.enable95,
            notificationsPermissionGranted = CompanionNotificationHelper.hasPermission(applicationContext),
        )
        val newAlerts = evaluator.evaluate(
            host = persisted.hostId.ifBlank { persisted.hostUrl },
            snapshot = merged,
            prefs = prefs,
            now = now,
            connectionOnline = true,
        )

        store.saveSnapshotAndAlerts(
            snapshotJson = remote.rawJson,
            dedupKeys = evaluator.coveredSnapshot(),
            newAlerts = newAlerts,
            nowMs = now.toEpochMilli(),
        )
        CompanionNotificationHelper.postAlerts(applicationContext, newAlerts)
        CompanionGlanceWidget.updateAll(applicationContext)
        return Result.success()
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
