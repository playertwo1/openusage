package com.openusage.companion.notifications

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.content.ContextCompat
import com.openusage.companion.MainActivity
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.companion.ui.theme.resolveProviderVisual
import java.time.Instant
import java.time.ZoneId

object CompanionNotificationHelper {
    const val CHANNEL_ID = "openusage_quota_alerts"
    const val EXTRA_ACCOUNT_ID = "com.openusage.companion.EXTRA_ACCOUNT_ID"

    fun hasPermission(context: Context): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return true
        return ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) ==
            PackageManager.PERMISSION_GRANTED
    }

    fun ensureChannel(context: Context) {
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        val existing = manager.getNotificationChannel(CHANNEL_ID)
        if (existing != null) return
        val channel = NotificationChannel(
            CHANNEL_ID,
            "Alertas de cotas",
            NotificationManager.IMPORTANCE_DEFAULT,
        ).apply {
            description = "Avisos locais quando uma cota atinge 80% ou 95% de uso."
        }
        manager.createNotificationChannel(channel)
    }

    fun postAlerts(context: Context, alerts: List<LocalAlertRecord>, zoneId: ZoneId = ZoneId.systemDefault()) {
        if (alerts.isEmpty() || !hasPermission(context)) return
        ensureChannel(context)
        val manager = context.getSystemService(NotificationManager::class.java) ?: return

        for (alert in alerts) {
            val intent = Intent(context, MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP
                putExtra(EXTRA_ACCOUNT_ID, alert.accountId)
            }
            val pendingIntent = PendingIntent.getActivity(
                context,
                alert.id.hashCode(),
                intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )

            val visual = resolveProviderVisual(alert.provider)
            val pct = SnapshotFormatting.formatPercentExact(alert.usedPercent)
            val resetText = alert.resetsAt?.let {
                " · renova ${SnapshotFormatting.formatResetInline(it, Instant.now(), zoneId)}"
            }.orEmpty()
            val title = if (alert.band == AlertBand.CRIT_95) {
                "${visual.displayName} · ${alert.accountLabel} em $pct (crítico)"
            } else {
                "${visual.displayName} · ${alert.accountLabel} em $pct"
            }

            val notification = NotificationCompat.Builder(context, CHANNEL_ID)
                .setSmallIcon(android.R.drawable.ic_dialog_info)
                .setContentTitle(title)
                .setContentText("${alert.metricLabel}$resetText")
                .setPriority(
                    if (alert.band == AlertBand.CRIT_95) NotificationCompat.PRIORITY_HIGH
                    else NotificationCompat.PRIORITY_DEFAULT,
                )
                .setAutoCancel(true)
                .setContentIntent(pendingIntent)
                .build()

            manager.notify(alert.id.hashCode(), notification)
        }
    }
}
