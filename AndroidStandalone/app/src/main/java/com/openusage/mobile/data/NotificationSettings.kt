package com.openusage.mobile.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
import com.openusage.mobile.core.QuotaAlerts
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch

/** What the user wants to be notified about. Everything starts on. */
data class NotificationSettings(
    val enabled: Boolean = true,
    val fiveHour: Boolean = true,
    val weekly: Boolean = true,
    val thresholds: Set<Int> = QuotaAlerts.thresholds.toSet(),
    val renewal48h: Boolean = true,
    val renewal24h: Boolean = true,
)

/** Persists [NotificationSettings] in the app's private preferences. */
class NotificationSettingsStore(
    context: Context,
    ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val scope: CoroutineScope = CoroutineScope(SupervisorJob() + ioDispatcher),
) {
    private val appContext = context.applicationContext
    private val prefs: SharedPreferences by lazy {
        appContext.getSharedPreferences("notification_settings", Context.MODE_PRIVATE)
    }
    private val lock = Any()
    private var hasLocalSettingsUpdate = false
    private var promptShownCache: Boolean? = null
    private val pendingSettings = Channel<NotificationSettings>(Channel.CONFLATED)
    private val pendingPromptShown = Channel<Boolean>(Channel.CONFLATED)

    private val state = MutableStateFlow(NotificationSettings())
    val settings: StateFlow<NotificationSettings> = state.asStateFlow()

    val current: NotificationSettings get() = state.value

    private val hydrationJob: Job

    init {
        hydrationJob = scope.launch {
            val loadedSettings = load()
            val loadedPromptShown = prefs.getBoolean(PROMPT_SHOWN, false)
            synchronized(lock) {
                if (!hasLocalSettingsUpdate) {
                    state.value = loadedSettings
                }
                if (promptShownCache == null) {
                    promptShownCache = loadedPromptShown
                }
            }
        }
        scope.launch {
            for (next in pendingSettings) {
                try {
                    prefs.edit()
                        .putBoolean(ENABLED, next.enabled)
                        .putBoolean(FIVE_HOUR, next.fiveHour)
                        .putBoolean(WEEKLY, next.weekly)
                        .putStringSet(THRESHOLDS, next.thresholds.map(Int::toString).toSet())
                        .putBoolean(RENEWAL_48, next.renewal48h)
                        .putBoolean(RENEWAL_24, next.renewal24h)
                        .apply()
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to persist notification settings", e)
                }
            }
        }
        scope.launch {
            for (shown in pendingPromptShown) {
                try {
                    prefs.edit().putBoolean(PROMPT_SHOWN, shown).apply()
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to persist notification prompt state", e)
                }
            }
        }
    }

    suspend fun ensureLoaded() {
        hydrationJob.join()
    }

    fun update(change: (NotificationSettings) -> NotificationSettings) {
        val next = synchronized(lock) {
            hasLocalSettingsUpdate = true
            val updated = change(state.value)
            state.value = updated
            updated
        }
        pendingSettings.trySend(next)
    }

    /** The automatic permission prompt is shown once per install; Settings can ask again. */
    var permissionPromptShown: Boolean
        get() = synchronized(lock) { promptShownCache } ?: false
        set(value) {
            synchronized(lock) {
                promptShownCache = value
            }
            pendingPromptShown.trySend(value)
        }

    suspend fun isPermissionPromptShown(): Boolean {
        ensureLoaded()
        return permissionPromptShown
    }

    private fun load(): NotificationSettings {
        val defaults = NotificationSettings()
        return NotificationSettings(
            enabled = prefs.getBoolean(ENABLED, defaults.enabled),
            fiveHour = prefs.getBoolean(FIVE_HOUR, defaults.fiveHour),
            weekly = prefs.getBoolean(WEEKLY, defaults.weekly),
            thresholds = prefs.getStringSet(THRESHOLDS, null)
                ?.mapNotNull(String::toIntOrNull)?.filter { it in QuotaAlerts.thresholds }?.toSet()
                ?: defaults.thresholds,
            renewal48h = prefs.getBoolean(RENEWAL_48, defaults.renewal48h),
            renewal24h = prefs.getBoolean(RENEWAL_24, defaults.renewal24h),
        )
    }

    private companion object {
        const val TAG = "NotificationSettings"
        const val ENABLED = "enabled"
        const val FIVE_HOUR = "five_hour"
        const val WEEKLY = "weekly"
        const val THRESHOLDS = "thresholds"
        const val RENEWAL_48 = "renewal_48h"
        const val RENEWAL_24 = "renewal_24h"
        const val PROMPT_SHOWN = "permission_prompt_shown"
    }
}
