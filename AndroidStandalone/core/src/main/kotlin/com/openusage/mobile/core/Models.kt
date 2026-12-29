package com.openusage.mobile.core

import kotlinx.serialization.Serializable

/** The providers this app signs in to directly. Each one is read-only: the app reads usage and nothing else. */
enum class Provider(
    val displayName: String,
) {
    CODEX("ChatGPT"),
    CLAUDE("Claude"),
    ANTIGRAVITY("Antigravity"),
    GROK("Grok"),
}

@Serializable
data class Credential(
    val accessToken: String,
    val refreshToken: String? = null,
    /** Epoch milliseconds, or null when the provider did not say. */
    val expiresAtMillis: Long? = null,
    val extras: Map<String, String> = emptyMap(),
) {
    override fun toString(): String = "Credential(<redacted>)"

    companion object {
        const val IDENTITY = "account_identity"
        const val CHATGPT_ACCOUNT_ID = "chatgpt_account_id"
    }
}

@Serializable
data class Metric(
    val label: String,
    val value: Double,
    val limit: Double? = null,
    /** percent, usd, credits, resets, count */
    val unit: String = "percent",
    val resetsAtMillis: Long? = null,
    val text: String? = null,
) {
    /** 0–100 when the metric is a share of a limit, otherwise null. */
    val percent: Double?
        get() =
            when {
                limit != null && limit > 0 -> (value / limit * 100).coerceIn(0.0, 100.0)
                unit == "percent" -> value.coerceIn(0.0, 100.0)
                else -> null
            }
}

@Serializable
data class UsageSnapshot(
    val plan: String?,
    val metrics: List<Metric>,
)

@Serializable
data class Account(
    val id: String,
    val provider: Provider,
    val label: String,
    val credential: Credential,
    val lastSnapshot: UsageSnapshot? = null,
    val lastUpdatedMillis: Long? = null,
    val lastError: String? = null,
    val needsReauth: Boolean = false,
    /** After a rate limit, reads wait until this time. */
    val retryAfterMillis: Long? = null,
    val alertMarks: Map<String, AlertMark> = emptyMap(),
    val usageHistory: List<UsageHistoryPoint> = emptyList(),
    val weeklyRenewalMarks: Map<String, WeeklyRenewalMark> = emptyMap(),
)

class ProviderException(
    message: String,
    val statusCode: Int? = null,
    /** The OAuth `error` code from the response body, such as `invalid_grant`. */
    val oauthError: String? = null,
    cause: Throwable? = null,
) : Exception(message, cause) {
    /** Token endpoints refuse a dead refresh token with HTTP 400 and `invalid_grant`, not with 401. */
    val isAuthFailure: Boolean get() = statusCode == 401 || oauthError == "invalid_grant"
}

data class LoginResult(
    val label: String,
    val credential: Credential,
)
