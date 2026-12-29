package com.openusage.mobile.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import java.io.IOException

/** Sends a request and turns the provider's answer into JSON or a friendly, account-specific error. */
class ProviderApi(
    private val http: HttpClient,
) {
    fun get(
        url: String,
        token: String? = null,
        headers: Map<String, String> = emptyMap(),
        cancellation: HttpCancellation? = null,
    ): JsonElement = send("GET", url, token, headers, cancellation = cancellation)

    fun postJson(
        url: String,
        body: JsonElement,
        token: String? = null,
        headers: Map<String, String> = emptyMap(),
        allowOAuthError: Boolean = false,
        cancellation: HttpCancellation? = null,
    ): JsonElement =
        send(
            "POST",
            url,
            token,
            headers + ("Content-Type" to "application/json"),
            body.toString(),
            allowOAuthError,
            cancellation,
        )

    fun postForm(
        url: String,
        fields: Map<String, String>,
        headers: Map<String, String> = emptyMap(),
        allowOAuthError: Boolean = false,
        cancellation: HttpCancellation? = null,
    ): JsonElement =
        send(
            "POST",
            url,
            null,
            headers + ("Content-Type" to "application/x-www-form-urlencoded"),
            formBody(fields),
            allowOAuthError,
            cancellation,
        )

    private fun send(
        method: String,
        url: String,
        token: String?,
        headers: Map<String, String>,
        body: String? = null,
        allowOAuthError: Boolean = false,
        cancellation: HttpCancellation? = null,
    ): JsonElement {
        val all =
            buildMap {
                putAll(headers)
                if (token != null) put("Authorization", "Bearer $token")
            }
        val response =
            try {
                http.send(HttpRequest(method, url, all, body), cancellation)
            } catch (error: IOException) {
                // Only fixed labels are displayed. Exception messages can contain sensitive URLs.
                val step =
                    when {
                        url.endsWith("/deviceauth/usercode") || url.endsWith("/device/code") -> "Solicitar código"
                        url.endsWith("/deviceauth/token") || url.endsWith("/device/token") -> "Verificar aprovação"
                        url.endsWith("/token") -> "Obter acesso"
                        url.contains("/userinfo") || url.endsWith("/profile") -> "Ler perfil"
                        else -> "Consultar uso"
                    }
                val reason =
                    when (error) {
                        is java.net.UnknownHostException -> "Falha de DNS. Confira a rede e o DNS privado."
                        is java.net.SocketTimeoutException -> "A conexão demorou demais. Tente de novo."
                        is javax.net.ssl.SSLException -> "Falha na conexão segura. Confira a data e a hora do aparelho."
                        is java.net.ConnectException -> "Não foi possível conectar ao servidor. Tente outra rede."
                        is java.net.SocketException -> "Conexão interrompida. Tente de novo."
                        else -> "Falha ao receber a resposta (${error.javaClass.simpleName})."
                    }
                throw ProviderException("$step · $reason")
            }
        val oauthError = allowOAuthError && response.status in setOf(400, 401, 403, 404)
        if (response.status !in 200..299 && !oauthError) {
            throw ProviderException(
                when (response.status) {
                    401 -> "Sessão expirada. Entre de novo para atualizar esta conta."
                    403 -> "O provedor negou o acesso. Confira o plano e as permissões da conta."
                    429 -> "O provedor está limitando as consultas. Tente mais tarde."
                    else -> "O provedor respondeu HTTP ${response.status}. Tente mais tarde."
                },
                response.status,
                if (response.status == 400) runCatching { parseJson(response.body)["error"].text() }.getOrNull() else null,
            )
        }
        if (response.body.isBlank()) {
            if (response.status == 202 ||
                oauthError
            ) {
                return JsonObject(
                    mapOf(
                        "_status" to kotlinx.serialization.json.JsonPrimitive(response.status),
                    ),
                )
            }
            throw ProviderException("O provedor devolveu uma resposta vazia.", response.status)
        }
        val json = parseJson(response.body)
        if (oauthError && json is JsonObject) {
            return JsonObject(json + ("_status" to kotlinx.serialization.json.JsonPrimitive(response.status)))
        }
        return json
    }
}
