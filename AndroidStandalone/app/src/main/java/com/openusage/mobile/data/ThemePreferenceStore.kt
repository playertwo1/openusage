package com.openusage.mobile.data

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

enum class MobileThemeMode(
    val storageKey: String,
    val label: String,
) {
    OLED("oled", "OLED Preto"),
    GRAPHITE("graphite", "Grafite Suave"),
    LIGHT("light", "Claro"),
    ;

    companion object {
        fun fromKey(key: String?): MobileThemeMode = entries.firstOrNull { it.storageKey == key } ?: OLED
    }
}

/** Stores the user's selected visual theme (OLED, Soft Graphite, or Light). */
class ThemePreferenceStore(
    context: Context,
) {
    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
    private val state = MutableStateFlow(MobileThemeMode.fromKey(prefs.getString(KEY_THEME, null)))
    val mode: StateFlow<MobileThemeMode> = state.asStateFlow()

    fun setMode(mode: MobileThemeMode) {
        prefs.edit { putString(KEY_THEME, mode.storageKey) }
        state.value = mode
    }

    companion object {
        private const val PREFS_NAME = "openusage_theme"
        private const val KEY_THEME = "theme_mode"
    }
}
