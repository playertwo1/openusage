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

    private fun repository(http: FakeHttp, store: SecretStore = MemorySecretStore(), now: Long = 10_000_000L): AccountRepository {
        val api = ProviderApi(http)
        return AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
    }

    @Test
    fun addsAtTheBottomAndReplacesTheSameAccount() = runTest {
        val repo = repository(FakeHttp())
        repo.add(Provider.CLAUDE, LoginResult("a", Credential("1", extras = mapOf(Credential.IDENTITY to "x"))))
        repo.add(Provider.GROK, LoginResult("b", Credential("2", extras = mapOf(Credential.IDENTITY to "y"))))
        repo.add(Provider.CLAUDE, LoginResult("a2", Credential("3", extras = mapOf(Credential.IDENTITY to "x"))))
        assertEquals(listOf("a2", "b"), repo.accounts.value.map { it.label })
        assertEquals("3", repo.accounts.value[0].credential.accessToken)
    }

    @Test
    fun persistsAndReloads() = runTest {
        val store = MemorySecretStore()
        repository(FakeHttp(), store).add(Provider.CODEX, LoginResult("c", Credential("t", "r", 5)))
        val reloaded = repository(FakeHttp(), store).accounts.value.single()
        assertEquals("c", reloaded.label)
        assertEquals("r", reloaded.credential.refreshToken)
    }

    @Test
    fun refreshesAnExpiringTokenBeforeReading() = runTest {
        val http = FakeHttp()
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","expires_in":3600}""")
            .on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("stale", "r", 10_000_000L)))
        repo.refresh(account.id)
        val updated = repo.accounts.value.single()
        assertEquals("fresh", updated.credential.accessToken)
        assertEquals("r", updated.credential.refreshToken)
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals("Bearer fresh", http.sent.last().headers["Authorization"])
        assertNull(updated.lastError)
    }

    @Test
    fun retriesOnceAfterAnUnexpectedUnauthorized() = runTest {
        var reads = 0
        val http = FakeHttp()
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh"}""")
            .on("https://chatgpt.com/backend-api/wham/usage") {
                reads++
                if (reads == 1) HttpResponse(401, "") else HttpResponse(200, codexUsage)
            }
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("old", "r", null)))
        repo.refresh(account.id)
        assertEquals("fresh", repo.accounts.value.single().credential.accessToken)
        assertEquals(2, reads)
    }

    @Test
    fun aFailureKeepsTheLastSnapshotAndShowsTheReason() = runTest {
        var fail = false
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
            if (fail) HttpResponse(429, "") else HttpResponse(200, codexUsage)
        }
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
        repo.refresh(account.id)
        fail = true
        repo.refresh(account.id)
        val updated = repo.accounts.value.single()
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals("O provedor está limitando as consultas. Tente mais tarde.", updated.lastError)
    }

    @Test
    fun aRateLimitWaitsBeforeTheNextRead() = runTest {
        var now = 10_000_000L
        var reads = 0
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { reads++; HttpResponse(429, "") }
        val api = ProviderApi(http)
        val repo = AccountRepository(MemorySecretStore(), ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
        repo.refresh(account.id)
        repo.refresh(account.id)
        assertEquals(1, reads)
        now += 16 * 60_000
        repo.refresh(account.id)
        assertEquals(2, reads)
    }

    @Test
    fun anUnreadableStoreStartsEmptyAndSaysSo() {
        val store = object : SecretStore {
            override fun read(): String = throw IllegalStateException("bad tag")
            override fun write(text: String) = Unit
        }
        val repo = repository(FakeHttp(), store)
        assertEquals(emptyList<Account>(), repo.accounts.value)
        assertEquals(true, repo.loadError != null)
    }

    @Test
    fun alertsFireAfterTheFirstReadOnly() = runTest {
        var used = 85
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
        }
        val fired = mutableListOf<Int>()
        val api = ProviderApi(http)
        val repo = AccountRepository(
            MemorySecretStore(), ProviderLogin(api) { 0L }, UsageService(api) { 0L }, clock = { 0L },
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
    fun staleSuccessDoesNotOverwriteReplacedCredentialOrFireAlerts() = runTest {
        val requestStarted = CountDownLatch(1)
        val releaseRequest = CountDownLatch(1)
        var usageReads = 0
        val http = FakeHttp()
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
        val repo = AccountRepository(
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
        assertEquals(85.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals(emptyList<Int>(), fired)
    }

    @Test
    fun staleRateLimitFailureDoesNotBlockQueuedPostLoginRefresh() = runTest {
        val requestStarted = CountDownLatch(1)
        val releaseRequest = CountDownLatch(1)
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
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
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals(listOf("Bearer old", "Bearer fresh"), http.sent.map { it.headers["Authorization"] })
    }

    @Test
    fun reSignInWithIdenticalCredentialDiscardsStaleRateLimitFailure() = runTest {
        val requestStarted = CountDownLatch(1)
        val releaseRequest = CountDownLatch(1)
        var calls = 0
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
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
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
    }

    @Test
    fun replacingOrRemovingOneAccountDuringRefreshLeavesSecondAccountUntouched() = runTest {
        val accountAStarted = CountDownLatch(1)
        val releaseAccountA = CountDownLatch(1)
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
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
        assertEquals(12.0, afterReplaceB.lastSnapshot!!.metrics.single().value, 0.0)

        // Now start a refresh on A with another slow request and remove A mid-flight.
        val removeStarted = CountDownLatch(1)
        val releaseRemove = CountDownLatch(1)
        val httpRemove = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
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
        assertEquals(25.0, remaining.lastSnapshot!!.metrics.single().value, 0.0)
    }

    @Test
    fun saveExecutesStoreWriteOnInjectedIoDispatcher() = runTest {
        val callerThread = Thread.currentThread().name
        val writeThreads = mutableListOf<String>()
        val store = object : SecretStore {
            var value: String? = null
            override fun read(): String? = value
            override fun write(text: String) {
                writeThreads += Thread.currentThread().name
                value = text
            }
        }
        val executor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "test-io-dispatcher")
        }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            var now = 10_000_000L
            val http = FakeHttp().on(
                "https://chatgpt.com/backend-api/wham/usage",
                body = """{"rate_limit":{"primary_window":{"used_percent":15,"limit_window_seconds":604800,"reset_at":10060}}}""",
            )
            val api = ProviderApi(http)
            val repo = AccountRepository(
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
    fun removeAndReSignInForgetAccountFromUsageCache() = runTest {
        var profileCalls = 0
        val http = FakeHttp()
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
    fun cancellingAddMidWriteStillCommitsStateGenerationAndUsageCache() = runTest {
        val refreshStarted = CountDownLatch(1)
        val releaseRefresh = CountDownLatch(1)
        val writeStarted = CountDownLatch(1)
        val releaseWrite = CountDownLatch(1)
        val blockNextWrite = AtomicBoolean(false)
        val store = object : SecretStore {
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
        val http = FakeHttp()
            .on("https://api.anthropic.com/api/oauth/usage") {
                usageCalls++
                if (usageCalls == 1) {
                    HttpResponse(200, """{"five_hour":{"utilization":12}}""")
                } else {
                    refreshStarted.countDown()
                    assertTrue(releaseRefresh.await(5, TimeUnit.SECONDS))
                    HttpResponse(429, "")
                }
            }
            .on(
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
        val addJob = launch(Dispatchers.Default) {
            repo.add(Provider.CLAUDE, LoginResult("c-updated", credential))
        }
        assertTrue(writeStarted.await(5, TimeUnit.SECONDS))
        addJob.cancel()
        releaseWrite.countDown()
        addJob.join()

        assertTrue(addJob.isCancelled)
        assertEquals("c-updated", repo.accounts.value.single().label)
        assertEquals("c-updated", repository(FakeHttp(), store).accounts.value.single().label)
        assertEquals(0, usage.hourlyCacheSize)

        // Releasing the stale 429 refresh must be discarded because credentialGenerations was bumped.
        releaseRefresh.countDown()
        staleRefresh.join()
        val afterStale = repo.accounts.value.single()
        assertNull(afterStale.lastError)
        assertNull(afterStale.retryAfterMillis)
    }

    @Test
    fun cancellingRemoveMidWriteStillCommitsStateAndClearsUsageCache() = runTest {
        val writeStarted = CountDownLatch(1)
        val releaseWrite = CountDownLatch(1)
        val blockNextWrite = AtomicBoolean(false)
        val store = object : SecretStore {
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
        val http = FakeHttp()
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
        assertEquals(emptyList<Account>(), repository(FakeHttp(), store).accounts.value)
        assertEquals(0, usage.hourlyCacheSize)
    }

    @Test
    fun cancellingRefreshMidWriteStillCommitsRotatedTokenAndSkipsAlerts() = runTest {
        val writeStarted = CountDownLatch(1)
        val releaseWrite = CountDownLatch(1)
        val blockNextWrite = AtomicBoolean(false)
        val store = object : SecretStore {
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
        val http = FakeHttp()
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","refresh_token":"fresh-r","expires_in":3600}""")
            .on("https://chatgpt.com/backend-api/wham/usage") {
                HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
            }
        val fired = mutableListOf<Int>()
        val api = ProviderApi(http)
        val repo = AccountRepository(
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
        blockNextWrite.set(true)
        val refreshJob = launch(Dispatchers.Default) { repo.refresh(account.id) }
        assertTrue(writeStarted.await(5, TimeUnit.SECONDS))
        refreshJob.cancel()
        releaseWrite.countDown()
        refreshJob.join()

        assertTrue(refreshJob.isCancelled)
        val inMemory = repo.accounts.value.single()
        val onDisk = repository(FakeHttp(), store).accounts.value.single()
        assertEquals("fresh", inMemory.credential.accessToken)
        assertEquals("fresh-r", inMemory.credential.refreshToken)
        assertEquals(96.0, inMemory.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals(inMemory.credential, onDisk.credential)
        assertEquals(96.0, onDisk.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals(emptyList<Int>(), fired)
    }

    @Test
    fun preCancelledCoroutineSkipsStoreWrite() = runTest {
        val writes = AtomicInteger(0)
        val store = object : SecretStore {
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

        val cancelledJob = launch {
            coroutineContext.cancel()
            repo.remove(account.id)
        }
        cancelledJob.join()

        assertTrue(cancelledJob.isCancelled)
        assertEquals(1, writes.get())
        assertEquals(listOf(account.id), repo.accounts.value.map { it.id })
    }

    @Test
    fun writeExceptionLeavesAccountsAndCachesUnchanged() = runTest {
        val failWrites = AtomicBoolean(false)
        val store = object : SecretStore {
            @Volatile var value: String? = null
            override fun read(): String? = value
            override fun write(text: String) {
                if (failWrites.get()) throw IllegalStateException("disk full")
                value = text
            }
        }
        val http = FakeHttp()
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
        val addError = runCatching {
            repo.add(Provider.CLAUDE, LoginResult("c2", Credential("tok-2", extras = identity)))
        }.exceptionOrNull()
        assertTrue(addError is IllegalStateException)
        assertEquals("tok-1", repo.accounts.value.single().credential.accessToken)
        assertEquals("tok-1", repository(FakeHttp(), store).accounts.value.single().credential.accessToken)
        assertEquals(1, usage.hourlyCacheSize)

        val removeError = runCatching { repo.remove(account.id) }.exceptionOrNull()
        assertTrue(removeError is IllegalStateException)
        assertEquals(account.id, repo.accounts.value.single().id)
        assertEquals(account.id, repository(FakeHttp(), store).accounts.value.single().id)
        assertEquals(1, usage.hourlyCacheSize)
    }

    @Test
    fun unauthorizedFailureSetsNeedsReauthPersistsAndClearsOnSuccess() = runTest {
        var unauthorized = true
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
            if (unauthorized) HttpResponse(401, "") else HttpResponse(200, codexUsage)
        }
        val store = MemorySecretStore()
        val repo = repository(http, store)
        val account = repo.add(Provider.CODEX, LoginResult("ana@empresa.com", Credential("expired")))

        repo.refresh(account.id)
        val failed = repo.accounts.value.single()
        assertTrue(failed.needsReauth)
        assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", failed.lastError)

        val reloaded = repository(FakeHttp(), store).accounts.value.single()
        assertTrue(reloaded.needsReauth)
        assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", reloaded.lastError)

        unauthorized = false
        repo.refresh(account.id)
        val recovered = repo.accounts.value.single()
        assertFalse(recovered.needsReauth)
        assertNull(recovered.lastError)
    }

    @Test
    fun legacyStoredAccountWithoutNeedsReauthDefaultsToFalse() {
        val legacyJson = """{"version":1,"accounts":[{"id":"legacy-1","provider":"CODEX","label":"ana@empresa.com","credential":{"accessToken":"tok"}}]}"""
        val reloaded = repository(FakeHttp(), MemorySecretStore(legacyJson)).accounts.value.single()
        assertFalse(reloaded.needsReauth)
        assertNull(reloaded.lastError)
    }

    @Test
    fun transientFailureKeepsNeedsReauthFalse() = runTest {
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage", status = 429, body = "")
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("dev@claude.ai", Credential("tok")))

        repo.refresh(account.id)
        val updated = repo.accounts.value.single()
        assertFalse(updated.needsReauth)
        assertEquals("O provedor está limitando as consultas. Tente mais tarde.", updated.lastError)
    }

    @Test
    fun reauthenticatingByTargetAccountIdPreservesHistoryAcrossAllProviders() = runTest {
        val now = 10_000_000L
        val resetAt = now + 3_600_000L
        val history = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))))
        val alertMarks = mapOf("Session" to AlertMark(threshold = 20, resetsAtMillis = resetAt))
        val renewalMarks = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))

        Provider.entries.forEach { provider ->
            val initial = Account(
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

            val updated = repo.add(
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
}
