package com.openusage.mobile

import android.app.Application
import android.util.Log
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.NetworkType
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import com.openusage.mobile.core.AccountRepository
import com.openusage.mobile.core.JdkHttpClient
import com.openusage.mobile.core.ProviderApi
import com.openusage.mobile.core.ProviderLogin
import com.openusage.mobile.core.UsageService
import com.openusage.mobile.data.KeystoreSecretStore
import com.openusage.mobile.data.NotificationSettingsStore
import com.openusage.mobile.data.ProviderOrderStore
import com.openusage.mobile.data.QuotaNotifier
import com.openusage.mobile.data.RefreshWorker
import com.openusage.mobile.data.WeeklyRenewalWorker
import java.util.concurrent.TimeUnit

class MobileApp : Application() {
    lateinit var login: ProviderLogin
        private set
    lateinit var repository: AccountRepository
        private set
    lateinit var notificationSettings: NotificationSettingsStore
        private set
    lateinit var notifier: QuotaNotifier
        private set
    lateinit var providerOrder: ProviderOrderStore
        private set

    override fun onCreate() {
        super.onCreate()
        val api = ProviderApi(JdkHttpClient())
        login = ProviderLogin(api)
        // Never logs credentials or response bodies: core only passes provider names and status codes here.
        notificationSettings = NotificationSettingsStore(this)
        providerOrder = ProviderOrderStore(this)
        notifier = QuotaNotifier(this, notificationSettings)
        repository = AccountRepository(
            KeystoreSecretStore(this),
            login,
            UsageService(api),
            log = { message, error -> Log.w(TAG, message, error) },
            onAlerts = notifier::post,
            onWeeklyRenewals = notifier::postWeeklyRenewals,
        )
        scheduleRefresh()
        scheduleWeeklyRenewals()
    }

    private fun scheduleRefresh() {
        val request = PeriodicWorkRequestBuilder<RefreshWorker>(30, TimeUnit.MINUTES)
            .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .build()
        WorkManager.getInstance(this).enqueueUniquePeriodicWork("refresh", ExistingPeriodicWorkPolicy.KEEP, request)
    }

    private fun scheduleWeeklyRenewals() {
        val request = PeriodicWorkRequestBuilder<WeeklyRenewalWorker>(1, TimeUnit.HOURS).build()
        WorkManager.getInstance(this).enqueueUniquePeriodicWork("weekly-renewals", ExistingPeriodicWorkPolicy.KEEP, request)
    }

    companion object {
        const val TAG = "OpenUsageMobile"
    }
}
