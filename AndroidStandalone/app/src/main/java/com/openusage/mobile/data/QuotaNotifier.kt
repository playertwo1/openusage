package com.openusage.mobile.data

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.openusage.mobile.MainActivity
import com.openusage.mobile.R
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.QuotaAlert
import com.openusage.mobile.core.WeeklyRenewalReminder
import com.openusage.mobile.ui.metricLabel
import com.openusage.mobile.ui.resetText

/** Posts account-specific quota and weekly renewal notifications. */
class QuotaNotifier(private val context: Context) {
    init {
        val channel = NotificationChannel(CHANNEL, "Alertas de cota", NotificationManager.IMPORTANCE_DEFAULT).apply {
            description = "Avisa sobre cotas restantes e renovações semanais."
            lockscreenVisibility = android.app.Notification.VISIBILITY_PRIVATE
        }
        context.getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    fun post(account: Account, alerts: List<QuotaAlert>) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return
        val open = PendingIntent.getActivity(
            context, 0,
            Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val now = System.currentTimeMillis()
        alerts.forEach { alert ->
            val title = "${account.provider.displayName} · ${metricLabel(alert.metric.label)}: restam ${alert.threshold}%"
            val reset = resetText(alert.metric.resetsAtMillis, now)
            val body = listOfNotNull(account.label, reset?.replaceFirstChar { it.uppercase() }).joinToString(" · ")
            val notification = NotificationCompat.Builder(context, CHANNEL)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(title)
                .setContentText(body)
                .setContentIntent(open)
                .setAutoCancel(true)
                .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
                .setPublicVersion(
                    NotificationCompat.Builder(context, CHANNEL)
                        .setSmallIcon(R.drawable.ic_notification)
                        .setContentTitle("Alerta de cota")
                        .build(),
                )
                .build()
            try {
                NotificationManagerCompat.from(context).notify((account.id + alert.metric.label + alert.threshold).hashCode(), notification)
            } catch (_: SecurityException) {
                // Permission revoked between the check and the post.
            }
        }
    }

    fun postWeeklyRenewals(account: Account, reminders: List<WeeklyRenewalReminder>) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return
        reminders.forEach { reminder ->
            val lead = if (reminder.hoursBeforeReset >= 24) "2 dias" else "1 dia"
            val title = "${account.provider.displayName} · renovação semanal em $lead"
            val body = listOf(account.label, metricLabel(reminder.metric.label)).joinToString(" · ")
            notify((account.id + reminder.metric.label + reminder.resetsAtMillis + reminder.hoursBeforeReset).hashCode(), title, body)
        }
    }

    private fun notify(id: Int, title: String, body: String) {
        val open = PendingIntent.getActivity(
            context, 0,
            Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val notification = NotificationCompat.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(title)
            .setContentText(body)
            .setContentIntent(open)
            .setAutoCancel(true)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setPublicVersion(NotificationCompat.Builder(context, CHANNEL).setSmallIcon(R.drawable.ic_notification).setContentTitle("Lembrete de renovação semanal").build())
            .build()
        try {
            NotificationManagerCompat.from(context).notify(id, notification)
        } catch (_: SecurityException) {
            // Permission revoked between the check and the post.
        }
    }

    private companion object {
        const val CHANNEL = "quota"
    }
}
