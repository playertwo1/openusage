package com.openusage.mobile.core

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

class AccountRepositoryTest {
    private val codexUsage = """{"rate_limit":{"primary_window":{"used_percent":7,"limit_window_seconds":18000}}}"""

    private fun repository(
        http: FakeHttp,
        store: SecretStore = MemorySecretStore(),
        now: Long = 10_000_000L,
    ): AccountRepository {
        val api = ProviderApi(http)
        return AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
    }

    @Test
    fun addsAtTheBottomAndReplacesTheSameAccount() =
        runTest {
            val repo = repository(FakeHttp())
            repo.add(Provider.CLAUDE, LoginResult("a", Credential("1", extras = mapOf(Credential.IDENTITY to "x"))))
            repo.add(Provider.GROK, LoginResult("b", Credential("2", extras = mapOf(Credential.IDENTITY to "y"))))
            repo.add(Provider.CLAUDE, LoginResult("a2", Credential("3", extras = mapOf(Credential.IDENTITY to "x"))))
            assertEquals(listOf("a2", "b"), repo.accounts.value.map { it.label })
            assertEquals(
                "3",
                repo.accounts.value[0]
                    .credential.accessToken,
            )
        }

    @Test
    fun persistsAndReloads() =
        runTest {
            val store = MemorySecretStore()
            repository(FakeHttp(), store).add(Provider.CODEX, LoginResult("c", Credential("t", "r", 5)))
            val reloadedRepo = repository(FakeHttp(), store)
            reloadedRepo.ensureLoaded()
            val reloaded = reloadedRepo.accounts.value.single()
            assertEquals("c", reloaded.label)
            assertEquals("r", reloaded.credential.refreshToken)
        }

