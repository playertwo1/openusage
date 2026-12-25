package com.openusage.mobile.data

import android.content.Context
import androidx.core.content.edit
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** Persists the user's provider order (provider enum names, first on top). */
class ProviderOrderStore(
    context: Context,
) {
    private val prefs = context.getSharedPreferences("display", Context.MODE_PRIVATE)
    private val state = MutableStateFlow(load())
    val order: StateFlow<List<String>> = state.asStateFlow()

    fun save(order: List<String>) {
        prefs.edit { putString(KEY, order.joinToString(",")) }
        state.value = order
    }

    private fun load(): List<String> =
        prefs
            .getString(KEY, null)
            ?.split(',')
            ?.filter(String::isNotBlank)
            .orEmpty()

    private companion object {
        const val KEY = "provider_order"
    }
}
