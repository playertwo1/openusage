package com.openusage.mobile.core

import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

class UsageTest {
    private fun json(text: String) = parseJson(text)

    @Test
    fun claudeMapsWindowsExtraUsageAndPlan() {
        val usage =
            json(
                """{
            "five_hour":{"utilization":42.5,"resets_at":"2026-12-12T15:00:00Z"},
            "seven_day":{"utilization":10,"resets_at":"2026-12-15T00:00:00+00:00"},
            "seven_day_sonnet":null,
            "limits":[{"kind":"weekly_scoped","scope":{"model":{"display_name":"Fable"}},"percent":5}],
            "extra_usage":{"is_enabled":true,"used_credits":1250,"monthly_limit":5000}
        }""",
            )
        val profile = json("""{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_20x"}}""")
        val snapshot = UsageMappers.claude(usage, profile)
        assertEquals("Max 20x", snapshot.plan)
        assertEquals(listOf("Session", "Weekly", "Fable", "Extra Usage"), snapshot.metrics.map { it.label })
        assertEquals(42.5, snapshot.metrics[0].value, 0.0)
        assertEquals(
            java.time.Instant
                .parse("2026-12-12T15:00:00Z")
                .toEpochMilli(),
            snapshot.metrics[0].resetsAtMillis,
        )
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
        val body =
            json(
                """{
            "plan_type":"pro",
            "rate_limit":{
                "primary_window":{"used_percent":80,"limit_window_seconds":604800,"reset_after_seconds":60},
                "secondary_window":{"used_percent":20,"limit_window_seconds":18000,"reset_at":1765555200}
            },
            "credits":{"balance":"12.9"},
            "rate_limit_reset_credits":{"available_count":2}
        }""",
            )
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
        val summary =
            json(
                """{"response":{"groups":[
            {"displayName":"Gemini","buckets":[
                {"bucketId":"gemini-5h","remainingFraction":0.75,"resetTime":"2026-12-12T17:00:00Z"},
                {"bucketId":"gemini-weekly","remainingFraction":0.5}
            ]},
            {"displayName":"Gemini 4 Argon","buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.9}]},
            {"displayName":"Claude","buckets":[{"bucketId":"3p-5h","remainingFraction":1},{"bucketId":"3p-weekly","remainingFraction":0}]}
        ]}}""",
            )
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
        val body =
            json(
                """{"config":{
            "currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-12-07T00:00:00Z","end":"2026-12-14T00:00:00Z"},
            "creditUsagePercent":33.3,
            "onDemandCap":{"val":25}
        }}""",
            )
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
    fun serviceSendsProviderHeaders() =
        runBlocking {
            val http =
                FakeHttp()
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
        val http =
            FakeHttp()
                .on("https://api.anthropic.com/api/oauth/usage", status = 401, body = """{"error":"secret details"}""")
                .on(ProviderLogin.CLAUDE_PROFILE, status = 200, body = """{"organization":{"organization_type":"claude_max"}}""")
        val error =
            assertThrows(ProviderException::class.java) {
                runBlocking { UsageService(ProviderApi(http)).fetch(Provider.CLAUDE, Credential("t")) }
            }
        assertEquals(401, error.statusCode)
        assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", error.message)
    }

    @Test
    fun hourlyCacheReusesAccountIdKeyAcrossTokenRotationsAndFallsBackToIdentity() =
        runBlocking {
            var now = 1_000_000L
            val profileCalls = AtomicInteger(0)
            val claudeUsage = """{"five_hour":{"utilization":12}}"""
            val claudeProfile = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}"""
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = claudeUsage)
                    .on(ProviderLogin.CLAUDE_PROFILE) {
                        profileCalls.incrementAndGet()
                        HttpResponse(200, claudeProfile)
                    }
            val service = UsageService(ProviderApi(http)) { now }

            val first = service.fetch(Provider.CLAUDE, Credential("tok-1"), accountId = "acct-1")
            val second = service.fetch(Provider.CLAUDE, Credential("tok-2"), accountId = "acct-1")
            assertEquals("Max 5x", first.plan)
            assertEquals("Max 5x", second.plan)
            assertEquals(1, profileCalls.get())
            assertEquals(1, service.hourlyCacheSize)

            // Fallback to Credential.IDENTITY when accountId is omitted.
            val identity = mapOf(Credential.IDENTITY to "user@example.com")
            service.fetch(Provider.CLAUDE, Credential("tok-a", extras = identity))
            service.fetch(Provider.CLAUDE, Credential("tok-b", extras = identity))
            assertEquals(2, profileCalls.get())
            assertEquals(2, service.hourlyCacheSize)
        }

    @Test
    fun hourlyCachePrunesExpiredEntriesOnUpdate() =
        runBlocking {
            var now = 1_000_000L
            val claudeUsage = """{"five_hour":{"utilization":12}}"""
            val claudeProfile = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}"""
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = claudeUsage)
                    .on(ProviderLogin.CLAUDE_PROFILE, body = claudeProfile)
            val service = UsageService(ProviderApi(http)) { now }

