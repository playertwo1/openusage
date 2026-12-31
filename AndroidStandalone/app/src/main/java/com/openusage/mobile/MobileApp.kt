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
import com.openusage.mobile.core.SecretStore
import com.openusage.mobile.core.UsageService
import com.openusage.mobile.data.KeystoreSecretStore
import com.openusage.mobile.data.NotificationSettingsStore
import com.openusage.mobile.data.ProviderOrderStore
import com.openusage.mobile.data.QuotaNotifier
import com.openusage.mobile.data.RefreshWorker
import com.openusage.mobile.data.ThemePreferenceStore
import com.openusage.mobile.data.WeeklyRenewalWorker
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import java.util.concurrent.TimeUnit

class MobileApp : Application() {
    private val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    lateinit var login: ProviderLogin
        private set
    lateinit var pendingSignIn: SecretStore
        private set
    lateinit var repository: AccountRepository
        private set
    lateinit var notificationSettings: NotificationSettingsStore
        private set
    lateinit var notifier: QuotaNotifier
        private set
    lateinit var providerOrder: ProviderOrderStore
        private set
    lateinit var themePreference: ThemePreferenceStore
        private set

    override fun onCreate() {
        super.onCreate()
        val api = ProviderApi(JdkHttpClient())
        login = ProviderLogin(api)
        pendingSignIn = KeystoreSecretStore(this, "pending-sign-in.bin")
        // Never logs credentials or response bodies: core only passes provider names and status codes here.
        notificationSettings = NotificationSettingsStore(this)
        providerOrder = ProviderOrderStore(this)
        themePreference = ThemePreferenceStore(this)
        notifier = QuotaNotifier(this, notificationSettings)
        repository =
            AccountRepository(
                KeystoreSecretStore(this),
                login,
                UsageService(api),
                log = { message, error -> Log.w(TAG, message, error) },
                onAlerts = notifier::post,
                onWeeklyRenewals = notifier::postWeeklyRenewals,
                onAccountCountChanged = { count -> syncBackgroundWorkers(count > 0) },
            )
        appScope.launch {
            repository.ensureLoaded()
            syncBackgroundWorkers(repository.accounts.value.isNotEmpty())
        }
    }

    private fun syncBackgroundWorkers(hasAccounts: Boolean) {
        val workManager = WorkManager.getInstance(this)
        if (hasAccounts) {
            val refreshRequest =
                PeriodicWorkRequestBuilder<RefreshWorker>(30, TimeUnit.MINUTES)
                    .setConstraints(Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
                    .build()
            workManager.enqueueUniquePeriodicWork(REFRESH_WORK_NAME, ExistingPeriodicWorkPolicy.KEEP, refreshRequest)

            val renewalRequest = PeriodicWorkRequestBuilder<WeeklyRenewalWorker>(1, TimeUnit.HOURS).build()
            workManager.enqueueUniquePeriodicWork(
                WEEKLY_RENEWALS_WORK_NAME,
                ExistingPeriodicWorkPolicy.KEEP,
                renewalRequest,
            )
        } else {
            workManager.cancelUniqueWork(REFRESH_WORK_NAME)
            workManager.cancelUniqueWork(WEEKLY_RENEWALS_WORK_NAME)
        }
    }

    companion object {
        const val TAG = "OpenUsageMobile"
        private const val REFRESH_WORK_NAME = "refresh"
        private const val WEEKLY_RENEWALS_WORK_NAME = "weekly-renewals"
    }
}
