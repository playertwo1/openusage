package com.openusage.mobile.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import java.io.IOException

/** Sends a request and turns the provider's answer into JSON or a friendly, account-specific error. */
class ProviderApi(private val http: HttpClient) {
    fun get(url: String, token: String? = null, headers: Map<String, String> = emptyMap()): JsonElement =
        send("GET", url, token, headers)

    fun postJson(
        url: String,
        body: JsonElement,
        token: String? = null,
        headers: Map<String, String> = emptyMap(),
        allowOAuthError: Boolean = false,
    ): JsonElement = send("POST", url, token, headers + ("Content-Type" to "application/json"), body.toString(), allowOAuthError)

    fun postForm(
        url: String,
        fields: Map<String, String>,
        headers: Map<String, String> = emptyMap(),
        allowOAuthError: Boolean = false,
    ): JsonElement = send(
        "POST", url, null, headers + ("Content-Type" to "application/x-www-form-urlencoded"), formBody(fields), allowOAuthError,
    )

    private fun send(
        method: String,
        url: String,
        token: String?,
        headers: Map<String, String>,
        body: String? = null,
        allowOAuthError: Boolean = false,
    ): JsonElement {
        val all = buildMap {
            putAll(headers)
            if (token != null) put("Authorization", "Bearer $token")
        }
        val response = try {
            http.send(HttpRequest(method, url, all, body))
        } catch (error: IOException) {
            throw ProviderException("Sem conexão com o provedor. Tente de novo.")
        }
        val oauthError = allowOAuthError && response.status in setOf(400, 401, 403, 404)
        if (response.status !in 200..299 && !oauthError) {
            throw ProviderException(
                when (response.status) {
                    401 -> "O login expirou. Remova a conta e entre de novo."
                    403 -> "O provedor negou o acesso. Confira o plano e as permissões da conta."
                    429 -> "O provedor está limitando as consultas. Tente mais tarde."
                    else -> "O provedor respondeu HTTP ${response.status}. Tente mais tarde."
                },
                response.status,
            )
        }
        if (response.body.isBlank()) {
            if (response.status == 202 || oauthError) return JsonObject(mapOf("_status" to kotlinx.serialization.json.JsonPrimitive(response.status)))
            throw ProviderException("O provedor devolveu uma resposta vazia.", response.status)
        }
        val json = parseJson(response.body)
        if (oauthError && json is JsonObject) {
            return JsonObject(json + ("_status" to kotlinx.serialization.json.JsonPrimitive(response.status)))
        }
        return json
    }
}
