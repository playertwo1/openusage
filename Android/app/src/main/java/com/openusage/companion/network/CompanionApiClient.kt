package com.openusage.companion.network

import org.json.JSONObject
import java.io.ByteArrayOutputStream
import java.io.InputStream
import java.net.HttpURLConnection
import java.net.URI
import java.net.URL
import javax.net.ssl.HttpsURLConnection

data class HttpResponseData(
    val statusCode: Int,
    val body: String,
    val redirected: Boolean = false,
)

interface CompanionTransport {
    fun execute(
        method: String,
        url: String,
        bearerToken: String? = null,
        jsonBody: String? = null,
    ): HttpResponseData
}

/**
 * System-trusted HTTPS transport with redirects disabled, short timeouts, and a 256 KiB cap.
 * Never falls back to HTTP, never bypasses TLS certificates, and never sends tokens in URLs.
 */
class StrictHttpsTransport(
    private val connectTimeoutMs: Int = 8_000,
    private val readTimeoutMs: Int = 8_000,
    private val allowLoopbackHttpForTests: Boolean = false,
) : CompanionTransport {

    override fun execute(
        method: String,
        url: String,
        bearerToken: String?,
        jsonBody: String?,
    ): HttpResponseData {
        val parsed = URI(url)
        val isHttps = parsed.scheme.equals("https", ignoreCase = true)
        val isTestLoopback = allowLoopbackHttpForTests &&
            parsed.scheme.equals("http", ignoreCase = true) &&
            (parsed.host == "127.0.0.1" || parsed.host == "localhost")
        require(isHttps || isTestLoopback) { "Apenas HTTPS é permitido." }

        val conn = (URL(url).openConnection() as HttpURLConnection).apply {
            if (this is HttpsURLConnection) {
                // Keep default system SSLSocketFactory and HostnameVerifier.
            }
            requestMethod = method
            instanceFollowRedirects = false
            useCaches = false
            connectTimeout = connectTimeoutMs
            readTimeout = readTimeoutMs
            setRequestProperty("Accept", "application/json")
            setRequestProperty("Cache-Control", "no-store")
            if (bearerToken != null) {
                setRequestProperty("Authorization", "Bearer $bearerToken")
            }
            if (jsonBody != null) {
                doOutput = true
                setRequestProperty("Content-Type", "application/json; charset=utf-8")
            }
        }

        try {
            if (jsonBody != null) {
                conn.outputStream.use { out ->
                    out.write(jsonBody.toByteArray(Charsets.UTF_8))
                }
            }
            val code = conn.responseCode
            if (code in 300..399) {
                return HttpResponseData(code, "", redirected = true)
            }
            val stream: InputStream? = if (code in 200..299) conn.inputStream else conn.errorStream
            val body = stream?.use { readCappedUtf8(it) }.orEmpty()
            return HttpResponseData(code, body, redirected = false)
        } finally {
            conn.disconnect()
        }
    }

    private fun readCappedUtf8(input: InputStream): String {
        val buffer = ByteArray(8192)
        val out = ByteArrayOutputStream()
        var total = 0
        while (true) {
            val read = input.read(buffer)
            if (read <= 0) break
            total += read
            if (total > MAX_RESPONSE_BYTES) {
                throw PayloadTooLargeException()
            }
            out.write(buffer, 0, read)
        }
        return out.toString(Charsets.UTF_8.name())
    }

    class PayloadTooLargeException : IllegalStateException("Resposta acima de 256 KiB.")

    companion object {
        const val MAX_RESPONSE_BYTES = 256 * 1024
    }
}

sealed interface PairResult {
    data class Success(val token: String) : PairResult
    data class Failed(val message: String) : PairResult
}

sealed interface RemoteSnapshotResult {
    data class Success(val rawJson: String) : RemoteSnapshotResult
    data object Unauthorized : RemoteSnapshotResult
    data object WarmingUp : RemoteSnapshotResult
    data class Error(val message: String) : RemoteSnapshotResult
}

class CompanionApiClient(
    private val transport: CompanionTransport = StrictHttpsTransport(),
) {
    fun validateHostUrl(rawUrl: String): String? {
        val trimmed = rawUrl.trim().trimEnd('/')
        val uri = runCatching { URI(trimmed) }.getOrNull() ?: return null
        if (!uri.scheme.equals("https", ignoreCase = true)) return null
        if (uri.host.isNullOrBlank() || !uri.userInfo.isNullOrBlank()) return null
        if (!uri.rawQuery.isNullOrBlank() || !uri.rawFragment.isNullOrBlank()) return null
        return trimmed
    }

    fun pair(hostUrl: String, code: String): PairResult {
        val payload = JSONObject().put("code", code.trim()).toString()
        val response = try {
            transport.execute("POST", "$hostUrl/companion/v1/pair", jsonBody = payload)
        } catch (_: StrictHttpsTransport.PayloadTooLargeException) {
            return PairResult.Failed("Resposta do PC excedeu 256 KiB.")
        } catch (_: Exception) {
            return PairResult.Failed("Não foi possível alcançar o PC pela rede Tailscale.")
        }

        if (response.redirected) {
            return PairResult.Failed("Redirecionamento bloqueado por segurança.")
        }
        return when (response.statusCode) {
            200 -> {
                val token = runCatching { JSONObject(response.body).optString("token", "") }.getOrDefault("")
                if (token.length < 16) {
                    PairResult.Failed("Credencial de pareamento inválida.")
                } else {
                    PairResult.Success(token)
                }
            }
            401 -> PairResult.Failed("Código inválido ou expirado.")
            429 -> PairResult.Failed("Muitas tentativas. Gere um novo código no Windows.")
            404 -> PairResult.Failed("Compartilhamento desligado no OpenUsage Windows.")
            else -> PairResult.Failed("Erro ao parear (HTTP ${response.statusCode}).")
        }
    }

    fun fetchSnapshot(hostUrl: String, token: String): RemoteSnapshotResult {
        val response = try {
            transport.execute("GET", "$hostUrl/companion/v1/snapshot", bearerToken = token)
        } catch (_: StrictHttpsTransport.PayloadTooLargeException) {
            return RemoteSnapshotResult.Error("Resposta acima de 256 KiB.")
        } catch (_: Exception) {
            return RemoteSnapshotResult.Error("PC indisponível na rede Tailscale.")
        }

        if (response.redirected) {
            return RemoteSnapshotResult.Error("Redirecionamento bloqueado.")
        }
        return when (response.statusCode) {
            200 -> RemoteSnapshotResult.Success(response.body)
            401 -> RemoteSnapshotResult.Unauthorized
            503 -> RemoteSnapshotResult.WarmingUp
            else -> RemoteSnapshotResult.Error("Erro ao consultar o PC (HTTP ${response.statusCode}).")
        }
    }
}
