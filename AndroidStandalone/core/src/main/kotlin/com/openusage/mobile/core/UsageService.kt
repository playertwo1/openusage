package com.openusage.mobile.core

import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.runInterruptible
import kotlinx.coroutines.selects.select
import kotlinx.coroutines.supervisorScope
import kotlinx.coroutines.withTimeoutOrNull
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
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val hedgeDelayMillis: Long = 2_000L,
    private val clock: () -> Long = System::currentTimeMillis,
) {
    private val hourly = ConcurrentHashMap<String, Pair<Long, JsonElement?>>()

    suspend fun fetch(
        provider: Provider,
        credential: Credential,
        accountId: String? = null,
    ): UsageSnapshot {
        val token = credential.accessToken
        if (token.isBlank()) throw ProviderException("Entre nesta conta de novo.")
        return when (provider) {
            Provider.CLAUDE -> {
                val (usage, profile) =
                    fetchWithHourly(
                        provider = provider,
                        credential = credential,
                        hourlyName = "profile",
                        accountId = accountId,
                        primary = { api.get("https://api.anthropic.com/api/oauth/usage", token, ProviderLogin.CLAUDE_HEADERS, it) },
                        secondary = { api.get(ProviderLogin.CLAUDE_PROFILE, token, ProviderLogin.CLAUDE_HEADERS, it) },
                    )
                UsageMappers.claude(usage, profile)
            }
            Provider.CODEX -> {
                val headers =
                    credential.extras[Credential.CHATGPT_ACCOUNT_ID]
                        ?.takeIf { it.isNotEmpty() }
                        ?.let { mapOf("ChatGPT-Account-Id" to it) } ?: emptyMap()
                val body = runIo { api.get("https://chatgpt.com/backend-api/wham/usage", token, headers, it) }
                UsageMappers.codex(body, clock())
            }
            Provider.GROK -> {
                val headers = mapOf("X-XAI-Token-Auth" to "xai-grok-cli")
                val (usage, settings) =
                    fetchWithHourly(
                        provider = provider,
                        credential = credential,
                        hourlyName = "plan",
                        accountId = accountId,
                        primary = { api.get("https://cli-chat-proxy.grok.com/v1/billing?format=credits", token, headers, it) },
                        secondary = { api.get("https://cli-chat-proxy.grok.com/v1/settings", token, headers, it) },
                    )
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

    private suspend fun fetchWithHourly(
        provider: Provider,
        credential: Credential,
        hourlyName: String,
        accountId: String?,
        primary: (HttpCancellation) -> JsonElement,
        secondary: (HttpCancellation) -> JsonElement,
    ): Pair<JsonElement, JsonElement?> {
        val key = cacheKey(provider, credential, hourlyName, accountId)
        val cached = hourly[key]
        if (cached != null && clock() - cached.first < HOURLY_TTL_MILLIS) {
            return runIo(primary) to cached.second
        }
        return supervisorScope {
            val primaryDeferred = async(ioDispatcher) { runIo(primary) }
            val secondaryDeferred =
                async(ioDispatcher) {
                    hourly(provider, credential, hourlyName, accountId) { runIo(secondary) }
                }
            val primaryResult =
                try {
                    primaryDeferred.await()
                } catch (error: Throwable) {
                    secondaryDeferred.cancel()
                    throw error
                }
            val secondaryResult = secondaryDeferred.await()
            primaryResult to secondaryResult
        }
    }

    private suspend fun antigravity(
        credential: Credential,
        accountId: String?,
    ): UsageSnapshot {
        val token = credential.accessToken
        // Cloud Code gates the Gemini buckets on the hub identity; the bare client identity returns only 3P quotas.
        val headers = mapOf("User-Agent" to "antigravity/hub/2.24.0 (aidev_client; os_type=windows; arch=amd64)")
        val assist =
            hourly(Provider.ANTIGRAVITY, credential, "plan", accountId) {
                hedgedLoadCodeAssist(token, headers)
            }
        val project = (assist as? JsonObject)?.get("cloudaicompanionProject").text()?.takeIf { it.isNotEmpty() }
        val body = buildJsonObject { if (project != null) put("project", project) }
        val bodies = hedgedQuotaSummaries(body, token, headers)
        return UsageMappers.antigravity(bodies, assist)
    }

    private suspend fun hedgedLoadCodeAssist(
        token: String,
        headers: Map<String, String>,
    ): JsonElement {
        val payload =
            buildJsonObject {
                putJsonObject("metadata") {
                    put("ideType", "ANTIGRAVITY")
                    put("platform", "PLATFORM_UNSPECIFIED")
                    put("pluginType", "GEMINI")
                }
            }
        return supervisorScope {
            val primary =
                async(ioDispatcher) {
                    runCatchingProvider {
                        runIo { api.postJson("$CLOUD_CODE/v1internal:loadCodeAssist", payload, token, headers, cancellation = it) }
                    }
                }
            val first = withTimeoutOrNull(hedgeDelayMillis) { primary.await() }
            if (first != null) {
                when (first) {
                    is ProbeResult.Success -> return@supervisorScope first.value
                    is ProbeResult.Failure -> {
                        if (first.error.isAuthOrForbidden()) throw first.error
                        return@supervisorScope runIo {
                            api.postJson("$DAILY_CLOUD_CODE/v1internal:loadCodeAssist", payload, token, headers, cancellation = it)
                        }
                    }
                }
            }
            val secondary =
                async(ioDispatcher) {
                    runCatchingProvider {
                        runIo { api.postJson("$DAILY_CLOUD_CODE/v1internal:loadCodeAssist", payload, token, headers, cancellation = it) }
                    }
                }
            val (firstDone, other) =
                select<Pair<ProbeResult<JsonElement>, Deferred<ProbeResult<JsonElement>>>> {
                    primary.onAwait { it to secondary }
                    secondary.onAwait { it to primary }
                }
            when (firstDone) {
                is ProbeResult.Success -> {
                    other.cancel()
                    firstDone.value
                }
                is ProbeResult.Failure -> {
                    if (firstDone.error.isAuthOrForbidden()) {
                        other.cancel()
                        throw firstDone.error
                    }
                    when (val secondDone = other.await()) {
                        is ProbeResult.Success -> secondDone.value
                        is ProbeResult.Failure -> throw secondDone.error
                    }
                }
            }
        }
    }

    private suspend fun hedgedQuotaSummaries(
        body: JsonObject,
        token: String,
        headers: Map<String, String>,
    ): List<JsonElement> =
        supervisorScope {
            val daily =
                async(ioDispatcher) {
                    runCatchingProvider {
                        runIo { api.postJson("$DAILY_CLOUD_CODE/v1internal:retrieveUserQuotaSummary", body, token, headers, cancellation = it) }
                    }
                }
            val first = withTimeoutOrNull(hedgeDelayMillis) { daily.await() }
            if (first != null) {
                if (first is ProbeResult.Success && UsageMappers.antigravityComplete(first.value)) {
                    return@supervisorScope listOf(first.value)
                }
                val cloudResult =
                    runCatchingProvider {
                        runIo { api.postJson("$CLOUD_CODE/v1internal:retrieveUserQuotaSummary", body, token, headers, cancellation = it) }
                    }
                return@supervisorScope combineQuotaSummaries(first, cloudResult)
            }
            val cloud =
                async(ioDispatcher) {
                    runCatchingProvider {
                        runIo { api.postJson("$CLOUD_CODE/v1internal:retrieveUserQuotaSummary", body, token, headers, cancellation = it) }
                    }
                }
            val dailyWon =
                select<Pair<Boolean, ProbeResult<JsonElement>>> {
                    daily.onAwait { true to it }
                    cloud.onAwait { false to it }
                }
            if (dailyWon.first) {
                val dailyResult = dailyWon.second
                if (dailyResult is ProbeResult.Success && UsageMappers.antigravityComplete(dailyResult.value)) {
                    cloud.cancel()
                    return@supervisorScope listOf(dailyResult.value)
                }
                return@supervisorScope combineQuotaSummaries(dailyResult, cloud.await())
            } else {
                val cloudResult = dailyWon.second
                if (cloudResult is ProbeResult.Success && UsageMappers.antigravityComplete(cloudResult.value)) {
                    daily.cancel()
                    return@supervisorScope listOf(cloudResult.value)
                }
                return@supervisorScope combineQuotaSummaries(daily.await(), cloudResult)
            }
        }

    private fun combineQuotaSummaries(
        daily: ProbeResult<JsonElement>,
        cloud: ProbeResult<JsonElement>,
    ): List<JsonElement> {
        val bodies =
            buildList {
                if (daily is ProbeResult.Success) add(daily.value)
                if (cloud is ProbeResult.Success) add(cloud.value)
            }
        if (bodies.isNotEmpty()) return bodies
        val dailyError = (daily as? ProbeResult.Failure)?.error
        val cloudError = (cloud as? ProbeResult.Failure)?.error
        if (dailyError != null && dailyError.isAuthOrForbidden()) throw dailyError
        throw cloudError ?: dailyError ?: invalid()
    }

    private sealed interface ProbeResult<out T> {
        data class Success<T>(
            val value: T,
        ) : ProbeResult<T>

        data class Failure(
            val error: ProviderException,
        ) : ProbeResult<Nothing>
    }

    private suspend fun <T> runCatchingProvider(block: suspend () -> T): ProbeResult<T> =
        try {
            ProbeResult.Success(block())
        } catch (error: ProviderException) {
            currentCoroutineContext().ensureActive()
            ProbeResult.Failure(error)
        }

    private suspend fun <T> runIo(block: (HttpCancellation) -> T): T {
        val cancellation = HttpCancellation()
        return coroutineScope {
            var finished = false
            val watcher =
                launch(start = CoroutineStart.UNDISPATCHED) {
                    try {
                        awaitCancellation()
                    } finally {
                        if (!finished) cancellation.cancel()
                    }
                }
            try {
                runInterruptible(ioDispatcher) { block(cancellation) }
            } finally {
                finished = true
                watcher.cancel()
            }
        }
    }

    private fun ProviderException.isAuthOrForbidden(): Boolean = statusCode == 401 || statusCode == 403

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
    private suspend fun hourly(
        provider: Provider,
        credential: Credential,
        name: String,
        accountId: String? = null,
        request: suspend () -> JsonElement,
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
