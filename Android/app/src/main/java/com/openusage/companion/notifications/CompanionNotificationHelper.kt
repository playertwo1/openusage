package com.openusage.companion.notifications

import android.Manifest
import android.app.Notification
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
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.LocalAlertRecord
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.ui.resolveProviderVisual
import java.time.Instant
import java.time.ZoneId

data class AlertNotificationCopy(
    val title: String,
    val body: String,
    val summaryLine: String,
)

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
        val channel =
            NotificationChannel(
                CHANNEL_ID,
                "Alertas de cotas",
                NotificationManager.IMPORTANCE_DEFAULT,
            ).apply {
                description = "Avisos locais quando uma cota atinge 50%, 40%, 30%, 20% ou 10% restantes."
                lockscreenVisibility = Notification.VISIBILITY_PRIVATE
            }
        manager.createNotificationChannel(channel)
    }

    fun formatWindowPhrase(alert: LocalAlertRecord): String {
        if (alert.provider == "antigravity") {
            return when (alert.metricId) {
                "gemini-5h" -> "da cota Gemini de 5 h"
                "gemini-weekly" -> "da cota Gemini semanal"
                "3p-5h" -> "da cota Claude (3P) de 5 h"
                "3p-weekly" -> "da cota Claude (3P) semanal"
                else -> "da cota ${alert.metricLabel}"
            }
        }
        return when (alert.window) {
            AlertWindow.FIVE_HOURS -> "da cota de 5 h"
            AlertWindow.WEEKLY -> "da cota semanal"
        }
    }

    fun formatNotificationCopy(
        alert: LocalAlertRecord,
        now: Instant,
        zoneId: ZoneId = ZoneId.systemDefault(),
    ): AlertNotificationCopy {
        val visual = resolveProviderVisual(alert.provider)
        val remainingText = SnapshotFormatting.formatPercentExact(alert.remainingPercent)
        val windowPhrase = formatWindowPhrase(alert)
        val resetText =
            alert.resetsAt
                ?.let {
                    " · renova ${SnapshotFormatting.formatResetInline(it, now, zoneId)}"
                }.orEmpty()
        val title = "${visual.displayName} · ${alert.accountLabel}"
        val body =
            if (alert.isReset) {
                "Reinício $windowPhrase · restam $remainingText$resetText"
            } else {
                "Restam $remainingText $windowPhrase$resetText"
            }
        val summaryLine =
            if (alert.isReset) {
                "$title: reinício $windowPhrase · restam $remainingText$resetText"
            } else {
                "$title: restam $remainingText $windowPhrase$resetText"
            }
        return AlertNotificationCopy(
            title = title,
            body = body,
            summaryLine = summaryLine,
        )
    }

    fun buildAccountDetailIntent(
        context: Context,
        accountId: String,
    ): Intent =
        Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP
            putExtra(EXTRA_ACCOUNT_ID, accountId)
        }

    fun buildNotification(
        context: Context,
        alert: LocalAlertRecord,
        now: Instant = Instant.now(),
        zoneId: ZoneId = ZoneId.systemDefault(),
    ): Notification {
        val intent = buildAccountDetailIntent(context, alert.accountId)
        val pendingIntent =
            PendingIntent.getActivity(
                context,
                alert.id.hashCode(),
                intent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
            )
        val copy = formatNotificationCopy(alert, now, zoneId)
        val publicNotification =
            NotificationCompat
                .Builder(context, CHANNEL_ID)
                .setSmallIcon(android.R.drawable.ic_dialog_info)
                .setContentTitle("OpenUsage")
                .setContentText("Alerta de cota disponível")
                .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
                .build()

        return NotificationCompat
            .Builder(context, CHANNEL_ID)
            .setSmallIcon(android.R.drawable.ic_dialog_info)
            .setContentTitle(copy.title)
            .setContentText(copy.body)
            .setStyle(NotificationCompat.BigTextStyle().bigText(copy.summaryLine))
            .setPriority(
                if (!alert.isReset && alert.band != null && alert.band.remainingPercent <= 20) {
                    NotificationCompat.PRIORITY_HIGH
                } else {
                    NotificationCompat.PRIORITY_DEFAULT
                },
            ).setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPublicVersion(publicNotification)
            .setAutoCancel(true)
            .setContentIntent(pendingIntent)
            .build()
    }

    fun postAlerts(
        context: Context,
        alerts: List<LocalAlertRecord>,
        now: Instant = Instant.now(),
        zoneId: ZoneId = ZoneId.systemDefault(),
    ) {
        if (alerts.isEmpty() || !hasPermission(context)) return
        ensureChannel(context)
        val manager = context.getSystemService(NotificationManager::class.java) ?: return

        for (alert in alerts) {
            val notification = buildNotification(context, alert, now, zoneId)
            manager.notify(alert.id.hashCode(), notification)
        }
    }
}