            service.fetch(Provider.CLAUDE, Credential("tok-1"), accountId = "acct-old")
            assertEquals(1, service.hourlyCacheSize)

            // Advance past the 1-hour TTL and write a different account's entry; the expired entry must be pruned.
            now += 3_600_000L
            service.fetch(Provider.CLAUDE, Credential("tok-2"), accountId = "acct-new")
            assertEquals(1, service.hourlyCacheSize)
        }

    @Test
    fun forgetAccountRemovesOnlyThatAccountsCachedEntries() =
        runBlocking {
            val claudeProfileCalls = AtomicInteger(0)
            val grokPlanCalls = AtomicInteger(0)
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = """{"five_hour":{"utilization":12}}""")
                    .on(ProviderLogin.CLAUDE_PROFILE) {
                        claudeProfileCalls.incrementAndGet()
                        HttpResponse(200, """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""")
                    }.on("https://cli-chat-proxy.grok.com/v1/billing", body = """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":1,"end":2}}}""")
                    .on("https://cli-chat-proxy.grok.com/v1/settings") {
                        grokPlanCalls.incrementAndGet()
                        HttpResponse(200, """{"subscription_tier_display":"SuperGrok"}""")
                    }
            val service = UsageService(ProviderApi(http)) { 1_000_000L }

            service.fetch(Provider.CLAUDE, Credential("tok-1"), accountId = "acct-1")
            service.fetch(Provider.GROK, Credential("tok-1"), accountId = "acct-1")
            service.fetch(Provider.CLAUDE, Credential("tok-2"), accountId = "acct-2")
            assertEquals(3, service.hourlyCacheSize)

            service.forgetAccount("acct-1")
            assertEquals(1, service.hourlyCacheSize)

            // acct-2 stays cached; acct-1 re-queries both endpoints.
            service.fetch(Provider.CLAUDE, Credential("tok-2"), accountId = "acct-2")
            assertEquals(2, claudeProfileCalls.get())
            service.fetch(Provider.CLAUDE, Credential("tok-1"), accountId = "acct-1")
            service.fetch(Provider.GROK, Credential("tok-1"), accountId = "acct-1")
            assertEquals(3, claudeProfileCalls.get())
            assertEquals(2, grokPlanCalls.get())
        }

    @Test
    fun claudeFetchesUsageAndProfileConcurrentlyOnCacheMiss() =
        runBlocking {
            val bothRunning = CountDownLatch(2)
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage") {
                        bothRunning.countDown()
                        assertTrue("Usage and profile must overlap concurrently", bothRunning.await(2, TimeUnit.SECONDS))
                        HttpResponse(200, """{"five_hour":{"utilization":25}}""")
                    }.on(ProviderLogin.CLAUDE_PROFILE) {
                        bothRunning.countDown()
                        assertTrue("Profile and usage must overlap concurrently", bothRunning.await(2, TimeUnit.SECONDS))
                        HttpResponse(200, """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""")
                    }
            val service = UsageService(ProviderApi(http))
            val snapshot = service.fetch(Provider.CLAUDE, Credential("tok"), accountId = "acct-concurrent")
            assertEquals("Max 5x", snapshot.plan)
            assertEquals(25.0, snapshot.metrics.first().value, 0.0)
        }

    @Test
    fun grokFetchesBillingAndSettingsConcurrentlyOnCacheMiss() =
        runBlocking {
            val bothRunning = CountDownLatch(2)
            val http =
                FakeHttp()
                    .on("https://cli-chat-proxy.grok.com/v1/billing") {
                        bothRunning.countDown()
                        assertTrue("Billing and settings must overlap concurrently", bothRunning.await(2, TimeUnit.SECONDS))
                        HttpResponse(200, """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":1,"end":2},"creditUsagePercent":40}}""")
                    }.on("https://cli-chat-proxy.grok.com/v1/settings") {
                        bothRunning.countDown()
                        assertTrue("Settings and billing must overlap concurrently", bothRunning.await(2, TimeUnit.SECONDS))
                        HttpResponse(200, """{"subscription_tier_display":"SuperGrok"}""")
                    }
            val service = UsageService(ProviderApi(http))
            val snapshot = service.fetch(Provider.GROK, Credential("tok"), accountId = "grok-concurrent")
            assertEquals("SuperGrok", snapshot.plan)
            assertEquals(40.0, snapshot.metrics.first().value, 0.0)
        }

    @Test
    fun claudeAndGrokPreserveErrorPrecedence() =
        runBlocking {
            // Primary failure propagates even if secondary returns 401.
            val primaryFails =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", status = 503, body = "")
                    .on(ProviderLogin.CLAUDE_PROFILE, status = 401, body = "")
            val primaryErr =
                assertThrows(ProviderException::class.java) {
                    runBlocking { UsageService(ProviderApi(primaryFails)).fetch(Provider.CLAUDE, Credential("tok"), accountId = "c-err") }
                }
            assertEquals(503, primaryErr.statusCode)

            // Secondary 401 rethrows 401 when primary succeeds (Claude).
            val claudeSecondary401 =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", status = 200, body = """{"five_hour":{"utilization":10}}""")
                    .on(ProviderLogin.CLAUDE_PROFILE, status = 401, body = "")
            val secondary401Err =
                assertThrows(ProviderException::class.java) {
                    runBlocking { UsageService(ProviderApi(claudeSecondary401)).fetch(Provider.CLAUDE, Credential("tok"), accountId = "c-401") }
                }
            assertEquals(401, secondary401Err.statusCode)

            // Secondary 401 rethrows 401 when primary succeeds (Grok).
            val grokSecondary401 =
                FakeHttp()
                    .on("https://cli-chat-proxy.grok.com/v1/billing", status = 200, body = """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":1,"end":2}}}""")
                    .on("https://cli-chat-proxy.grok.com/v1/settings", status = 401, body = "")
            val grok401Err =
                assertThrows(ProviderException::class.java) {
                    runBlocking { UsageService(ProviderApi(grokSecondary401)).fetch(Provider.GROK, Credential("tok"), accountId = "g-401") }
                }
            assertEquals(401, grok401Err.statusCode)

            // Secondary 500 keeps previous cached plan on cache expiry (or null when uncached).
            var now = 1_000_000L
            var failSettings = false
            val grokCachedHttp =
                FakeHttp()
                    .on("https://cli-chat-proxy.grok.com/v1/billing", body = """{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":1,"end":2}}}""")
                    .on("https://cli-chat-proxy.grok.com/v1/settings") {
                        if (failSettings) HttpResponse(500, "") else HttpResponse(200, """{"subscription_tier_display":"SuperGrok"}""")
                    }
            val service = UsageService(ProviderApi(grokCachedHttp)) { now }
            assertEquals("SuperGrok", service.fetch(Provider.GROK, Credential("tok"), accountId = "g-cache").plan)
            now += 3_600_000L
            failSettings = true
            assertEquals("SuperGrok", service.fetch(Provider.GROK, Credential("tok"), accountId = "g-cache").plan)
        }

    @Test
    fun antigravityHedgesLoadCodeAssistWhenPrimaryStalls() =
        runBlocking {
            val completeSummary = """{"response":{"groups":[
            {"displayName":"Gemini","buckets":[
                {"bucketId":"gemini-5h","remainingFraction":0.75},
                {"bucketId":"gemini-weekly","remainingFraction":0.5}
            ]},
            {"displayName":"Claude","buckets":[
                {"bucketId":"3p-5h","remainingFraction":0.8},
                {"bucketId":"3p-weekly","remainingFraction":0.9}
            ]}
        ]}}"""
            val http =
                FakeHttp()
                    .on("https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist") {
                        Thread.sleep(5_000)
                        HttpResponse(503, "")
                    }.on("https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist") {
                        HttpResponse(200, """{"cloudaicompanionProject":"proj-1","paidTier":{"id":"g1-pro-tier"}}""")
                    }.on("https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary", body = completeSummary)

            val service = UsageService(ProviderApi(http), hedgeDelayMillis = 50L)
            val start = System.currentTimeMillis()
            val snapshot = service.fetch(Provider.ANTIGRAVITY, Credential("tok"), accountId = "ag-hedge")
            val elapsed = System.currentTimeMillis() - start

            assertEquals("Google AI Pro", snapshot.plan)
            assertTrue("Expected hedged failover well below 5000ms stall, got ${elapsed}ms", elapsed < 2_000L)
            // Complete daily summary must return without calling CLOUD_CODE for retrieveUserQuotaSummary.
            assertEquals(0, http.sent.count { it.url == "https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary" })
        }

    @Test
    fun antigravityPropagatesAuthFailureOnLoadCodeAssistImmediately() {
        val http =
            FakeHttp()
                .on("https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", status = 401, body = "")
                .on("https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", status = 200, body = """{"paidTier":{"id":"g1-pro-tier"}}""")
        val service = UsageService(ProviderApi(http), hedgeDelayMillis = 50L)
        val error =
            assertThrows(ProviderException::class.java) {
                runBlocking { service.fetch(Provider.ANTIGRAVITY, Credential("tok"), accountId = "ag-401") }
            }
        assertEquals(401, error.statusCode)
        assertEquals(0, http.sent.count { it.url.startsWith("https://daily-cloudcode-pa.googleapis.com") })
    }

    @Test
    fun antigravityMergesQuotaSummariesInDeterministicDailyThenCloudOrder() =
        runBlocking {
            // DAILY_CLOUD_CODE is slower than hedgeDelayMillis + CLOUD_CODE, and both return partial summaries
            // with overlapping gemini-5h values. DAILY_CLOUD_CODE's gemini-5h (remaining=0.2 -> 80% used) MUST win
            // over CLOUD_CODE's gemini-5h (remaining=0.9 -> 10% used).
            val dailyPartial = """{"response":{"groups":[
            {"displayName":"Gemini","buckets":[
                {"bucketId":"gemini-5h","remainingFraction":0.2},
                {"bucketId":"gemini-weekly","remainingFraction":0.4}
            ]},
            {"displayName":"Gemini 4 Argon","buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.3}]}
        ]}}"""
            val cloudPartial = """{"response":{"groups":[
            {"displayName":"Gemini","buckets":[
                {"bucketId":"gemini-5h","remainingFraction":0.9}
            ]},
            {"displayName":"Gemini 4 Argon","buckets":[{"bucketId":"argon-weekly","window":"weekly","remainingFraction":0.8}]},
            {"displayName":"Claude","buckets":[
                {"bucketId":"3p-5h","remainingFraction":0.7},
                {"bucketId":"3p-weekly","remainingFraction":0.6}
            ]}
        ]}}"""
            val cloudFinished = CountDownLatch(1)
            val http =
                FakeHttp()
                    .on("https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist", body = """{"paidTier":{"id":"g1-ultra-tier"}}""")
                    .on("https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary") {
                        // Wait until CLOUD_CODE has definitely responded first.
                        assertTrue("CLOUD_CODE should have been hedged and responded first", cloudFinished.await(2, TimeUnit.SECONDS))
                        HttpResponse(200, dailyPartial)
                    }.on("https://cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary") {
                        cloudFinished.countDown()
                        HttpResponse(200, cloudPartial)
                    }

            val service = UsageService(ProviderApi(http), hedgeDelayMillis = 30L)
            val snapshot = service.fetch(Provider.ANTIGRAVITY, Credential("tok"), accountId = "ag-order")

            val byLabel = snapshot.metrics.associateBy { it.label }
            assertEquals(80.0, byLabel.getValue("Gemini 5h").value, 1e-9)
            assertEquals(60.0, byLabel.getValue("Gemini").value, 1e-9)
            assertEquals(70.0, byLabel.getValue("Argon").value, 1e-9)
            assertEquals(30.0, byLabel.getValue("Claude 5h").value, 1e-9)
            assertEquals(40.0, byLabel.getValue("Claude Weekly").value, 1e-9)
        }

    @Test
    fun antigravityHedgedWinnerCancelsUninterruptibleLosingHttpCall() =
        runBlocking {
            val cancelTriggered = CountDownLatch(1)
            val fullSummary =
                """{"response":{"groups":[
                {"displayName":"Gemini","buckets":[
                    {"bucketId":"gemini-5h","remainingFraction":0.8},
                    {"bucketId":"gemini-weekly","remainingFraction":0.7}
                ]},
                {"displayName":"Claude","buckets":[
                    {"bucketId":"3p-5h","remainingFraction":0.9},
                    {"bucketId":"3p-weekly","remainingFraction":0.6}
                ]}
            ]}}"""
            val http =
                object : HttpClient {
                    override fun send(request: HttpRequest): HttpResponse = send(request, null)

                    override fun send(
                        request: HttpRequest,
                        cancellation: HttpCancellation?,
                    ): HttpResponse =
                        when (request.url) {
                            "https://cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" -> {
                                // Simulate an uninterruptible socket read that ONLY unblocks on HttpCancellation.
                                val unblock = CountDownLatch(1)
                                cancellation?.onCancel {
                                    cancelTriggered.countDown()
                                    unblock.countDown()
                                }
                                val deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(10)
                                while (unblock.count > 0 && System.nanoTime() < deadline) {
                                    try {
                                        unblock.await(100, TimeUnit.MILLISECONDS)
                                    } catch (_: InterruptedException) {
                                        // Intentionally ignore thread interrupt to verify HttpCancellation unblocks it.
                                    }
                                }
                                throw java.io.InterruptedIOException("cancelled")
                            }
                            "https://daily-cloudcode-pa.googleapis.com/v1internal:loadCodeAssist" ->
                                HttpResponse(200, """{"paidTier":{"id":"g1-pro-tier"}}""")
                            "https://daily-cloudcode-pa.googleapis.com/v1internal:retrieveUserQuotaSummary" ->
                                HttpResponse(200, fullSummary)
                            else -> error("Unexpected URL: ${request.url}")
                        }
                }

            val service = UsageService(ProviderApi(http), hedgeDelayMillis = 30L)
            val start = System.currentTimeMillis()
            val snapshot = service.fetch(Provider.ANTIGRAVITY, Credential("tok"), accountId = "ag-cancel")
            val elapsed = System.currentTimeMillis() - start

            assertEquals("Google AI Pro", snapshot.plan)
            assertTrue("Losing hedged request must receive HttpCancellation", cancelTriggered.await(1, TimeUnit.SECONDS))
            assertTrue("Expected hedged failover to finish promptly (< 2000ms), took ${elapsed}ms", elapsed < 2_000L)
        }
}