    @Test
    fun refreshesAnExpiringTokenBeforeReading() =
        runTest {
            val http =
                FakeHttp()
                    .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","expires_in":3600}""")
                    .on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
            val repo = repository(http)
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("stale", "r", 10_000_000L)))
            repo.refresh(account.id)
            val updated = repo.accounts.value.single()
            assertEquals("fresh", updated.credential.accessToken)
            assertEquals("r", updated.credential.refreshToken)
            assertEquals(
                7.0,
                updated.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals("Bearer fresh", http.sent.last().headers["Authorization"])
            assertNull(updated.lastError)
        }

    @Test
    fun retriesOnceAfterAnUnexpectedUnauthorized() =
        runTest {
            var reads = 0
            val http =
                FakeHttp()
                    .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh"}""")
                    .on("https://chatgpt.com/backend-api/wham/usage") {
                        reads++
                        if (reads == 1) HttpResponse(401, "") else HttpResponse(200, codexUsage)
                    }
            val repo = repository(http)
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("old", "r", null)))
            repo.refresh(account.id)
            assertEquals(
                "fresh",
                repo.accounts.value
                    .single()
                    .credential.accessToken,
            )
            assertEquals(2, reads)
        }

    @Test
    fun aFailureKeepsTheLastSnapshotAndShowsTheReason() =
        runTest {
            var fail = false
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
                    if (fail) HttpResponse(429, "") else HttpResponse(200, codexUsage)
                }
            val repo = repository(http)
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
            repo.refresh(account.id)
            fail = true
            repo.refresh(account.id)
            val updated = repo.accounts.value.single()
            assertEquals(
                7.0,
                updated.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals("O provedor está limitando as consultas. Tente mais tarde.", updated.lastError)
        }

    @Test
    fun aRateLimitWaitsBeforeTheNextRead() =
        runTest {
            var now = 10_000_000L
            var reads = 0
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
                    reads++
                    HttpResponse(429, "")
                }
            val api = ProviderApi(http)
            val repo = AccountRepository(MemorySecretStore(), ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
            val first = repo.refresh(account.id)
            assertTrue(first is RefreshResult.Failed)
            val skipped = repo.refresh(account.id)
            assertTrue(skipped is RefreshResult.RateLimited)
            assertEquals(now + 15 * 60_000L, (skipped as RefreshResult.RateLimited).retryAfterMillis)
            assertEquals(1, reads)
            assertTrue(repo.refresh("missing-id") is RefreshResult.NotFound)
            now += 16 * 60_000
            val afterCooldown = repo.refresh(account.id)
            assertTrue(afterCooldown is RefreshResult.Failed)
            assertEquals(2, reads)
        }

    @Test
    fun anUnreadableStoreStartsEmptyAndSaysSo() =
        runTest {
            val store =
                object : SecretStore {
                    override fun read(): String = error("bad tag")

                    override fun write(text: String) = Unit
                }
            val repo = repository(FakeHttp(), store)
            assertFalse(repo.isLoaded.value)
            assertNull(repo.loadError.value)
            repo.ensureLoaded()
            assertTrue(repo.isLoaded.value)
            assertEquals(emptyList<Account>(), repo.accounts.value)
            assertEquals(true, repo.loadError.value != null)
        }

    @Test
    fun alertsFireAfterTheFirstReadOnly() =
        runTest {
            var used = 85
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
                    HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
                }
            val fired = mutableListOf<Int>()
            val api = ProviderApi(http)
            val repo =
                AccountRepository(
                    MemorySecretStore(),
                    ProviderLogin(api) { 0L },
                    UsageService(api) { 0L },
                    clock = { 0L },
                    onAlerts = { _, alerts -> fired += alerts.map { it.threshold } },
                )
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
            repo.refresh(account.id)
            assertEquals(emptyList<Int>(), fired)
            used = 96
            repo.refresh(account.id)
            assertEquals("85% used marked 20% remaining silently; 96% used crosses 10%", listOf(10), fired)
        }

    @Test
    fun staleSuccessDoesNotOverwriteReplacedCredentialOrFireAlerts() =
        runTest {
            val requestStarted = CountDownLatch(1)
            val releaseRequest = CountDownLatch(1)
            var usageReads = 0
            val http =
                FakeHttp()
                    .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"stale-refreshed","refresh_token":"stale-r","expires_in":3600}""")
                    .on("https://chatgpt.com/backend-api/wham/usage") {
                        usageReads++
                        if (usageReads == 1) {
                            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":85,"limit_window_seconds":18000,"reset_at":20000}}}""")
                        } else {
                            requestStarted.countDown()
                            assertTrue(releaseRequest.await(5, TimeUnit.SECONDS))
                            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":96,"limit_window_seconds":18000,"reset_at":20000}}}""")
                        }
                    }
            val fired = mutableListOf<Int>()
            var now = 10_000_000L
            val api = ProviderApi(http)
            val repo =
                AccountRepository(
                    MemorySecretStore(),
                    ProviderLogin(api) { now },
                    UsageService(api) { now },
                    clock = { now },
                    onAlerts = { _, alerts -> fired += alerts.map { it.threshold } },
                )
            val identity = mapOf(Credential.IDENTITY to "x")
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("old", "old-r", now + 600_000L, identity)))
            repo.refresh(account.id)
            assertEquals(emptyList<Int>(), fired)

            // Advance time so the second refresh rotates the old token before hitting the usage endpoint.
            now += 600_000L
            val inFlight = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(requestStarted.await(5, TimeUnit.SECONDS))

            repo.add(Provider.CODEX, LoginResult("c2", Credential("fresh", "fresh-r", now + 3_600_000L, identity)))
            releaseRequest.countDown()
            inFlight.join()

            val updated = repo.accounts.value.single()
            assertEquals("c2", updated.label)
            assertEquals("fresh", updated.credential.accessToken)
            assertEquals("fresh-r", updated.credential.refreshToken)
            assertEquals(
                85.0,
                updated.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals(emptyList<Int>(), fired)
        }

    @Test
    fun staleRateLimitFailureDoesNotBlockQueuedPostLoginRefresh() =
        runTest {
            val requestStarted = CountDownLatch(1)
            val releaseRequest = CountDownLatch(1)
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
                    if (req.headers["Authorization"] == "Bearer old") {
                        requestStarted.countDown()
                        assertTrue(releaseRequest.await(5, TimeUnit.SECONDS))
                        HttpResponse(429, "")
                    } else {
                        HttpResponse(200, codexUsage)
                    }
                }
            val repo = repository(http)
            val identity = mapOf(Credential.IDENTITY to "x")
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("old", extras = identity)))

            val inFlight = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(requestStarted.await(5, TimeUnit.SECONDS))

            // Sign-in persists fresh credentials immediately without waiting on the in-flight refresh.
            val replaced = repo.add(Provider.CODEX, LoginResult("c", Credential("fresh", extras = identity)))
            val postLoginRefresh = launch(Dispatchers.Default) { repo.refresh(replaced.id) }

            releaseRequest.countDown()
            inFlight.join()
            postLoginRefresh.join()

            val updated = repo.accounts.value.single()
            assertEquals("fresh", updated.credential.accessToken)
            assertNull(updated.lastError)
            assertNull(updated.retryAfterMillis)
            assertEquals(
                7.0,
                updated.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals(listOf("Bearer old", "Bearer fresh"), http.sent.map { it.headers["Authorization"] })
        }

    @Test
    fun reSignInWithIdenticalCredentialDiscardsStaleRateLimitFailure() =
        runTest {
            val requestStarted = CountDownLatch(1)
            val releaseRequest = CountDownLatch(1)
            var calls = 0
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
                    calls++
                    if (calls == 1) {
                        requestStarted.countDown()
                        assertTrue(releaseRequest.await(5, TimeUnit.SECONDS))
                        HttpResponse(429, "")
                    } else {
                        HttpResponse(200, codexUsage)
                    }
                }
            val repo = repository(http)
            val credential = Credential("same", extras = mapOf(Credential.IDENTITY to "x"))
            val account = repo.add(Provider.CODEX, LoginResult("c", credential))

            val inFlight = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(requestStarted.await(5, TimeUnit.SECONDS))

            repo.add(Provider.CODEX, LoginResult("c", credential))
            releaseRequest.countDown()
            inFlight.join()

            val afterStale = repo.accounts.value.single()
            assertNull(afterStale.lastError)
            assertNull(afterStale.retryAfterMillis)

            repo.refresh(account.id)
            val updated = repo.accounts.value.single()
            assertEquals(2, calls)
            assertNull(updated.lastError)
            assertEquals(
                7.0,
                updated.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
        }

    @Test
    fun replacingOrRemovingOneAccountDuringRefreshLeavesSecondAccountUntouched() =
        runTest {
            val accountAStarted = CountDownLatch(1)
            val releaseAccountA = CountDownLatch(1)
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
                    when (req.headers["Authorization"]) {
                        "Bearer a-old" -> {
                            accountAStarted.countDown()
                            assertTrue(releaseAccountA.await(5, TimeUnit.SECONDS))
                            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":99,"limit_window_seconds":18000}}}""")
                        }
                        "Bearer b-token" -> HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":12,"limit_window_seconds":18000}}}""")
                        else -> HttpResponse(200, codexUsage)
                    }
                }
            val repo = repository(http)
            val accountA = repo.add(Provider.CODEX, LoginResult("Conta A", Credential("a-old", extras = mapOf(Credential.IDENTITY to "id-a"))))
            val accountB = repo.add(Provider.CODEX, LoginResult("Conta B", Credential("b-token", extras = mapOf(Credential.IDENTITY to "id-b"))))
            repo.refresh(accountB.id)

            // Start refresh on A, then replace A's credential while in flight.
            val inFlightReplace = launch(Dispatchers.Default) { repo.refresh(accountA.id) }
            assertTrue(accountAStarted.await(5, TimeUnit.SECONDS))
            repo.add(Provider.CODEX, LoginResult("Conta A nova", Credential("a-fresh", extras = mapOf(Credential.IDENTITY to "id-a"))))
            releaseAccountA.countDown()
            inFlightReplace.join()

            val afterReplaceA = repo.accounts.value.first { it.id == accountA.id }
            val afterReplaceB = repo.accounts.value.first { it.id == accountB.id }
            assertEquals("a-fresh", afterReplaceA.credential.accessToken)
            assertNull(afterReplaceA.lastSnapshot)
            assertEquals("b-token", afterReplaceB.credential.accessToken)
            assertEquals(
                12.0,
                afterReplaceB.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )

            // Now start a refresh on A with another slow request and remove A mid-flight.
            val removeStarted = CountDownLatch(1)
            val releaseRemove = CountDownLatch(1)
            val httpRemove =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
                    when (req.headers["Authorization"]) {
                        "Bearer a-slow" -> {
                            removeStarted.countDown()
                            assertTrue(releaseRemove.await(5, TimeUnit.SECONDS))
                            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":55,"limit_window_seconds":18000}}}""")
                        }
                        else -> HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":25,"limit_window_seconds":18000}}}""")
                    }
                }
            val repo2 = repository(httpRemove)
            val a2 = repo2.add(Provider.CODEX, LoginResult("Conta A", Credential("a-slow", extras = mapOf(Credential.IDENTITY to "id-a"))))
            val b2 = repo2.add(Provider.CODEX, LoginResult("Conta B", Credential("b-token", extras = mapOf(Credential.IDENTITY to "id-b"))))
            repo2.refresh(b2.id)

            val inFlightRemove = launch(Dispatchers.Default) { repo2.refresh(a2.id) }
            assertTrue(removeStarted.await(5, TimeUnit.SECONDS))
            repo2.remove(a2.id)
            releaseRemove.countDown()
            inFlightRemove.join()

            val remaining = repo2.accounts.value.single()
            assertEquals(b2.id, remaining.id)
            assertEquals("b-token", remaining.credential.accessToken)
            assertEquals(
                25.0,
                remaining.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
        }

    @Test
    fun saveExecutesStoreWriteOnInjectedIoDispatcher() =
        runTest {
            val callerThread = Thread.currentThread().name
            val writeThreads = mutableListOf<String>()
            val store =
                object : SecretStore {
                    var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        writeThreads += Thread.currentThread().name
                        value = text
                    }
                }
            val executor =
                Executors.newSingleThreadExecutor { runnable ->
                    Thread(runnable, "test-io-dispatcher")
                }
            try {
                val ioDispatcher = executor.asCoroutineDispatcher()
                var now = 10_000_000L
                val http =
                    FakeHttp().on(
                        "https://chatgpt.com/backend-api/wham/usage",
                        body = """{"rate_limit":{"primary_window":{"used_percent":15,"limit_window_seconds":604800,"reset_at":10060}}}""",
                    )
                val api = ProviderApi(http)
                val repo =
                    AccountRepository(
                        store = store,
                        login = ProviderLogin(api) { now },
                        usage = UsageService(api) { now },
                        clock = { now },
                        ioDispatcher = ioDispatcher,
                    )

                val account = repo.add(Provider.CODEX, LoginResult("c", Credential("tok")))
                repo.refresh(account.id)
                now += 120_000L
                repo.checkWeeklyRenewals()
                repo.remove(account.id)

                assertTrue("Expected at least 3 store writes (add, refresh, remove)", writeThreads.size >= 3)
                writeThreads.forEach { threadName ->
                    assertEquals("test-io-dispatcher", threadName)
                    assertNotEquals(callerThread, threadName)
                }
            } finally {
                executor.shutdownNow()
            }
        }

    @Test
    fun removeAndReSignInForgetAccountFromUsageCache() =
        runTest {
            var profileCalls = 0
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = """{"five_hour":{"utilization":12}}""")
                    .on(ProviderLogin.CLAUDE_PROFILE) {
                        profileCalls++
                        HttpResponse(200, """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""")
                    }
            val api = ProviderApi(http)
            val usage = UsageService(api) { 10_000_000L }
            val repo = AccountRepository(MemorySecretStore(), ProviderLogin(api) { 10_000_000L }, usage, clock = { 10_000_000L })

            val identity = mapOf(Credential.IDENTITY to "claude-user")
            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("tok-1", extras = identity)))
            repo.refresh(account.id)
            assertEquals(1, profileCalls)
            assertEquals(1, usage.hourlyCacheSize)

            // Re-signing in to the same account must clear its cached hourly profile.
            repo.add(Provider.CLAUDE, LoginResult("c", Credential("tok-2", extras = identity)))
            assertEquals(0, usage.hourlyCacheSize)

            repo.refresh(account.id)
            assertEquals(2, profileCalls)
            assertEquals(1, usage.hourlyCacheSize)

            // Removing the account must also clear its cached hourly profile.
            repo.remove(account.id)
            assertEquals(0, usage.hourlyCacheSize)
        }

    @Test
    fun cancellingAddMidWriteStillCommitsStateGenerationAndUsageCache() =
        runTest {
            val refreshStarted = CountDownLatch(1)
            val releaseRefresh = CountDownLatch(1)
            val writeStarted = CountDownLatch(1)
            val releaseWrite = CountDownLatch(1)
            val blockNextWrite = AtomicBoolean(false)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (blockNextWrite.compareAndSet(true, false)) {
                            writeStarted.countDown()
                            assertTrue(releaseWrite.await(5, TimeUnit.SECONDS))
                        }
                        value = text
                    }
                }
            var usageCalls = 0
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage") {
                        usageCalls++
                        if (usageCalls == 1) {
                            HttpResponse(200, """{"five_hour":{"utilization":12}}""")
                        } else {
                            refreshStarted.countDown()
                            assertTrue(releaseRefresh.await(5, TimeUnit.SECONDS))
                            HttpResponse(429, "")
                        }
                    }.on(
                        ProviderLogin.CLAUDE_PROFILE,
                        body = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""",
                    )
            val api = ProviderApi(http)
            val usage = UsageService(api) { 10_000_000L }
            val repo = AccountRepository(store, ProviderLogin(api) { 10_000_000L }, usage, clock = { 10_000_000L })

            val identity = mapOf(Credential.IDENTITY to "claude-user")
            val credential = Credential("tok-1", extras = identity)
            val account = repo.add(Provider.CLAUDE, LoginResult("c", credential))
            repo.refresh(account.id)
            assertEquals(1, usage.hourlyCacheSize)

            // Start a refresh with the same credential that will fail with 429 after re-sign-in completes.
            val staleRefresh = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(refreshStarted.await(5, TimeUnit.SECONDS))

            blockNextWrite.set(true)
            val addJob =
                launch(Dispatchers.Default) {
                    repo.add(Provider.CLAUDE, LoginResult("c-updated", credential))
                }
            assertTrue(writeStarted.await(5, TimeUnit.SECONDS))
            addJob.cancel()
            releaseWrite.countDown()
            addJob.join()

            assertTrue(addJob.isCancelled)
            assertEquals(
                "c-updated",
                repo.accounts.value
                    .single()
                    .label,
            )
            val persisted = repository(FakeHttp(), store).also { it.ensureLoaded() }
            assertEquals(
                "c-updated",
                persisted.accounts.value
                    .single()
                    .label,
            )
            assertEquals(0, usage.hourlyCacheSize)

            // Releasing the stale 429 refresh must be discarded because credentialGenerations was bumped.
            releaseRefresh.countDown()
            staleRefresh.join()
            val afterStale = repo.accounts.value.single()
            assertNull(afterStale.lastError)
            assertNull(afterStale.retryAfterMillis)
        }

    @Test
    fun cancellingRemoveMidWriteStillCommitsStateAndClearsUsageCache() =
        runTest {
            val writeStarted = CountDownLatch(1)
            val releaseWrite = CountDownLatch(1)
            val blockNextWrite = AtomicBoolean(false)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (blockNextWrite.compareAndSet(true, false)) {
                            writeStarted.countDown()
                            assertTrue(releaseWrite.await(5, TimeUnit.SECONDS))
                        }
                        value = text
                    }
                }
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = """{"five_hour":{"utilization":12}}""")
                    .on(
                        ProviderLogin.CLAUDE_PROFILE,
                        body = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""",
                    )
            val api = ProviderApi(http)
            val usage = UsageService(api) { 10_000_000L }
            val repo = AccountRepository(store, ProviderLogin(api) { 10_000_000L }, usage, clock = { 10_000_000L })

            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("tok-1")))
            repo.refresh(account.id)
            assertEquals(1, usage.hourlyCacheSize)

            blockNextWrite.set(true)
            val removeJob = launch(Dispatchers.Default) { repo.remove(account.id) }
            assertTrue(writeStarted.await(5, TimeUnit.SECONDS))
            removeJob.cancel()
            releaseWrite.countDown()
            removeJob.join()

            assertTrue(removeJob.isCancelled)
            assertEquals(emptyList<Account>(), repo.accounts.value)
            val persisted = repository(FakeHttp(), store).also { it.ensureLoaded() }
            assertEquals(emptyList<Account>(), persisted.accounts.value)
            assertEquals(0, usage.hourlyCacheSize)
        }

    @Test
    fun cancellingRefreshMidWriteStillCommitsRotatedTokenAndSkipsAlerts() =
        runTest {
            val writeStarted = CountDownLatch(1)
            val releaseWrite = CountDownLatch(1)
            val blockNextWrite = AtomicBoolean(false)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (blockNextWrite.compareAndSet(true, false)) {
                            writeStarted.countDown()
                            assertTrue(releaseWrite.await(5, TimeUnit.SECONDS))
                        }
                        value = text
                    }
                }
            var used = 85
            var now = 10_000_000L
            val http =
                FakeHttp()
                    .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","refresh_token":"fresh-r","expires_in":3600}""")
                    .on("https://chatgpt.com/backend-api/wham/usage") {
                        // Blocks the save after this read, not the earlier one that stores the renewed sign-in.
                        if (used == 96) blockNextWrite.set(true)
                        HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
                    }
            val fired = mutableListOf<Int>()
            val api = ProviderApi(http)
            val repo =
                AccountRepository(
                    store,
                    ProviderLogin(api) { now },
                    UsageService(api) { now },
                    clock = { now },
                    onAlerts = { _, alerts -> fired += alerts.map { it.threshold } },
                )

            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("stale", "old-r", now + 600_000L)))
            repo.refresh(account.id)
            assertEquals(emptyList<Int>(), fired)

            now += 600_000L
            used = 96
            val refreshJob = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(writeStarted.await(5, TimeUnit.SECONDS))
            refreshJob.cancel()
            releaseWrite.countDown()
            refreshJob.join()

            assertTrue(refreshJob.isCancelled)
            val inMemory = repo.accounts.value.single()
            val onDisk =
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
            assertEquals("fresh", inMemory.credential.accessToken)
            assertEquals("fresh-r", inMemory.credential.refreshToken)
            assertEquals(
                96.0,
                inMemory.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals(inMemory.credential, onDisk.credential)
            assertEquals(
                96.0,
                onDisk.lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )
            assertEquals(emptyList<Int>(), fired)
        }

    @Test
    fun aRenewedSignInIsSavedBeforeTheUsageRead() =
        runTest {
            val store = MemorySecretStore()
            var savedDuringRead: String? = null
            val http =
                FakeHttp()
                    .on(ProviderLogin.CLAUDE_TOKEN, body = """{"access_token":"fresh","refresh_token":"fresh-r","expires_in":28800}""")
                    .on("https://api.anthropic.com/api/oauth/usage") {
                        savedDuringRead = store.value
                        HttpResponse(500, "")
                    }.on(ProviderLogin.CLAUDE_PROFILE, body = "{}")
            val repo = repository(http, store)
            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("stale", "old-r", 10_000_000L)))

            repo.refresh(account.id)

            val onDisk = repository(FakeHttp(), MemorySecretStore(savedDuringRead)).also { it.ensureLoaded() }
            assertEquals(
                "fresh-r",
                onDisk.accounts.value
                    .single()
                    .credential.refreshToken,
            )
        }

    @Test
    fun cancellingDuringTheUsageReadKeepsTheRenewedSignIn() =
        runTest {
            val readStarted = CountDownLatch(1)
            val releaseRead = CountDownLatch(1)
            val store = MemorySecretStore()
            val http =
                FakeHttp()
                    .on(ProviderLogin.CLAUDE_TOKEN, body = """{"access_token":"fresh","refresh_token":"fresh-r","expires_in":28800}""")
                    .on("https://api.anthropic.com/api/oauth/usage") {
                        readStarted.countDown()
                        releaseRead.await(5, TimeUnit.SECONDS)
                        HttpResponse(200, "{}")
                    }.on(ProviderLogin.CLAUDE_PROFILE, body = "{}")
            val repo = repository(http, store)
            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("stale", "old-r", 10_000_000L)))

            val job = launch(Dispatchers.Default) { repo.refresh(account.id) }
            assertTrue(readStarted.await(5, TimeUnit.SECONDS))
            job.cancel()
            releaseRead.countDown()
            job.join()

            assertTrue(job.isCancelled)
            assertEquals(
                "fresh-r",
                repo.accounts.value
                    .single()
                    .credential.refreshToken,
            )
            val onDisk =
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
            assertEquals("fresh-r", onDisk.credential.refreshToken)
        }

    @Test
    fun aRenewedSignInSurvivesAFailedFirstSave() =
        runTest {
            val failNextWrite = AtomicBoolean(false)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (failNextWrite.compareAndSet(true, false)) throw java.io.IOException("busy")
                        value = text
                    }
                }
            val http =
                FakeHttp()
                    .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","refresh_token":"fresh-r","expires_in":3600}""")
                    .on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
            val repo = repository(http, store)
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("stale", "old-r", 10_000_000L)))
            failNextWrite.set(true)

            repo.refresh(account.id)

            val onDisk =
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
            assertEquals("fresh-r", onDisk.credential.refreshToken)
            assertNull(onDisk.lastError)
        }

    @Test
    fun aRefusedRefreshTokenAsksToSignInAgain() =
        runTest {
            val http = FakeHttp().on(ProviderLogin.CLAUDE_TOKEN, status = 400, body = """{"error":"invalid_grant"}""")
            val repo = repository(http)
            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("stale", "revoked", 10_000_000L)))

            repo.refresh(account.id)

            val updated = repo.accounts.value.single()
            assertTrue(updated.needsReauth)
            assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", updated.lastError)
            assertEquals("revoked", updated.credential.refreshToken)
        }

    @Test
    fun anotherRefreshErrorDoesNotAskToSignInAgain() =
        runTest {
            for (body in listOf("""{"error":"invalid_request"}""", """{"error":{"type":"x"}}""", "<html>", "")) {
                val http = FakeHttp().on(ProviderLogin.CLAUDE_TOKEN, status = 400, body = body)
                val repo = repository(http)
                val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("stale", "r", 10_000_000L)))
                repo.refresh(account.id)
                assertFalse(
                    body,
                    repo.accounts.value
                        .single()
                        .needsReauth,
                )
                assertEquals(
                    body,
                    "O provedor respondeu HTTP 400. Tente mais tarde.",
                    repo.accounts.value
                        .single()
                        .lastError,
                )
            }
        }

    @Test
    fun preCancelledCoroutineSkipsStoreWrite() =
        runTest {
            val writes = AtomicInteger(0)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        writes.incrementAndGet()
                        value = text
                    }
                }
            val repo = repository(FakeHttp(), store)
            val account = repo.add(Provider.CODEX, LoginResult("c", Credential("tok")))
            assertEquals(1, writes.get())

            val cancelledJob =
                launch {
                    coroutineContext.cancel()
                    repo.remove(account.id)
                }
            cancelledJob.join()

            assertTrue(cancelledJob.isCancelled)
            assertEquals(1, writes.get())
            assertEquals(listOf(account.id), repo.accounts.value.map { it.id })
        }

    @Test
    fun writeExceptionLeavesAccountsAndCachesUnchanged() =
        runTest {
            val failWrites = AtomicBoolean(false)
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (failWrites.get()) error("disk full")
                        value = text
                    }
                }
            val http =
                FakeHttp()
                    .on("https://api.anthropic.com/api/oauth/usage", body = """{"five_hour":{"utilization":12}}""")
                    .on(
                        ProviderLogin.CLAUDE_PROFILE,
                        body = """{"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""",
                    )
            val api = ProviderApi(http)
            val usage = UsageService(api) { 10_000_000L }
            val repo = AccountRepository(store, ProviderLogin(api) { 10_000_000L }, usage, clock = { 10_000_000L })

            val identity = mapOf(Credential.IDENTITY to "claude-user")
            val account = repo.add(Provider.CLAUDE, LoginResult("c", Credential("tok-1", extras = identity)))
            repo.refresh(account.id)
            assertEquals(1, usage.hourlyCacheSize)

            failWrites.set(true)
            val addError =
                runCatching {
                    repo.add(Provider.CLAUDE, LoginResult("c2", Credential("tok-2", extras = identity)))
                }.exceptionOrNull()
            assertTrue(addError is IllegalStateException)
            assertEquals(
                "tok-1",
                repo.accounts.value
                    .single()
                    .credential.accessToken,
            )
            assertEquals(
                "tok-1",
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
                    .credential.accessToken,
            )
            assertEquals(1, usage.hourlyCacheSize)

            val removeError = runCatching { repo.remove(account.id) }.exceptionOrNull()
            assertTrue(removeError is IllegalStateException)
            assertEquals(
                account.id,
                repo.accounts.value
                    .single()
                    .id,
            )
            assertEquals(
                account.id,
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
                    .id,
            )
            assertEquals(1, usage.hourlyCacheSize)
        }

    @Test
    fun unauthorizedFailureSetsNeedsReauthPersistsAndClearsOnSuccess() =
        runTest {
            var unauthorized = true
            val http =
                FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
                    if (unauthorized) HttpResponse(401, "") else HttpResponse(200, codexUsage)
                }
            val store = MemorySecretStore()
            val repo = repository(http, store)
            val account = repo.add(Provider.CODEX, LoginResult("ana@empresa.com", Credential("expired")))

            repo.refresh(account.id)
            val failed = repo.accounts.value.single()
            assertTrue(failed.needsReauth)
            assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", failed.lastError)

            val reloaded =
                repository(FakeHttp(), store)
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
            assertTrue(reloaded.needsReauth)
            assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", reloaded.lastError)

            unauthorized = false
            repo.refresh(account.id)
            val recovered = repo.accounts.value.single()
            assertFalse(recovered.needsReauth)
            assertNull(recovered.lastError)
        }

    @Test
    fun legacyStoredAccountWithoutNeedsReauthDefaultsToFalse() =
        runTest {
            val legacyJson = """{"version":1,"accounts":[{"id":"legacy-1","provider":"CODEX","label":"ana@empresa.com","credential":{"accessToken":"tok"}}]}"""
            val reloaded =
                repository(FakeHttp(), MemorySecretStore(legacyJson))
                    .also { it.ensureLoaded() }
                    .accounts.value
                    .single()
            assertFalse(reloaded.needsReauth)
            assertNull(reloaded.lastError)
        }

    @Test
    fun transientFailureKeepsNeedsReauthFalse() =
        runTest {
            val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage", status = 429, body = "")
            val repo = repository(http)
            val account = repo.add(Provider.CODEX, LoginResult("dev@claude.ai", Credential("tok")))

            repo.refresh(account.id)
            val updated = repo.accounts.value.single()
            assertFalse(updated.needsReauth)
            assertEquals("O provedor está limitando as consultas. Tente mais tarde.", updated.lastError)
        }

    @Test
    fun reauthenticatingByTargetAccountIdPreservesHistoryAcrossAllProviders() =
        runTest {
            val now = 10_000_000L
            val resetAt = now + 3_600_000L
            val history = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))))
            val alertMarks = mapOf("Session" to AlertMark(threshold = 20, resetsAtMillis = resetAt))
            val renewalMarks = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))

            Provider.entries.forEach { provider ->
                val initial =
                    Account(
                        id = "acct-${provider.name}",
                        provider = provider,
                        label = "old@exemplo.com",
                        credential = Credential("expired-token"),
                        lastSnapshot = UsageSnapshot("Pro", listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))),
                        lastUpdatedMillis = now - 60_000L,
                        lastError = "Sessão expirada. Entre de novo para atualizar esta conta.",
                        needsReauth = true,
                        retryAfterMillis = now + 60_000L,
                        alertMarks = alertMarks,
                        usageHistory = history,
                        weeklyRenewalMarks = renewalMarks,
                    )
                val encoded = """{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), initial)}]}"""
                val repo = repository(FakeHttp(), MemorySecretStore(encoded), now = now)

                val updated =
                    repo.add(
                        provider = provider,
                        result = LoginResult("new@exemplo.com", Credential("fresh-token")),
                        targetAccountId = initial.id,
                    )

                assertEquals(1, repo.accounts.value.size)
                assertEquals(initial.id, updated.id)
                assertEquals("new@exemplo.com", updated.label)
                assertEquals("fresh-token", updated.credential.accessToken)
                assertFalse(updated.needsReauth)
                assertNull(updated.lastError)
                assertNull(updated.retryAfterMillis)
                assertEquals(history, updated.usageHistory)
                assertEquals(alertMarks, updated.alertMarks)
                assertEquals(renewalMarks, updated.weeklyRenewalMarks)
            }
        }

    @Test
    fun reauthenticatingWithAnotherStoredIdentityUpdatesMatchingAccountAndLeavesTargetUntouched() =
        runTest {
            val now = 10_000_000L
            val resetAt = now + 3_600_000L
            val historyA = listOf(UsageHistoryPoint(now - 120_000L, listOf(Metric("Weekly", 25.0, resetsAtMillis = resetAt))))
            val historyB = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 75.0, resetsAtMillis = resetAt))))
            val alertsA = mapOf("Session" to AlertMark(threshold = 20, resetsAtMillis = resetAt))
            val alertsB = mapOf("Session" to AlertMark(threshold = 80, resetsAtMillis = resetAt))
            val renewalsA = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))
            val renewalsB = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(12)))
            val snapshotA = UsageSnapshot("Plus", listOf(Metric("Weekly", 25.0, resetsAtMillis = resetAt)))
            val snapshotB = UsageSnapshot("Pro", listOf(Metric("Weekly", 75.0, resetsAtMillis = resetAt)))

            val accountA =
                Account(
                    id = "acct-a",
                    provider = Provider.CODEX,
                    label = "a@exemplo.com",
                    credential = Credential("expired-a", extras = mapOf(Credential.IDENTITY to "id-a")),
                    lastSnapshot = snapshotA,
                    lastUpdatedMillis = now - 120_000L,
                    lastError = "Sessão expirada. Entre de novo para atualizar esta conta.",
                    needsReauth = true,
                    retryAfterMillis = now + 60_000L,
                    alertMarks = alertsA,
                    usageHistory = historyA,
                    weeklyRenewalMarks = renewalsA,
                )
            val accountB =
                Account(
                    id = "acct-b",
                    provider = Provider.CODEX,
                    label = "b@exemplo.com",
                    credential = Credential("stale-b", extras = mapOf(Credential.IDENTITY to "id-b")),
                    lastSnapshot = snapshotB,
                    lastUpdatedMillis = now - 60_000L,
                    lastError = "Sessão expirada. Entre de novo para atualizar esta conta.",
                    needsReauth = true,
                    retryAfterMillis = now + 30_000L,
                    alertMarks = alertsB,
                    usageHistory = historyB,
                    weeklyRenewalMarks = renewalsB,
                )
            val encoded = """{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), accountA)},${LenientJson.encodeToString(Account.serializer(), accountB)}]}"""
            val repo = repository(FakeHttp(), MemorySecretStore(encoded), now = now)

            val updated =
                repo.add(
                    provider = Provider.CODEX,
                    result = LoginResult("b-new@exemplo.com", Credential("fresh-b", extras = mapOf(Credential.IDENTITY to "id-b"))),
                    targetAccountId = accountA.id,
                )

            assertEquals(2, repo.accounts.value.size)
            assertEquals(accountB.id, updated.id)

            val storedA = repo.accounts.value[0]
            assertEquals(accountA, storedA)

            val storedB = repo.accounts.value[1]
            assertEquals(accountB.id, storedB.id)
            assertEquals("b-new@exemplo.com", storedB.label)
            assertEquals("fresh-b", storedB.credential.accessToken)
            assertEquals("id-b", storedB.credential.extras[Credential.IDENTITY])
            assertFalse(storedB.needsReauth)
            assertNull(storedB.lastError)
            assertNull(storedB.retryAfterMillis)
            assertEquals(snapshotB, storedB.lastSnapshot)
            assertEquals(historyB, storedB.usageHistory)
            assertEquals(alertsB, storedB.alertMarks)
            assertEquals(renewalsB, storedB.weeklyRenewalMarks)
        }

    @Test
    fun reauthenticatingWithNewDifferingIdentityInsertsNewAccountAndLeavesTargetUntouched() =
        runTest {
            val now = 10_000_000L
            val resetAt = now + 3_600_000L
            val historyA = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))))
            val alertsA = mapOf("Session" to AlertMark(threshold = 20, resetsAtMillis = resetAt))
            val renewalsA = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))
            val snapshotA = UsageSnapshot("Pro", listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt)))

            val accountA =
                Account(
                    id = "acct-a",
                    provider = Provider.CLAUDE,
                    label = "a@exemplo.com",
                    credential = Credential("expired-a", extras = mapOf(Credential.IDENTITY to "id-a")),
                    lastSnapshot = snapshotA,
                    lastUpdatedMillis = now - 60_000L,
                    lastError = "Sessão expirada. Entre de novo para atualizar esta conta.",
                    needsReauth = true,
                    retryAfterMillis = now + 60_000L,
                    alertMarks = alertsA,
                    usageHistory = historyA,
                    weeklyRenewalMarks = renewalsA,
                )
            val encoded = """{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), accountA)}]}"""
            val repo = repository(FakeHttp(), MemorySecretStore(encoded), now = now)

            val added =
                repo.add(
                    provider = Provider.CLAUDE,
                    result = LoginResult("c@exemplo.com", Credential("fresh-c", extras = mapOf(Credential.IDENTITY to "id-c"))),
                    targetAccountId = accountA.id,
                )

            assertEquals(2, repo.accounts.value.size)
            assertNotEquals(accountA.id, added.id)
            assertEquals(accountA, repo.accounts.value[0])

            val storedC = repo.accounts.value[1]
            assertEquals(added.id, storedC.id)
            assertEquals("c@exemplo.com", storedC.label)
            assertEquals("fresh-c", storedC.credential.accessToken)
            assertEquals("id-c", storedC.credential.extras[Credential.IDENTITY])
            assertNull(storedC.lastSnapshot)
            assertTrue(storedC.usageHistory.isEmpty())
            assertTrue(storedC.alertMarks.isEmpty())
            assertTrue(storedC.weeklyRenewalMarks.isEmpty())
            assertFalse(storedC.needsReauth)
        }

    @Test
    fun reauthenticatingLegacyTargetOrMissingIncomingIdentityUpdatesTargetInPlace() =
        runTest {
            val now = 10_000_000L
            val resetAt = now + 3_600_000L
            val history = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 55.0, resetsAtMillis = resetAt))))
            val alerts = mapOf("Session" to AlertMark(threshold = 50, resetsAtMillis = resetAt))
            val renewals = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))
            val snapshot = UsageSnapshot("Max", listOf(Metric("Weekly", 55.0, resetsAtMillis = resetAt)))

            // Case 1: legacy stored account without Credential.IDENTITY gets re-authenticated with a new identity.
            val legacyAccount =
                Account(
                    id = "acct-legacy",
                    provider = Provider.CLAUDE,
                    label = "legacy@exemplo.com",
                    credential = Credential("expired-legacy"),
                    lastSnapshot = snapshot,
                    lastUpdatedMillis = now - 60_000L,
                    lastError = "Sessão expirada. Entre de novo para atualizar esta conta.",
                    needsReauth = true,
                    alertMarks = alerts,
                    usageHistory = history,
                    weeklyRenewalMarks = renewals,
                )
            val repo1 =
                repository(
                    FakeHttp(),
                    MemorySecretStore("""{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), legacyAccount)}]}"""),
                    now = now,
                )
            val upgraded =
                repo1.add(
                    provider = Provider.CLAUDE,
                    result = LoginResult("legacy@exemplo.com", Credential("fresh-1", extras = mapOf(Credential.IDENTITY to "id-legacy"))),
                    targetAccountId = legacyAccount.id,
                )
            assertEquals(1, repo1.accounts.value.size)
            assertEquals(legacyAccount.id, upgraded.id)
            assertEquals("id-legacy", upgraded.credential.extras[Credential.IDENTITY])
            assertEquals(history, upgraded.usageHistory)
            assertEquals(alerts, upgraded.alertMarks)
            assertEquals(renewals, upgraded.weeklyRenewalMarks)
            assertFalse(upgraded.needsReauth)

            // Case 2: target has an identity, but Claude profile fetch fails during re-auth and returns no identity.
            val fallbackUpdated =
                repo1.add(
                    provider = Provider.CLAUDE,
                    result = LoginResult("Conta Claude", Credential("fresh-2")),
                    targetAccountId = upgraded.id,
                )
            assertEquals(1, repo1.accounts.value.size)
            assertEquals(legacyAccount.id, fallbackUpdated.id)
            assertEquals("fresh-2", fallbackUpdated.credential.accessToken)
            assertEquals(history, fallbackUpdated.usageHistory)
            assertEquals(alerts, fallbackUpdated.alertMarks)
            assertEquals(renewals, fallbackUpdated.weeklyRenewalMarks)
        }

    @Test
    fun blankCredentialIdentitiesAreTreatedAsAbsentAndDoNotCollide() =
        runTest {
            val repo = repository(FakeHttp())
            val first = repo.add(Provider.CLAUDE, LoginResult("first@exemplo.com", Credential("tok-1", extras = mapOf(Credential.IDENTITY to "   "))))
            val second = repo.add(Provider.CLAUDE, LoginResult("second@exemplo.com", Credential("tok-2", extras = mapOf(Credential.IDENTITY to ""))))

            assertEquals(2, repo.accounts.value.size)
            assertNotEquals(first.id, second.id)

            val updatedFirst =
                repo.add(
                    provider = Provider.CLAUDE,
                    result = LoginResult("first-updated@exemplo.com", Credential("tok-3", extras = mapOf(Credential.IDENTITY to " "))),
                    targetAccountId = first.id,
                )
            assertEquals(2, repo.accounts.value.size)
            assertEquals(first.id, updatedFirst.id)
            assertEquals(
                "tok-3",
                repo.accounts.value[0]
                    .credential.accessToken,
            )
            assertEquals(
                "tok-2",
                repo.accounts.value[1]
                    .credential.accessToken,
            )
        }

    @Test
    fun onAccountCountChangedFiresOnAddAndRemoveCountChangesButNotOnRefreshOrReplace() =
        runTest {
            val counts = mutableListOf<Int>()
            var failWrite = false
            val store =
                object : SecretStore {
                    @Volatile var value: String? = null

                    override fun read(): String? = value

                    override fun write(text: String) {
                        if (failWrite) error("disk full")
                        value = text
                    }
                }
            val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
            val api = ProviderApi(http)
            val now = 10_000_000L
            val repo =
                AccountRepository(
                    store = store,
                    login = ProviderLogin(api) { now },
                    usage = UsageService(api) { now },
                    clock = { now },
                    onAccountCountChanged = { counts += it },
                )

            val first = repo.add(Provider.CODEX, LoginResult("a", Credential("tok-a", extras = mapOf(Credential.IDENTITY to "id-a"))))
            assertEquals(listOf(1), counts)

            val second = repo.add(Provider.CODEX, LoginResult("b", Credential("tok-b", extras = mapOf(Credential.IDENTITY to "id-b"))))
            assertEquals(listOf(1, 2), counts)

            // Replacing an existing account does not change count.
            repo.add(Provider.CODEX, LoginResult("a2", Credential("tok-a2", extras = mapOf(Credential.IDENTITY to "id-a"))))
            assertEquals(listOf(1, 2), counts)

            // Refresh and weekly renewal checks do not trigger count change callbacks.
            repo.refresh(first.id)
            repo.refreshAll()
            repo.checkWeeklyRenewals()
            assertEquals(listOf(1, 2), counts)

            // Removing a non-existent id does not trigger count change callbacks.
            repo.remove("missing-id")
            assertEquals(listOf(1, 2), counts)

            // A failed store write does not trigger count change callbacks.
            failWrite = true
            assertTrue(runCatching { repo.remove(second.id) }.isFailure)
            assertEquals(listOf(1, 2), counts)
            failWrite = false

            repo.remove(second.id)
            assertEquals(listOf(1, 2, 1), counts)

            repo.remove(first.id)
            assertEquals(listOf(1, 2, 1, 0), counts)
        }

    @Test
    fun constructorDoesNotReadStoreAndEnsureLoadedRunsOnceOnIoDispatcher() =
        runTest {
            val callerThread = Thread.currentThread().name
            val reads = AtomicInteger(0)
            val readThreads = mutableListOf<String>()
            val readStarted = CountDownLatch(1)
            val releaseRead = CountDownLatch(1)
            val stored = """{"version":1,"accounts":[{"id":"a1","provider":"CODEX","label":"saved@exemplo.com","credential":{"accessToken":"tok"}}]}"""
            val store =
                object : SecretStore {
                    override fun read(): String {
                        reads.incrementAndGet()
                        readThreads += Thread.currentThread().name
                        readStarted.countDown()
                        assertTrue(releaseRead.await(5, TimeUnit.SECONDS))
                        return stored
                    }

                    override fun write(text: String) = Unit
                }
            val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-load-io") }
            try {
                val api = ProviderApi(FakeHttp())
                val repo =
                    AccountRepository(
                        store = store,
                        login = ProviderLogin(api) { 10_000_000L },
                        usage = UsageService(api) { 10_000_000L },
                        clock = { 10_000_000L },
                        ioDispatcher = executor.asCoroutineDispatcher(),
                    )

                assertEquals("Constructor must not call store.read()", 0, reads.get())
                assertFalse(repo.isLoaded.value)
                assertTrue(repo.accounts.value.isEmpty())

                val first = launch(Dispatchers.Default) { repo.ensureLoaded() }
                assertTrue(readStarted.await(5, TimeUnit.SECONDS))
                val second = launch(Dispatchers.Default) { repo.ensureLoaded() }
                releaseRead.countDown()
                first.join()
                second.join()

                assertEquals("Concurrent ensureLoaded() must read once", 1, reads.get())
                assertEquals(1, readThreads.size)
                assertTrue("Expected test-load-io thread, got ${readThreads.single()}", readThreads.single().startsWith("test-load-io"))
                assertNotEquals(callerThread, readThreads.single())
                assertTrue(repo.isLoaded.value)
                assertEquals(listOf("saved@exemplo.com"), repo.accounts.value.map { it.label })
            } finally {
                executor.shutdownNow()
            }
        }

    @Test
    fun operationsAwaitInitialLoadBeforeReadingOrMutatingState() =
        runTest {
            val now = 10_000_000L
            val resetAt = now + 12 * 3_600_000L
            val seededAccount =
                Account(
                    id = "seeded-1",
                    provider = Provider.CODEX,
                    label = "seeded@exemplo.com",
                    credential = Credential("tok-seeded", extras = mapOf(Credential.IDENTITY to "id-seeded")),
                    lastSnapshot = UsageSnapshot("Plus", listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))),
                )
            val encoded = """{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), seededAccount)}]}"""

            // 1. add() loads existing accounts before appending.
            val repoAdd = repository(FakeHttp(), MemorySecretStore(encoded), now = now)
            repoAdd.add(Provider.CLAUDE, LoginResult("added@exemplo.com", Credential("tok-new")))
            assertEquals(listOf("seeded@exemplo.com", "added@exemplo.com"), repoAdd.accounts.value.map { it.label })

            // 2. remove() loads existing accounts before filtering.
            val repoRemove = repository(FakeHttp(), MemorySecretStore(encoded), now = now)
            repoRemove.remove(seededAccount.id)
            assertTrue(repoRemove.isLoaded.value)
            assertTrue(repoRemove.accounts.value.isEmpty())

            // 3. refresh() loads existing accounts before fetching usage.
            val httpRefresh = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
            val repoRefresh = repository(httpRefresh, MemorySecretStore(encoded), now = now)
            repoRefresh.refresh(seededAccount.id)
            assertEquals(1, httpRefresh.sent.size)
            assertEquals(
                7.0,
                repoRefresh.accounts.value
                    .single()
                    .lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )

            // 4. refreshAll() (used by RefreshWorker) loads existing accounts before refreshing.
            val httpRefreshAll = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
            val repoRefreshAll = repository(httpRefreshAll, MemorySecretStore(encoded), now = now)
            repoRefreshAll.refreshAll()
            assertEquals(1, httpRefreshAll.sent.size)
            assertEquals(
                7.0,
                repoRefreshAll.accounts.value
                    .single()
                    .lastSnapshot!!
                    .metrics
                    .single()
                    .value,
                0.0,
            )

            // 5. checkWeeklyRenewals() (used by WeeklyRenewalWorker) loads existing accounts before evaluating reminders.
            val notified = mutableListOf<String>()
            val api = ProviderApi(FakeHttp())
            val repoRenewals =
                AccountRepository(
                    store = MemorySecretStore(encoded),
                    login = ProviderLogin(api) { now },
                    usage = UsageService(api) { now },
                    clock = { now },
                    onWeeklyRenewals = { account, reminders -> if (reminders.isNotEmpty()) notified += account.id },
                )
            repoRenewals.checkWeeklyRenewals()
            assertEquals(listOf(seededAccount.id), notified)
        }

    @Test
    fun loadErrorClearsAfterSuccessfulSave() =
        runTest {
            val store =
                object : SecretStore {
                    var value: String? = null

                    override fun read(): String = error("corrupted keystore")

                    override fun write(text: String) {
                        value = text
                    }
                }
            val repo = repository(FakeHttp(), store)
            repo.ensureLoaded()
            assertTrue(repo.loadError.value != null)

            repo.add(Provider.CODEX, LoginResult("recovered@exemplo.com", Credential("tok")))
            assertNull(repo.loadError.value)
        }
}
