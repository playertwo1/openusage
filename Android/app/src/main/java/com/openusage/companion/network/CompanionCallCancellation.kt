package com.openusage.companion.network

import kotlinx.coroutines.CancellationException

/**
 * Thread-safe cooperative cancellation token for blocking JDK socket and HttpURLConnection calls.
 */
class CompanionCallCancellation {
    private val lock = Any()

    @Volatile
    private var cancelled = false
    private var callbacks: MutableList<() -> Unit>? = null

    val isCancelled: Boolean
        get() = cancelled

    fun cancel() {
        val toRun: List<() -> Unit>
        synchronized(lock) {
            if (cancelled) return
            cancelled = true
            toRun = callbacks?.toList().orEmpty()
            callbacks = null
        }
        for (action in toRun) {
            runCatching { action() }
        }
    }

    fun onCancel(action: () -> Unit): () -> Unit {
        var runNow = false
        synchronized(lock) {
            if (cancelled) {
                runNow = true
            } else {
                val list = callbacks ?: mutableListOf<() -> Unit>().also { callbacks = it }
                list.add(action)
            }
        }
        if (runNow) {
            runCatching { action() }
            return {}
        }
        return {
            synchronized(lock) {
                callbacks?.remove(action)
            }
        }
    }

    fun throwIfCancelled() {
        if (cancelled) throw CancellationException("Cancelled")
    }
}
