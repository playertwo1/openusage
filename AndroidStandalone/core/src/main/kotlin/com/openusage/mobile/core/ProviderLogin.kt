package com.openusage.mobile.core

import kotlinx.coroutines.delay
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import java.net.URI
import java.security.SecureRandom

/** A browser sign-in in progress: open [authorizeUrl], then wait on the loopback or take a pasted code. */
class BrowserSignIn internal constructor(
    val provider: Provider,
    val authorizeUrl: String,
    val state: String,
    internal val pkce: Pkce,
    val loopback: LoopbackServer,
) {
    fun pending(
        targetAccountId: String?,
        now: Long,
    ): PendingBrowserSignIn = PendingBrowserSignIn(provider, state, pkce.verifier, loopback.port, targetAccountId, now)
}

/**
 * What a browser sign-in needs to continue after Android ends the app's process while the browser is in front.
 * Holds the PKCE verifier, so it is stored encrypted like the accounts.
 */
@Serializable
data class PendingBrowserSignIn(
    val provider: Provider,
    val state: String,
    val verifier: String,
    val port: Int,
    val targetAccountId: String? = null,
    val startedAtMillis: Long,
) {
    fun isFresh(now: Long): Boolean = now - startedAtMillis in 0..MAX_AGE_MILLIS

    fun encode(): String = LenientJson.encodeToString(serializer(), this)

    override fun toString(): String = "PendingBrowserSignIn(<redacted>)"

    companion object {
        private const val MAX_AGE_MILLIS = 15 * 60_000L

        fun decode(text: String): PendingBrowserSignIn = LenientJson.decodeFromString(serializer(), text)
    }
}

/** A device-code sign-in in progress: show [userCode] and send the user to [verificationUrl]. */
class DeviceSignIn internal constructor(
    val provider: Provider,
    val userCode: String,
    val verificationUrl: String,
    internal val deviceCode: String,
    internal var intervalSeconds: Long,
    val expiresAtMillis: Long,
)

/**
 * OAuth sign-in and token refresh for the four providers. The client ids, scopes and endpoints match the
 * desktop app's (`Sources/OpenUsage/Services/BrowserProviderLogins.swift`, `DeviceProviderLogins.swift`).
 */
