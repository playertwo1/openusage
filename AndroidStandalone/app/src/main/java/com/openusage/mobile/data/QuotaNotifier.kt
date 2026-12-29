package com.openusage.mobile.data

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import com.openusage.mobile.MainActivity
import com.openusage.mobile.R
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.QuotaAlert
import com.openusage.mobile.core.WeeklyRenewalReminder
import com.openusage.mobile.core.WeeklyRenewals
import com.openusage.mobile.ui.metricLabel
import com.openusage.mobile.ui.resetText

sealed interface TestNotificationResult {
    data object Sent : TestNotificationResult

    data object Blocked : TestNotificationResult

    data object SecurityFailure : TestNotificationResult
}

/** Posts account-specific quota and weekly renewal notifications, filtered by the user's settings. */
class QuotaNotifier(
    private val context: Context,
    private val settings: NotificationSettingsStore,
    private val dispatchNotification: ((Int, android.app.Notification) -> Unit)? = null,
) {
    init {
        val channel =
            NotificationChannel(CHANNEL, "Alertas de cota", NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Avisa sobre cotas restantes e renovações semanais."
                lockscreenVisibility = android.app.Notification.VISIBILITY_PRIVATE
            }
        context.getSystemService(NotificationManager::class.java).createNotificationChannel(channel)
    }

    /** True when Android lets the app post: permission granted (Android 13+) and notifications not turned off. */
    fun systemAllows(): Boolean {
        val granted =
            Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
                ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) ==
                PackageManager.PERMISSION_GRANTED
        val manager = context.getSystemService(NotificationManager::class.java)
        val channelOn = manager.getNotificationChannel(CHANNEL)?.importance != NotificationManager.IMPORTANCE_NONE
        return granted && NotificationManagerCompat.from(context).areNotificationsEnabled() && channelOn
    }

    fun post(
        account: Account,
        alerts: List<QuotaAlert>,
    ) {
        val prefs = settings.current
        if (!prefs.enabled) return
        val now = System.currentTimeMillis()
        alerts
            .filter { it.threshold in prefs.thresholds }
            .filter { if (WeeklyRenewals.isWeekly(it.metric.label)) prefs.weekly else prefs.fiveHour }
            .forEach { alert ->
                val title = "${account.provider.displayName} · ${metricLabel(
                    alert.metric.label,
                )}: restam ${alert.threshold}%"
                val reset = resetText(alert.metric.resetsAtMillis, now)
                val body = listOfNotNull(account.label, reset?.replaceFirstChar { it.uppercase() }).joinToString(" · ")
                notify((account.id + alert.metric.label + alert.threshold).hashCode(), title, body, "Alerta de cota")
            }
    }

    fun postWeeklyRenewals(
        account: Account,
        reminders: List<WeeklyRenewalReminder>,
    ) {
        val prefs = settings.current
        if (!prefs.enabled) return
        reminders
            .filter { if (it.hoursBeforeReset >= 48) prefs.renewal48h else prefs.renewal24h }
            .forEach { reminder ->
                val lead = if (reminder.hoursBeforeReset >= 48) "2 dias" else "1 dia"
                val title = "${account.provider.displayName} · renovação semanal em $lead"
                val body = listOf(account.label, metricLabel(reminder.metric.label)).joinToString(" · ")
                notify(
                    (account.id + reminder.metric.label + reminder.resetsAtMillis + reminder.hoursBeforeReset)
                        .hashCode(),
                    title,
                    body,
                    "Lembrete de renovação semanal",
                )
            }
    }

    /** Lets the user check from Settings that notifications reach the phone. */
    fun postTest(): Boolean = postTestResult() == TestNotificationResult.Sent

    /** Posts a test notification and returns a typed outcome for inline Settings feedback. */
    fun postTestResult(): TestNotificationResult = notifyResult(TEST_ID, "OpenUsage", "As notificações estão funcionando.", "OpenUsage")

    private fun notify(
        id: Int,
        title: String,
        body: String,
        publicTitle: String,
    ): Boolean = notifyResult(id, title, body, publicTitle) == TestNotificationResult.Sent

    private fun notifyResult(
        id: Int,
        title: String,
        body: String,
        publicTitle: String,
    ): TestNotificationResult {
        if (!systemAllows()) return TestNotificationResult.Blocked
        val open =
            PendingIntent.getActivity(
                context,
                0,
                Intent(context, MainActivity::class.java).addFlags(
                    Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP,
                ),
                PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
            )
        val notification =
            NotificationCompat
                .Builder(context, CHANNEL)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(title)
                .setContentText(body)
                .setContentIntent(open)
                .setAutoCancel(true)
                .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
                .setPublicVersion(
                    NotificationCompat
                        .Builder(
                            context,
                            CHANNEL,
                        ).setSmallIcon(R.drawable.ic_notification)
                        .setContentTitle(publicTitle)
                        .build(),
                ).build()
        return try {
            if (dispatchNotification != null) {
                dispatchNotification.invoke(id, notification)
            } else {
                NotificationManagerCompat.from(context).notify(id, notification)
            }
            TestNotificationResult.Sent
        } catch (error: SecurityException) {
            Log.w(TAG, "Notification permission was revoked before posting", error)
            TestNotificationResult.SecurityFailure
        }
    }

    companion object {
        const val CHANNEL = "quota"
        private const val TEST_ID = 1
        private const val TAG = "OpenUsageMobile"
    }
}
