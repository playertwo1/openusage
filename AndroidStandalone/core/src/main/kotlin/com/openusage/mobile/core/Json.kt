package com.openusage.mobile.core

import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.booleanOrNull
import kotlinx.serialization.json.doubleOrNull
import java.time.Instant
import java.time.OffsetDateTime
import java.time.format.DateTimeParseException

internal val LenientJson =
    Json {
        ignoreUnknownKeys = true
        isLenient = true
    }

internal operator fun JsonElement?.get(key: String): JsonElement? = (this as? JsonObject)?.get(key)

internal fun JsonElement?.items(): List<JsonElement> = (this as? JsonArray)?.toList() ?: emptyList()

internal fun JsonElement?.text(): String? = (this as? JsonPrimitive)?.takeIf { it.isString }?.content

internal fun JsonElement?.number(): Double? {
    val primitive = this as? JsonPrimitive ?: return null
    if (primitive is JsonNull) return null
    val value = primitive.doubleOrNull ?: return null
    return value.takeIf { it.isFinite() }
}

internal fun JsonElement?.bool(): Boolean? {
    val primitive = this as? JsonPrimitive ?: return null
    if (primitive.isString || primitive is JsonNull) return null
    return primitive.booleanOrNull
}

internal fun JsonElement?.has(key: String): Boolean = (this as? JsonObject)?.containsKey(key) == true

/** Epoch seconds or an ISO-8601 string, as epoch milliseconds. */
internal fun JsonElement?.dateMillis(): Long? {
    number()?.let { seconds -> return secondsToMillis(seconds) }
    val text = text()?.trim()?.takeIf { it.isNotEmpty() } ?: return null
    return try {
        OffsetDateTime.parse(text).toInstant().toEpochMilli()
    } catch (_: DateTimeParseException) {
        try {
            Instant.parse(text).toEpochMilli()
        } catch (_: DateTimeParseException) {
            null
        }
    }
}

/** Seconds or milliseconds, judged by magnitude. */
internal fun JsonElement?.flexibleDateMillis(): Long? {
    val n = number() ?: return dateMillis()
    return if (kotlin.math.abs(n) >= 1e10) n.toLong() else secondsToMillis(n)
}

private fun secondsToMillis(seconds: Double): Long? = if (seconds > -1e15 && seconds < 1e15) (seconds * 1000).toLong() else null

internal fun parseJson(body: String): JsonElement =
    try {
        LenientJson.parseToJsonElement(body)
    } catch (_: Exception) {
        throw ProviderException("O provedor devolveu uma resposta inválida.")
    }

internal fun invalid() = ProviderException("O provedor devolveu dados de uso incompletos ou desconhecidos.")
