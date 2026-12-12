package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Test

class UsageTest {
    private fun json(text: String) = parseJson(text)

    @Test
    fun claudeMapsWindowsExtraUsageAndPlan() {
        val usage = json("""{
            "five_hour":{"utilization":42.5,"resets_at":"2026-12-12T15:00:00Z"},
            "seven_day":{"utilization":10,"resets_at":"2026-12-15T00:00:00+00:00"},
            "seven_day_sonnet":null,
            "limits":[{"kind":"weekly_scoped","scope":{"model":{"display_name":"Fable"}},"percent":5}],
            "extra_usage":{"is_enabled":true,"used_credits":1250,"monthly_limit":5000}
        }""")
        val profile = json("""{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_20x"}}""")
        val snapshot = UsageMappers.claude(usage, profile)
        assertEquals("Max 20x", snapshot.plan)
        assertEquals(listOf("Session", "Weekly", "Fable", "Extra Usage"), snapshot.metrics.map { it.label })
        assertEquals(42.5, snapshot.metrics[0].value, 0.0)
        assertEquals(java.time.Instant.parse("2026-12-12T15:00:00Z").toEpochMilli(), snapshot.metrics[0].resetsAtMillis)
        val extra = snapshot.metrics[3]
        assertEquals(12.5, extra.value, 0.0)
        assertEquals(50.0, extra.limit!!, 0.0)
        assertEquals(25.0, extra.percent!!, 0.0)
    }

    @Test
    fun claudeWithNoWindowsIsAnError() {
        assertThrows(ProviderException::class.java) { UsageMappers.claude(json("{}")) }
    }

    @Test
    fun codexMatchesWindowsByLengthAndReadsCredits() {
        val body = json("""{
            "plan_type":"pro",
            "rate_limit":{
                "primary_window":{"used_percent":80,"limit_window_seconds":604800,"reset_after_seconds":60},
                "secondary_window":{"used_percent":20,"limit_window_seconds":18000,"reset_at":1765555200}
            },
            "credits":{"balance":"12.9"},
            "rate_limit_reset_credits":{"available_count":2}
        }""")
        val snapshot = UsageMappers.codex(body, now = 1_000)
        assertEquals("Pro 200", snapshot.plan)
        val byLabel = snapshot.metrics.associateBy { it.label }
        assertEquals(20.0, byLabel.getValue("Session").value, 0.0)
        assertEquals(1_765_555_200_000L, byLabel.getValue("Session").resetsAtMillis)
        assertEquals(80.0, byLabel.getValue("Weekly").value, 0.0)
        assertEquals(61_000L, byLabel.getValue("Weekly").resetsAtMillis)
        assertEquals(12.0, byLabel.getValue("Extra Usage").value, 0.0)
        assertEquals(2.0, byLabel.getValue("Limit Resets").value, 0.0)
    }

    @Test
    fun antigravityPoolsBucketsAndNamesThePlan() {
        val summary = json("""{"response":{"groups":[
            {"displayName":"Gemini","buckets":[
                {"bucketId":"gemini-5h","remainingFraction":0.75,"resetTime":"2026-12-12T17:00:00Z"},
                {"bucketId":"gemini-weekly","remainingFraction":0.5}
            ]},
            {"displayName":"Gemini 4 Argon","buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.9}]},
            {"displayName":"Claude","buckets":[{"bucketId":"3p-5h","remainingFraction":1},{"bucketId":"3p-weekly","remainingFraction":0}]}
        ]}}""")
        val snapshot = UsageMappers.antigravity(listOf(summary), json("""{"paidTier":{"id":"g1-ultra-tier"}}"""))
        assertEquals("Google AI Ultra", snapshot.plan)
        assertEquals(listOf("Gemini 5h", "Gemini", "Argon", "Claude 5h", "Claude Weekly"), snapshot.metrics.map { it.label })
        assertEquals(25.0, snapshot.metrics[0].value, 1e-9)
        assertEquals(10.0, snapshot.metrics[2].value, 1e-9)
        assertEquals(100.0, snapshot.metrics[4].value, 1e-9)
        assertEquals(true, UsageMappers.antigravityComplete(summary))
    }

    @Test
    fun grokReadsTheWeeklyPoolAndCap() {
        val body = json("""{"config":{
            "currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-12-07T00:00:00Z","end":"2026-12-14T00:00:00Z"},
            "creditUsagePercent":33.3,
            "onDemandCap":{"val":25}
        }}""")
        val snapshot = UsageMappers.grok(body, json("""{"subscription_tier_display":" SuperGrok "}"""))
        assertEquals("SuperGrok", snapshot.plan)
        assertEquals(33.3, snapshot.metrics[0].value, 0.0)
        assertEquals("Limite 25", snapshot.metrics[1].text)
        val disabled = UsageMappers.grok(json("""{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_MONTHLY","start":1,"end":2}}}"""))
        assertNull(disabled.plan)
        assertEquals(listOf("Extra Usage"), disabled.metrics.map { it.label })
        assertEquals("Desativado", disabled.metrics[0].text)
    }

    @Test
    fun serviceSendsProviderHeaders() {
        val http = FakeHttp()
            .on("https://chatgpt.com/backend-api/wham/usage", body = """{"rate_limit":{"primary_window":{"used_percent":1,"limit_window_seconds":18000}}}""")
            .on("https://cli-chat-proxy.grok.com/v1/billing", body = """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":1,"end":2}}}""")
            .on("https://cli-chat-proxy.grok.com/v1/settings", status = 500, body = "")
        val service = UsageService(ProviderApi(http))
        service.fetch(Provider.CODEX, Credential("tok", extras = mapOf(Credential.CHATGPT_ACCOUNT_ID to "acc")))
        assertEquals("acc", http.sent.last().headers["ChatGPT-Account-Id"])
        assertEquals("Bearer tok", http.sent.last().headers["Authorization"])
        val grok = service.fetch(Provider.GROK, Credential("tok"))
        assertEquals("xai-grok-cli", http.sent.first { it.url.contains("billing") }.headers["X-XAI-Token-Auth"])
        assertNull("A failed plan lookup must not fail the card", grok.plan)
    }

    @Test
    fun httpErrorsBecomeFriendlyMessages() {
        val http = FakeHttp().on("https://api.anthropic.com/api/oauth/usage", status = 401, body = """{"error":"secret details"}""")
        val error = assertThrows(ProviderException::class.java) { UsageService(ProviderApi(http)).fetch(Provider.CLAUDE, Credential("t")) }
        assertEquals(401, error.statusCode)
        assertEquals("O login expirou. Remova a conta e entre de novo.", error.message)
    }
}
