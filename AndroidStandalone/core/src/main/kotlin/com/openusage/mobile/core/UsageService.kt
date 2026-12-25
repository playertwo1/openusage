package com.openusage.mobile.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import kotlinx.serialization.json.putJsonObject
import java.security.MessageDigest
import java.util.concurrent.ConcurrentHashMap

/** Reads one account's usage from its provider. Plan lookups are cached for an hour, like the desktop app. */
class UsageService(
    private val api: ProviderApi,
    private val clock: () -> Long = System::currentTimeMillis,
) {
    private val hourly = ConcurrentHashMap<String, Pair<Long, JsonElement?>>()

    fun fetch(
        provider: Provider,
        credential: Credential,
        accountId: String? = null,
    ): UsageSnapshot {
        val token = credential.accessToken
        if (token.isBlank()) throw ProviderException("Entre nesta conta de novo.")
        return when (provider) {
            Provider.CLAUDE -> {
                val usage = api.get("https://api.anthropic.com/api/oauth/usage", token, ProviderLogin.CLAUDE_HEADERS)
                val profile =
                    hourly(provider, credential, "profile", accountId) {
                        api.get(ProviderLogin.CLAUDE_PROFILE, token, ProviderLogin.CLAUDE_HEADERS)
                    }
                UsageMappers.claude(usage, profile)
            }
            Provider.CODEX -> {
                val headers =
                    credential.extras[Credential.CHATGPT_ACCOUNT_ID]
                        ?.takeIf { it.isNotEmpty() }
                        ?.let { mapOf("ChatGPT-Account-Id" to it) } ?: emptyMap()
                UsageMappers.codex(api.get("https://chatgpt.com/backend-api/wham/usage", token, headers), clock())
            }
            Provider.GROK -> {
                val headers = mapOf("X-XAI-Token-Auth" to "xai-grok-cli")
                val usage = api.get("https://cli-chat-proxy.grok.com/v1/billing?format=credits", token, headers)
                val settings =
                    hourly(provider, credential, "plan", accountId) {
                        api.get("https://cli-chat-proxy.grok.com/v1/settings", token, headers)
                    }
                UsageMappers.grok(usage, settings)
            }
            Provider.ANTIGRAVITY -> antigravity(credential, accountId)
        }
    }

    /** Drops cached hourly lookups for [accountId], e.g. after removal or re-sign-in. */
    fun forgetAccount(accountId: String) {
        if (accountId.isBlank()) return
        val suffix = ":acct:$accountId"
        for (key in hourly.keys) {
            if (key.endsWith(suffix)) hourly.remove(key)
        }
    }

    internal val hourlyCacheSize: Int
        get() = hourly.size

    private fun antigravity(
        credential: Credential,
        accountId: String?,
    ): UsageSnapshot {
        val token = credential.accessToken
        // Cloud Code gates the Gemini buckets on the hub identity; the bare client identity returns only 3P quotas.
        val headers = mapOf("User-Agent" to "antigravity/hub/2.24.0 (aidev_client; os_type=windows; arch=amd64)")
        val assist =
            hourly(Provider.ANTIGRAVITY, credential, "plan", accountId) {
                var failure: ProviderException? = null
                for (host in listOf(CLOUD_CODE, DAILY_CLOUD_CODE)) {
                    try {
                        return@hourly api.postJson(
                            "$host/v1internal:loadCodeAssist",
                            buildJsonObject {
                                putJsonObject("metadata") {
                                    put("ideType", "ANTIGRAVITY")
                                    put("platform", "PLATFORM_UNSPECIFIED")
                                    put("pluginType", "GEMINI")
                                }
                            },
                            token,
                            headers,
                        )
                    } catch (error: ProviderException) {
                        if (error.statusCode == 401 || error.statusCode == 403) throw error
                        failure = error
                    }
                }
                throw failure ?: invalid()
            }
        val project = (assist as? JsonObject)?.get("cloudaicompanionProject").text()?.takeIf { it.isNotEmpty() }
        val body = buildJsonObject { if (project != null) put("project", project) }
        val bodies = mutableListOf<JsonElement>()
        var error: ProviderException? = null
        for (host in listOf(DAILY_CLOUD_CODE, CLOUD_CODE)) {
            try {
                val summary = api.postJson("$host/v1internal:retrieveUserQuotaSummary", body, token, headers)
                bodies += summary
                if (UsageMappers.antigravityComplete(summary)) break
            } catch (failure: ProviderException) {
                if (error?.statusCode != 401 && error?.statusCode != 403) error = failure
            }
        }
        if (bodies.isEmpty()) throw error ?: invalid()
        return UsageMappers.antigravity(bodies, assist)
    }

    private fun cacheKey(
        provider: Provider,
        credential: Credential,
        name: String,
        accountId: String?,
    ): String {
        val id = accountId?.takeIf { it.isNotBlank() }
        if (id != null) return "${provider.name}:$name:acct:$id"
        val identity = credential.extras[Credential.IDENTITY]?.takeIf { it.isNotEmpty() }
        if (identity != null) return "${provider.name}:$name:id:${sha256(identity)}"
        return "${provider.name}:$name:tok:${sha256(credential.accessToken)}"
    }

    private fun pruneExpired(now: Long) {
        val iterator = hourly.entries.iterator()
        while (iterator.hasNext()) {
            val entry = iterator.next()
            if (now - entry.value.first >= HOURLY_TTL_MILLIS) {
                hourly.remove(entry.key, entry.value)
            }
        }
    }

    /** Runs [request] at most once an hour per account; a failure keeps the last good answer and never fails the card. */
    private fun hourly(
        provider: Provider,
        credential: Credential,
        name: String,
        accountId: String? = null,
        request: () -> JsonElement,
    ): JsonElement? {
        val key = cacheKey(provider, credential, name, accountId)
        val now = clock()
        val cached = hourly[key]
        if (cached != null && now - cached.first < HOURLY_TTL_MILLIS) return cached.second
        val body =
            try {
                request()
            } catch (error: ProviderException) {
                if (error.statusCode == 401) throw error
                null
            }
        val kept = body ?: cached?.second
        pruneExpired(now)
        hourly[key] = now to kept
        return kept
    }

    private fun sha256(text: String): String = MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).joinToString("") { "%02x".format(it) }

    private companion object {
        const val HOURLY_TTL_MILLIS = 3_600_000L
        const val CLOUD_CODE = "https://cloudcode-pa.googleapis.com"
        const val DAILY_CLOUD_CODE = "https://daily-cloudcode-pa.googleapis.com"
    }
}
