package com.openusage.mobile.core

import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import java.util.Locale
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.roundToLong

/**
 * Maps each provider's own usage answer to metrics. These mirror the desktop and Windows mappers
 * (`Windows/OpenUsage.Windows/UsageMappers*.cs`): provider-supplied values only, no estimates.
 */
object UsageMappers {
    private fun percent(
        label: String,
        value: Double,
        reset: Long? = null,
    ) = Metric(label, value.coerceIn(0.0, 100.0), resetsAtMillis = reset)

    private fun title(text: String?): String? {
        val clean =
            text
                ?.trim()
                ?.replace('_', ' ')
                ?.replace('-', ' ')
                ?.lowercase(Locale.ROOT)
        if (clean.isNullOrEmpty()) return null
        return clean.split(' ').filter { it.isNotEmpty() }.joinToString(" ") { word ->
            word.replaceFirstChar { it.titlecase(Locale.ROOT) }
        }
    }

    private fun result(
        plan: String?,
        metrics: List<Metric>,
        permitsEmpty: Boolean = false,
    ): UsageSnapshot {
        if (metrics.isEmpty() && !permitsEmpty) throw invalid()
        return UsageSnapshot(plan, metrics)
    }

    private fun requireObject(body: JsonElement) {
        if (body !is JsonObject) throw invalid()
    }

    fun claude(
        body: JsonElement,
        profile: JsonElement? = null,
    ): UsageSnapshot {
        requireObject(body)
        val rows = mutableListOf<Metric>()
        listOf("five_hour" to "Session", "seven_day" to "Weekly", "seven_day_sonnet" to "Sonnet").forEach { (key, label) ->
            body[key]["utilization"].number()?.let { rows += percent(label, it, body[key]["resets_at"].flexibleDateMillis()) }
        }
        val fable =
            body["limits"].items().firstOrNull { entry ->
                entry["kind"].text() == "weekly_scoped" && entry["scope"]["model"]["display_name"].text() == "Fable"
            }
        fable["percent"].number()?.let { rows += percent("Fable", it, fable["resets_at"].flexibleDateMillis()) }
        val extra = body["extra_usage"]
        val cents = extra["used_credits"].number()
        if (extra["is_enabled"].bool() == true && cents != null) {
            val limit = extra["monthly_limit"].number()
            if ((limit != null && limit > 0) || cents > 0) {
                rows += Metric("Extra Usage", max(0.0, cents / 100), limit?.takeIf { it > 0 }?.div(100), "usd")
            }
        }
        val organization = profile["organization"]
        var type = organization["organization_type"].text()
        if (type?.startsWith("claude_") == true) type = type.substring(7)
        var plan = title(type)
        val tier = organization["rate_limit_tier"].text()
        if (plan != null && tier != null) Regex("""\d+x""").find(tier)?.let { plan += " " + it.value }
        return result(plan, rows)
    }

    fun codex(
        body: JsonElement,
        now: Long = System.currentTimeMillis(),
    ): UsageSnapshot {
        requireObject(body)
        val rows = mutableListOf<Metric>()
        codexWindows(body["rate_limit"], "Session", "Weekly", rows, now)
        val spark =
            body["additional_rate_limits"].items().firstOrNull { entry ->
                listOf(entry["limit_name"].text(), entry["metered_feature"].text()).any { it?.contains("spark", ignoreCase = true) == true }
            }
        codexWindows(spark["rate_limit"], "Spark", "Spark Weekly", rows, now)
        val credits = body["credits"]
        val balance =
            credits["balance"].number() ?: credits["balance"].text()?.toDoubleOrNull()
                ?: if (credits["has_credits"].bool() == false) 0.0 else null
        if (balance != null) rows += Metric("Extra Usage", max(0.0, floor(balance)), unit = "credits")
        body["rate_limit_reset_credits"]["available_count"].number()?.takeIf { it >= 0 }?.let {
            rows += Metric("Limit Resets", floor(it), unit = "resets")
        }
        val raw = body["plan_type"].text()
        val plan =
            when (raw?.lowercase(Locale.ROOT)) {
                "prolite" -> "Pro 100"
                "pro" -> "Pro 200"
                "promax" -> "Pro 500"
                "self_serve_business_prolite" -> "Business Premium"
                else -> title(raw)
            }
        return result(plan, rows)
    }

    private fun codexWindows(
        rate: JsonElement?,
        session: String,
        week: String,
        rows: MutableList<Metric>,
        now: Long,
    ) {
        val slots = listOf(rate["primary_window"], rate["secondary_window"])
        val periods = listOf(18_000.0, 604_800.0)
        val labels = listOf(session, week)
        for (i in 0..1) {
            val exact = slots.firstOrNull { it["limit_window_seconds"].number() == periods[i] }
            val seconds = slots[i]["limit_window_seconds"].number()
            val fallback = if (seconds != null && seconds in periods) null else slots[i]
            val window = exact ?: fallback
            val value = window["used_percent"].number() ?: continue
            val reset =
                window["reset_at"].dateMillis()
                    ?: window["reset_after_seconds"].number()?.let { now + (it * 1000).toLong() }
            rows += percent(labels[i], value, reset)
        }
    }

