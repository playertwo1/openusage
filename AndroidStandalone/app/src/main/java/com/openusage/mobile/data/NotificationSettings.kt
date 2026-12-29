package com.openusage.mobile.data

import android.content.Context
import androidx.core.content.edit
import com.openusage.mobile.core.QuotaAlerts
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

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
) {
    private val prefs = context.getSharedPreferences("notification_settings", Context.MODE_PRIVATE)
    private val state = MutableStateFlow(load())
    val settings: StateFlow<NotificationSettings> = state.asStateFlow()

    val current: NotificationSettings get() = state.value

    fun update(change: (NotificationSettings) -> NotificationSettings) {
        val next = change(state.value)
        prefs.edit {
            putBoolean(ENABLED, next.enabled)
            putBoolean(FIVE_HOUR, next.fiveHour)
            putBoolean(WEEKLY, next.weekly)
            putStringSet(THRESHOLDS, next.thresholds.map(Int::toString).toSet())
            putBoolean(RENEWAL_48, next.renewal48h)
            putBoolean(RENEWAL_24, next.renewal24h)
        }
        state.value = next
    }

    /** The automatic permission prompt is shown once per install; Settings can ask again. */
    var permissionPromptShown: Boolean
        get() = prefs.getBoolean(PROMPT_SHOWN, false)
        set(value) {
            prefs.edit { putBoolean(PROMPT_SHOWN, value) }
        }

    private fun load(): NotificationSettings {
        val defaults = NotificationSettings()
        return NotificationSettings(
            enabled = prefs.getBoolean(ENABLED, defaults.enabled),
            fiveHour = prefs.getBoolean(FIVE_HOUR, defaults.fiveHour),
            weekly = prefs.getBoolean(WEEKLY, defaults.weekly),
            thresholds =
                prefs
                    .getStringSet(THRESHOLDS, null)
                    ?.mapNotNull(String::toIntOrNull)
                    ?.filter { it in QuotaAlerts.thresholds }
                    ?.toSet()
                    ?: defaults.thresholds,
            renewal48h = prefs.getBoolean(RENEWAL_48, defaults.renewal48h),
            renewal24h = prefs.getBoolean(RENEWAL_24, defaults.renewal24h),
        )
    }

    private companion object {
        const val ENABLED = "enabled"
        const val FIVE_HOUR = "five_hour"
        const val WEEKLY = "weekly"
        const val THRESHOLDS = "thresholds"
        const val RENEWAL_48 = "renewal_48h"
        const val RENEWAL_24 = "renewal_24h"
        const val PROMPT_SHOWN = "permission_prompt_shown"
    }
}
