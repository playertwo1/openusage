package com.openusage.mobile.core

import java.io.ByteArrayOutputStream
import java.io.IOException
import java.io.InterruptedIOException
import java.net.HttpURLConnection
import java.net.URI
import java.net.URLEncoder
import java.util.concurrent.atomic.AtomicBoolean

data class HttpRequest(
    val method: String,
    val url: String,
    val headers: Map<String, String> = emptyMap(),
    val body: String? = null,
)

data class HttpResponse(
    val status: Int,
    val body: String,
)

/** Thread-safe cancellation handle that triggers registered disconnect callbacks immediately on cancel. */
class HttpCancellation {
    private val cancelled = AtomicBoolean(false)
    private val lock = Any()
    private val callbacks = mutableListOf<() -> Unit>()

    val isCancelled: Boolean
        get() = cancelled.get()

    fun cancel() {
        if (!cancelled.compareAndSet(false, true)) return
        val snapshot =
            synchronized(lock) {
                val copy = callbacks.toList()
                callbacks.clear()
                copy
            }
        snapshot.forEach { callback -> runCatching { callback() } }
    }

    fun onCancel(callback: () -> Unit): () -> Unit {
        val invokeNow =
            synchronized(lock) {
                if (cancelled.get()) {
                    true
                } else {
                    callbacks.add(callback)
                    false
                }
            }
        if (invokeNow) {
            runCatching { callback() }
            return {}
        }
        return {
            synchronized(lock) {
                callbacks.remove(callback)
            }
        }
    }
}

/** Blocking HTTP; callers run it off the main thread. */
fun interface HttpClient {
    @Throws(IOException::class)
    fun send(request: HttpRequest): HttpResponse

    @Throws(IOException::class)
    fun send(
        request: HttpRequest,
        cancellation: HttpCancellation?,
    ): HttpResponse = send(request)
}

/** HTTPS only, no redirects, 30 s timeouts, 1 MiB response cap. */
class JdkHttpClient internal constructor(
    private val openConnection: (URI) -> HttpURLConnection,
) : HttpClient {
    constructor() : this({ it.toURL().openConnection() as HttpURLConnection })

    override fun send(request: HttpRequest): HttpResponse = send(request, null)

    override fun send(
        request: HttpRequest,
        cancellation: HttpCancellation?,
    ): HttpResponse {
        val url = URI(request.url)
        require(url.scheme == "https") { "Somente HTTPS é permitido." }
        if (cancellation?.isCancelled == true) throw InterruptedIOException("Requisição cancelada.")
        val connection = openConnection(url)
        val disconnected = AtomicBoolean(false)
        val disconnectOnce = {
            if (disconnected.compareAndSet(false, true)) {
                connection.disconnect()
            }
        }
        val unregister = cancellation?.onCancel { disconnectOnce() }
        var keepAlive = false
        try {
            if (cancellation?.isCancelled == true) throw InterruptedIOException("Requisição cancelada.")
            connection.instanceFollowRedirects = false
            connection.connectTimeout = 30_000
            connection.readTimeout = 30_000
            connection.requestMethod = request.method
            connection.setRequestProperty("User-Agent", "OpenUsage")
            connection.setRequestProperty("Accept", "application/json")
            request.headers.forEach { (key, value) -> connection.setRequestProperty(key, value) }
            if (request.body != null) {
                connection.doOutput = true
                connection.outputStream.use { it.write(request.body.toByteArray(Charsets.UTF_8)) }
            }
            val status = connection.responseCode
            val stream = if (status >= 400) connection.errorStream else connection.inputStream
            val body =
                stream?.use { input ->
                    val out = ByteArrayOutputStream()
                    val buffer = ByteArray(8192)
                    while (true) {
                        if (cancellation?.isCancelled == true) throw InterruptedIOException("Requisição cancelada.")
                        val read = input.read(buffer)
                        if (read < 0) break
                        out.write(buffer, 0, read)
                        if (out.size() > MAX_BYTES) throw IOException("Resposta grande demais.")
                    }
                    out.toString(Charsets.UTF_8.name())
                } ?: ""
            if (cancellation?.isCancelled == true) throw InterruptedIOException("Requisição cancelada.")
            keepAlive = true
            return HttpResponse(status, body)
        } finally {
            unregister?.invoke()
            if (!keepAlive || cancellation?.isCancelled == true) disconnectOnce()
        }
    }

    private companion object {
        const val MAX_BYTES = 1 shl 20
    }
}

internal fun formBody(fields: Map<String, String>): String = fields.entries.sortedBy { it.key }.joinToString("&") { "${encode(it.key)}=${encode(it.value)}" }

internal fun encode(value: String): String = URLEncoder.encode(value, Charsets.UTF_8.name()).replace("+", "%20")

internal fun queryUrl(
    base: String,
    values: Map<String, String>,
): String = base + "?" + values.entries.joinToString("&") { "${encode(it.key)}=${encode(it.value)}" }

/** Parses `a=1&b=2`. Duplicate keys are refused so a crafted callback can't smuggle a second state. */
internal fun parseQuery(query: String?): Map<String, String> {
    val values = linkedMapOf<String, String>()
    query.orEmpty().removePrefix("?").split('&').filter { it.isNotEmpty() }.forEach { field ->
        val parts = field.split('=', limit = 2)
        val key = java.net.URLDecoder.decode(parts[0], Charsets.UTF_8.name())
        val value = if (parts.size == 2) java.net.URLDecoder.decode(parts[1], Charsets.UTF_8.name()) else ""
        if (values.put(key, value) != null) throw ProviderException("A resposta do login tem campos duplicados.")
    }
    return values
}