    private val antigravityBuckets =
        listOf(
            "gemini-5h" to "Gemini 5h",
            "gemini-weekly" to "Gemini",
            "3p-5h" to "Claude 5h",
            "3p-weekly" to "Claude Weekly",
        )
    private const val ARGON = "Gemini 4 Argon"

    private fun groups(body: JsonElement): List<JsonElement> = (body["response"]["groups"] ?: body["groups"]).items()

    fun antigravityComplete(body: JsonElement): Boolean {
        val usable =
            groups(body)
                .filter { it["displayName"].text() != ARGON }
                .flatMap { it["buckets"].items() }
                .filter { it["remainingFraction"].number() != null }
                .mapNotNull { it["bucketId"].text() }
                .toSet()
        return antigravityBuckets.all { it.first in usable }
    }

    fun antigravity(
        summaries: List<JsonElement>,
        assist: JsonElement? = null,
    ): UsageSnapshot {
        val pooled = linkedMapOf<String, JsonElement>()
        summaries.flatMap(::groups).filter { it["displayName"].text() != ARGON }.flatMap { it["buckets"].items() }.forEach { bucket ->
            val id = bucket["bucketId"].text() ?: return@forEach
            if (antigravityBuckets.none { it.first == id } || id in pooled || bucket["remainingFraction"].number() == null) return@forEach
            pooled[id] = bucket
        }
        val rows = antigravityBuckets.mapNotNull { (id, label) -> pooled[id]?.let { antigravityPercent(label, it) } }.toMutableList()
        for (summary in summaries) {
            val weekly =
                groups(summary)
                    .filter { it["displayName"].text() == ARGON }
                    .flatMap { it["buckets"].items() }
                    .filter { it["window"].text() == "weekly" }
            if (weekly.size != 1) continue
            val bucket = weekly[0]
            val id = bucket["bucketId"].text()
            val disabled = bucket["disabled"]
            if (id.isNullOrEmpty() ||
                antigravityBuckets.any { it.first == id } ||
                (disabled != null && disabled.bool() == null) ||
                disabled.bool() == true ||
                bucket["remainingFraction"].number() == null
            ) {
                continue
            }
            val index = rows.indexOfFirst { it.label == "Claude 5h" || it.label == "Claude Weekly" }
            rows.add(if (index < 0) rows.size else index, antigravityPercent("Argon", bucket))
            break
        }
        val paid = assist["paidTier"]
        var plan =
            when (paid["id"].text()) {
                "g1-pro-tier" -> "Google AI Pro"
                "g1-ultra-tier" -> "Google AI Ultra"
                "g1-ultra-lite-tier" -> "Google AI Ultra Lite"
                else -> paid["name"].text() ?: assist["currentTier"]["name"].text()
            }
        if (plan != null) {
            listOf("Ultra Lite", "Ultra", "Pro").firstOrNull { plan!!.contains(it, ignoreCase = true) }?.let { plan = "Google AI $it" }
        }
        return result(plan, rows)
    }

    private fun antigravityPercent(
        label: String,
        bucket: JsonElement,
    ): Metric {
        val remaining = bucket["remainingFraction"].number() ?: throw invalid()
        val used = ((1 - remaining.coerceIn(0.0, 1.0)) * 100 * 10_000).roundToLong() / 10_000.0
        return percent(label, used, bucket["resetTime"].dateMillis())
    }

    fun grok(
        body: JsonElement,
        settings: JsonElement? = null,
    ): UsageSnapshot {
        requireObject(body)
        val config = body["config"]
        val period = config["currentPeriod"]
        val start = period["start"].dateMillis()
        val end = period["end"].dateMillis()
        val type = period["type"].text()
        if (type.isNullOrBlank() || start == null || end == null || end <= start) throw invalid()
        val used = if (!config.has("creditUsagePercent")) 0.0 else config["creditUsagePercent"].number() ?: throw invalid()
        val capNode = config["onDemandCap"]
        if (config.has("onDemandCap") && capNode !is JsonObject) throw invalid()
        val cap = if (!capNode.has("val")) 0.0 else capNode["val"].number() ?: throw invalid()
        val rows = mutableListOf<Metric>()
        if (type == "USAGE_PERIOD_TYPE_WEEKLY") rows += percent("Weekly", used, end)
        rows +=
            Metric(
                "Extra Usage",
                cap,
                unit = "count",
                text = if (cap > 0) "Limite ${String.format(Locale.ROOT, "%.2f", cap).trimEnd('0').trimEnd('.')}" else "Desativado",
            )
        return UsageSnapshot(settings["subscription_tier_display"].text()?.trim(), rows)
    }
}
