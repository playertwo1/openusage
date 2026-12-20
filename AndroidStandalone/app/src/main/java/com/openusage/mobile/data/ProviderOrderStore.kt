package com.openusage.mobile.data

import android.content.Context
import android.content.SharedPreferences
import android.util.Log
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

/** Persists the user's provider order (provider enum names, first on top). */
class ProviderOrderStore(
    context: Context,
    ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val scope: CoroutineScope = CoroutineScope(SupervisorJob() + ioDispatcher),
) {
    private val appContext = context.applicationContext
    private val prefs: SharedPreferences by lazy {
        appContext.getSharedPreferences("display", Context.MODE_PRIVATE)
    }
    private val lock = Any()
    private var hasLocalSave = false
    private val pendingOrder = Channel<List<String>>(Channel.CONFLATED)

    private val state = MutableStateFlow<List<String>>(emptyList())
    val order: StateFlow<List<String>> = state.asStateFlow()

    private val hydrationJob: Job

    init {
        hydrationJob = scope.launch {
            val loaded = load()
            synchronized(lock) {
                if (!hasLocalSave) {
                    state.value = loaded
                }
            }
        }
        scope.launch {
            for (next in pendingOrder) {
                try {
                    prefs.edit().putString(KEY, next.joinToString(",")).apply()
                } catch (e: CancellationException) {
                    throw e
                } catch (e: Exception) {
                    Log.w(TAG, "Failed to persist provider order", e)
                }
            }
        }
    }

    suspend fun ensureLoaded() {
        hydrationJob.join()
    }

    fun save(order: List<String>) {
        synchronized(lock) {
            hasLocalSave = true
            state.value = order
        }
        pendingOrder.trySend(order)
    }

    private fun load(): List<String> = prefs.getString(KEY, null)?.split(',')?.filter(String::isNotBlank).orEmpty()

    private companion object {
        const val TAG = "ProviderOrderStore"
        const val KEY = "provider_order"
    }
}