class ProviderLogin(
    private val api: ProviderApi,
    private val clock: () -> Long = System::currentTimeMillis,
) {
    // ---- Browser (authorization code + PKCE, loopback redirect) ----

    fun supportsBrowser(provider: Provider): Boolean = provider != Provider.GROK

    /**
     * Opens the loopback listener and builds the authorize URL. ChatGPT needs port 1455 exactly; when it is taken
     * this throws and the caller should fall back to [startDevice].
     */
    fun startBrowser(
        provider: Provider,
        returnLink: String? = null,
    ): BrowserSignIn {
        require(supportsBrowser(provider))
        val pkce = Pkce.generate()
        val state = base64Url(ByteArray(32).also(SecureRandom()::nextBytes))
        val port =
            when (provider) {
                Provider.CODEX -> 1455
                Provider.ANTIGRAVITY -> 51121
                else -> 0
            }
        return listen(provider, state, pkce, port, returnLink)
    }

    /** Continues a saved sign-in on the same port, so the page already open in the browser still works. */
    fun resumeBrowser(
        pending: PendingBrowserSignIn,
        returnLink: String? = null,
    ): BrowserSignIn =
        listen(
            pending.provider,
            pending.state,
            Pkce(pending.verifier, Pkce.challenge(pending.verifier)),
            pending.port,
            returnLink,
        )

    private fun listen(
        provider: Provider,
        state: String,
        pkce: Pkce,
        port: Int,
        returnLink: String?,
    ): BrowserSignIn {
        val path =
            when (provider) {
                Provider.CODEX -> "/auth/callback"
                Provider.ANTIGRAVITY -> "/oauth-callback"
                else -> "/callback"
            }
        val server =
            try {
                LoopbackServer(state, port, path, returnLink)
            } catch (error: java.io.IOException) {
                throw ProviderException(
                    "A porta local de login ($port) está em uso. Feche outros logins e tente de novo.",
                    cause = error,
                )
            }
        return BrowserSignIn(provider, authorizeUrl(provider, server.redirectUri, state, pkce), state, pkce, server)
    }

    fun authorizeUrl(
        provider: Provider,
        redirectUri: String,
        state: String,
        pkce: Pkce,
    ): String {
        val query =
            linkedMapOf(
                "client_id" to clientId(provider),
                "response_type" to "code",
                "redirect_uri" to redirectUri,
                "scope" to scopes(provider),
                "code_challenge" to pkce.challenge,
                "code_challenge_method" to "S256",
                "state" to state,
            )
        when (provider) {
            Provider.CLAUDE -> query["code"] = "true"
            Provider.CODEX -> {
                query["id_token_add_organizations"] = "true"
                query["codex_cli_simplified_flow"] = "true"
                query["originator"] = "pi"
            }
            Provider.ANTIGRAVITY -> {
                query["access_type"] = "offline"
                query["prompt"] = "consent"
            }
            Provider.GROK -> error("Grok signs in with a device code.")
        }
        val base =
            when (provider) {
                Provider.CLAUDE -> "https://claude.ai/oauth/authorize"
                Provider.CODEX -> "https://auth.openai.com/oauth/authorize"
                else -> "https://accounts.google.com/o/oauth2/v2/auth"
            }
        return queryUrl(base, query)
    }

    /** Exchanges the code from the loopback or from a pasted value (already parsed by [parseAuthorizationCode]). */
    fun completeBrowser(
        signIn: BrowserSignIn,
        code: String,
    ): LoginResult {
        signIn.loopback.close()
        val redirect = signIn.loopback.redirectUri
        return when (signIn.provider) {
            Provider.CLAUDE -> {
                val data =
                    api.postJson(
                        CLAUDE_TOKEN,
                        buildJsonObject {
                            put("grant_type", "authorization_code")
                            put("client_id", CLAUDE_CLIENT)
                            put("code", code)
                            put("state", signIn.state)
                            put("redirect_uri", redirect)
                            put("code_verifier", signIn.pkce.verifier)
                        },
                    )
                claudeIdentity(token(data))
            }
            Provider.CODEX -> exchangeCodex(code, signIn.pkce.verifier, redirect)
            Provider.ANTIGRAVITY -> {
                val data =
                    api.postForm(
                        GOOGLE_TOKEN,
                        mapOf(
                            "client_id" to GOOGLE_CLIENT,
                            "client_secret" to GOOGLE_SECRET,
                            "code" to code,
                            "grant_type" to "authorization_code",
                            "redirect_uri" to redirect,
                            "code_verifier" to signIn.pkce.verifier,
                        ),
                    )
                val credential = token(data)
                val user = api.get("https://www.googleapis.com/oauth2/v1/userinfo?alt=json", credential.accessToken)
                val identity = user["id"].text() ?: user["email"].text()
                LoginResult(user["email"].text() ?: "Conta Google", credential.withIdentity(identity))
            }
            Provider.GROK -> error("Grok signs in with a device code.")
        }
    }

    private fun claudeIdentity(credential: Credential): LoginResult =
        try {
            val profile = api.get(CLAUDE_PROFILE, credential.accessToken, CLAUDE_HEADERS)
            var identity = profile["account"]["uuid"].text()
            val organization = profile["organization"]["uuid"].text()
            if (identity != null && organization != null) identity += "/$organization"
            LoginResult(
                profile["account"]["email"].text() ?: profile["email"].text() ?: "Conta Claude",
                credential.withIdentity(identity),
            )
        } catch (_: ProviderException) {
            // The profile only names the account; usage refresh reports real failures.
            LoginResult("Conta Claude", credential)
        }

    private fun exchangeCodex(
        code: String,
        verifier: String,
        redirectUri: String,
    ): LoginResult {
        val data =
            api.postForm(
                CODEX_TOKEN,
                mapOf(
                    "grant_type" to "authorization_code",
                    "client_id" to CODEX_CLIENT,
                    "code" to code,
                    "code_verifier" to verifier,
                    "redirect_uri" to redirectUri,
                ),
            )
        val credential = token(data)
        val accountId = jwtPayload(credential.accessToken)["https://api.openai.com/auth"]["chatgpt_account_id"].text()
        val email = jwtPayload(data["id_token"].text())["email"].text()
        val extras =
            buildMap {
                if (accountId != null) put(Credential.CHATGPT_ACCOUNT_ID, accountId)
                if (accountId != null && email != null) put(Credential.IDENTITY, "$accountId/$email")
            }
        return LoginResult(email ?: "Conta ChatGPT", credential.copy(extras = extras))
    }

    // ---- Device code ----

    fun supportsDevice(provider: Provider): Boolean = provider == Provider.GROK || provider == Provider.CODEX

    fun startDevice(provider: Provider): DeviceSignIn =
        when (provider) {
            Provider.CODEX -> {
                val start =
                    api.postJson(
                        "https://auth.openai.com/api/accounts/deviceauth/usercode",
                        buildJsonObject { put("client_id", CODEX_CLIENT) },
                    )
                DeviceSignIn(
                    provider,
                    required(start, "user_code"),
                    "https://auth.openai.com/codex/device",
                    required(start, "device_auth_id"),
                    interval(start["interval"].number() ?: start["interval"].text()?.toDoubleOrNull()),
                    clock() + 15 * 60_000,
                )
            }
            Provider.GROK -> {
                val start =
                    api.postForm(
                        "https://auth.x.ai/oauth2/device/code",
                        mapOf("client_id" to GROK_CLIENT, "scope" to scopes(provider)),
                    )
                val verification = required(start, "verification_uri")
                if (runCatching { URI(verification).scheme }.getOrNull() != "https") throw invalid()
                val expires = start["expires_in"].number()?.takeIf { it > 0 && it <= 86_400 } ?: 900.0
                DeviceSignIn(
                    provider,
                    required(start, "user_code"),
                    start["verification_uri_complete"].text()?.takeIf { it.startsWith("https://") } ?: verification,
                    required(start, "device_code"),
                    interval(start["interval"].number()),
                    clock() + (expires * 1000).toLong(),
                )
            }
            else -> throw ProviderException("${provider.displayName} não tem login por código de dispositivo.")
        }

    sealed interface DevicePoll {
        data object Pending : DevicePoll

        data class Done(
            val result: LoginResult,
        ) : DevicePoll
    }

    fun pollDevice(signIn: DeviceSignIn): DevicePoll {
        if (clock() > signIn.expiresAtMillis) throw ProviderException("O código de dispositivo expirou. Tente de novo.")
        return when (signIn.provider) {
            Provider.CODEX -> {
                val data =
                    api.postJson(
                        "https://auth.openai.com/api/accounts/deviceauth/token",
                        buildJsonObject {
                            put("device_auth_id", signIn.deviceCode)
                            put("user_code", signIn.userCode)
                        },
                        allowOAuthError = true,
                    )
                val authCode = data["authorization_code"].text()
                if (!authCode.isNullOrBlank()) {
                    return DevicePoll.Done(exchangeCodex(authCode, required(data, "code_verifier"), "https://auth.openai.com/deviceauth/callback"))
                }
                val status = data["_status"].number()?.toInt()
                when (data["error"].text() ?: errorCode(data)) {
                    "deviceauth_authorization_pending", null -> if (status == null || status in setOf(202, 403, 404)) DevicePoll.Pending else failDevice()
                    "slow_down" -> DevicePoll.Pending.also { signIn.intervalSeconds += 5 }
                    "expired_token" -> throw ProviderException("O código de dispositivo expirou. Tente de novo.")
                    else -> if (status in setOf(403, 404)) DevicePoll.Pending else failDevice()
                }
            }
            Provider.GROK -> {
                val data =
                    api.postForm(
                        GROK_TOKEN,
                        mapOf(
                            "client_id" to GROK_CLIENT,
                            "device_code" to signIn.deviceCode,
                            "grant_type" to "urn:ietf:params:oauth:grant-type:device_code",
                        ),
                        allowOAuthError = true,
                    )
                if (!data["access_token"].text().isNullOrBlank()) {
                    val credential = token(data)
                    val claims = jwtPayload(credential.accessToken)
                    return DevicePoll.Done(
                        LoginResult(
                            claims["email"].text() ?: "Conta Grok",
                            credential.withIdentity(claims["sub"].text() ?: claims["email"].text()),
                        ),
                    )
                }
                when (data["error"].text()) {
                    "authorization_pending" -> DevicePoll.Pending
                    "slow_down" -> DevicePoll.Pending.also { signIn.intervalSeconds += 5 }
                    "expired_token" -> throw ProviderException("O código de dispositivo expirou. Tente de novo.")
                    "access_denied" -> throw ProviderException("O login por código foi negado.")
                    else -> failDevice()
                }
            }
            else -> failDevice()
        }
    }

    /** Polls until the user approves the code, the code expires, or the caller cancels. */
    suspend fun awaitDevice(
        signIn: DeviceSignIn,
        beforePoll: suspend () -> Unit = {},
        poll: (DeviceSignIn) -> DevicePoll = ::pollDevice,
    ): LoginResult {
        while (true) {
            delay(signIn.intervalSeconds * 1000)
            beforePoll()
            when (val result = poll(signIn)) {
                is DevicePoll.Done -> return result.result
                DevicePoll.Pending -> Unit
            }
        }
    }

    private fun errorCode(data: JsonElement): String? = data["error"]["code"].text()

    private fun failDevice(): Nothing = throw ProviderException("O login por código falhou. Tente de novo.")

    // ---- Refresh ----

    fun needsRefresh(
        credential: Credential,
        now: Long = clock(),
    ): Boolean {
        val expires = credential.expiresAtMillis ?: return false
        return credential.refreshToken != null && expires <= now + 5 * 60_000
    }

    fun refresh(
        provider: Provider,
        credential: Credential,
    ): Credential {
        val refreshToken = credential.refreshToken ?: return credential
        val data =
            try {
                requestRefresh(provider, refreshToken)
            } catch (error: ProviderException) {
                if (!error.isAuthFailure) throw error
                throw ProviderException(
                    "Sessão expirada. Entre de novo para atualizar esta conta.",
                    statusCode = error.statusCode,
                    oauthError = error.oauthError,
                    cause = error,
                )
            }
        var refreshed = token(data, credential)
        if (provider == Provider.ANTIGRAVITY && refreshed.expiresAtMillis == null) {
            refreshed = refreshed.copy(expiresAtMillis = clock() + 3_600_000)
        }
        return refreshed
    }

    private fun requestRefresh(
        provider: Provider,
        refreshToken: String,
    ): JsonElement =
        when (provider) {
            Provider.CLAUDE ->
                api.postJson(
                    CLAUDE_TOKEN,
                    buildJsonObject {
                        put("grant_type", "refresh_token")
                        put("refresh_token", refreshToken)
                        put("client_id", CLAUDE_CLIENT)
                        put("scope", CLAUDE_SCOPES)
                    },
                )
            Provider.CODEX ->
                api.postForm(
                    CODEX_TOKEN,
                    mapOf(
                        "grant_type" to "refresh_token",
                        "refresh_token" to refreshToken,
                        "client_id" to CODEX_CLIENT,
                    ),
                )
            Provider.ANTIGRAVITY ->
                api.postForm(
                    GOOGLE_TOKEN,
                    mapOf(
                        "grant_type" to "refresh_token",
                        "refresh_token" to refreshToken,
                        "client_id" to GOOGLE_CLIENT,
                        "client_secret" to GOOGLE_SECRET,
                    ),
                )
            Provider.GROK ->
                api.postForm(
                    GROK_TOKEN,
                    mapOf(
                        "grant_type" to "refresh_token",
                        "refresh_token" to refreshToken,
                        "client_id" to GROK_CLIENT,
                    ),
                )
        }

    // ---- Helpers ----

    internal fun token(
        data: JsonElement,
        previous: Credential? = null,
    ): Credential {
        if (data !is JsonObject) throw invalid()
        val access = data["access_token"].text()?.takeIf { it.isNotBlank() } ?: throw invalid()
        var expiry = jwtPayload(access)["exp"].dateMillis()
        val seconds = data["expires_in"].number()
        if (seconds != null && seconds > 0 && seconds < 315_360_000) expiry = clock() + (seconds * 1000).toLong()
        return Credential(
            accessToken = access,
            refreshToken = data["refresh_token"].text() ?: previous?.refreshToken,
            expiresAtMillis = expiry,
            extras = previous?.extras ?: emptyMap(),
        )
    }

    private fun Credential.withIdentity(identity: String?): Credential = if (identity == null) this else copy(extras = extras + (Credential.IDENTITY to identity))

    private fun required(
        node: JsonElement,
        key: String,
    ): String = node[key].text()?.takeIf { it.isNotBlank() } ?: throw invalid()

    private fun interval(value: Double?): Long = value?.takeIf { it > 0 && it <= 86_400 }?.toLong()?.coerceAtLeast(1) ?: 5

    companion object {
        const val CLAUDE_CLIENT = "9d1c250a-e61b-44d9-88ed-5944d1962f5e"
        const val CODEX_CLIENT = "app_EMoamEEZ73f0CkXaXp7hrann"
        const val GOOGLE_CLIENT = "1071006060591-tmhssin2h21lcre235vtolojh4g403ep.apps.googleusercontent.com"

        // Google's installed-app client secret ships in every copy of the client and its token grant requires it.
        const val GOOGLE_SECRET = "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"
        const val GROK_CLIENT = "b1a00492-073a-47ea-816f-4c329264a828"

        const val CLAUDE_TOKEN = "https://platform.claude.com/v1/oauth/token"
        const val CODEX_TOKEN = "https://auth.openai.com/oauth/token"
        const val GOOGLE_TOKEN = "https://oauth2.googleapis.com/token"
        const val GROK_TOKEN = "https://auth.x.ai/oauth2/token"
        const val CLAUDE_PROFILE = "https://api.anthropic.com/api/oauth/profile"

        /** `/api/oauth/usage` and `/api/oauth/profile` need `user:profile` and nothing else. */
        const val CLAUDE_SCOPES = "user:profile"

        val CLAUDE_HEADERS =
            mapOf(
                "anthropic-beta" to "oauth-2025-04-20",
                "User-Agent" to "claude-cli/2.1.294 (external, cli)",
            )

        fun scopes(provider: Provider): String =
            when (provider) {
                Provider.CLAUDE -> CLAUDE_SCOPES
                Provider.CODEX -> "openid profile email offline_access"
                Provider.ANTIGRAVITY ->
                    "https://www.googleapis.com/auth/cloud-platform https://www.googleapis.com/auth/userinfo.email"
                Provider.GROK -> "openid profile email offline_access grok-cli:access api:access"
            }

        fun clientId(provider: Provider): String =
            when (provider) {
                Provider.CLAUDE -> CLAUDE_CLIENT
                Provider.CODEX -> CODEX_CLIENT
                Provider.ANTIGRAVITY -> GOOGLE_CLIENT
                Provider.GROK -> GROK_CLIENT
            }

        /**
         * Reads a pasted value: the whole callback URL (from the browser's address bar), or Claude's `code#state`.
         * The state must match this sign-in.
         */
        fun parseAuthorizationCode(
            value: String,
            state: String,
        ): String {
            val text = value.trim()
            val uri = runCatching { URI(text) }.getOrNull()
            val (code, received) =
                if (uri?.scheme != null && uri.host != null) {
                    val query = parseQuery(uri.rawQuery)
                    query["code"] to query["state"]
                } else {
                    val parts = text.split('#', limit = 2)
                    parts[0] to parts.getOrNull(1)
                }
            if (code.isNullOrBlank()) throw ProviderException("O código de autorização está faltando.")
            if (received != state) throw ProviderException("A resposta do login não corresponde a este pedido.")
            return code
        }
    }
}
