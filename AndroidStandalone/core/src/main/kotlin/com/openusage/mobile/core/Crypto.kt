package com.openusage.mobile.core

import java.security.MessageDigest
import java.security.SecureRandom
import java.util.Base64

data class Pkce(val verifier: String, val challenge: String) {
    companion object {
        fun generate(random: SecureRandom = SecureRandom()): Pkce {
            val bytes = ByteArray(32).also(random::nextBytes)
            val verifier = base64Url(bytes)
            return Pkce(verifier, challenge(verifier))
        }

        fun challenge(verifier: String): String =
            base64Url(MessageDigest.getInstance("SHA-256").digest(verifier.toByteArray(Charsets.US_ASCII)))
    }
}

internal fun base64Url(bytes: ByteArray): String = Base64.getUrlEncoder().withoutPadding().encodeToString(bytes)

/** Decodes a JWT payload without verifying it; the app only reads claims it received from the provider itself. */
internal fun jwtPayload(token: String?): kotlinx.serialization.json.JsonElement? {
    val parts = token?.split('.') ?: return null
    if (parts.size != 3 || parts[1].length > 65_536) return null
    return try {
        val bytes = Base64.getUrlDecoder().decode(parts[1].trimEnd('='))
        LenientJson.parseToJsonElement(String(bytes, Charsets.UTF_8)) as? kotlinx.serialization.json.JsonObject
    } catch (_: Exception) {
        null
    }
}
