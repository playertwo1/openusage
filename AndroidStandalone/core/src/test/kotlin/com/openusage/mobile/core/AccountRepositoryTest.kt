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
    fun refreshAllWithFiveAccountsPersistsOnceAndReloadsSnapshotsAndHistory() = runTest {
        val writes = AtomicInteger(0)
        val store = object : SecretStore {
            @Volatile var value: String? = null
            override fun read(): String? = value
            override fun write(text: String) {
                writes.incrementAndGet()
                value = text
            }
        }
        var now = 10_000_000L
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
            val index = req.headers["Authorization"]!!.removePrefix("Bearer tok-").toInt()
            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":${index * 10},"limit_window_seconds":18000}}}""")
        }
        val api = ProviderApi(http)
        val repo = AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })

        val added = (1..5).map { i ->
            repo.add(Provider.CODEX, LoginResult("Account $i", Credential("tok-$i", extras = mapOf(Credential.IDENTITY to "id-$i"))))
        }
        writes.set(0)

        repo.refreshAll()
        assertEquals("refreshAll() must perform exactly 1 write for a non-rotating batch", 1, writes.get())

        val reloaded = AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now }).accounts.value
        assertEquals(5, reloaded.size)
        added.forEachIndexed { idx, acc ->
            val saved = reloaded.first { it.id == acc.id }
            assertEquals((idx + 1) * 10.0, saved.lastSnapshot!!.metrics.single().value, 0.0)
            assertEquals(1, saved.usageHistory.size)
        }

        // Advance past the 10-minute history dedupe window and verify a second batch also performs 1 write.
        now += 15 * 60_000L
        writes.set(0)
        repo.refreshAll()
        assertEquals(1, writes.get())

        val reloadedAgain = AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now }).accounts.value
        reloadedAgain.forEach { acc ->
            assertEquals(2, acc.usageHistory.size)
        }
    }

    @Test
    fun cancellingRefreshAllMidBatchAfterTokenRotationPersistsRotatedTokenAndSkipsAlerts() = runTest {
        val writeStarted = CountDownLatch(1)
        val releaseWrite = CountDownLatch(1)
        val blockNextWrite = AtomicBoolean(false)
        val secondAccountStarted = CountDownLatch(1)
        val releaseSecondAccount = CountDownLatch(1)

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
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh-1","refresh_token":"fresh-r-1","expires_in":3600}""")
            .on("https://chatgpt.com/backend-api/wham/usage") { req ->
                when (req.headers["Authorization"]) {
                    "Bearer tok-2" -> {
                        secondAccountStarted.countDown()
                        assertTrue(releaseSecondAccount.await(5, TimeUnit.SECONDS))
                        HttpResponse(200, codexUsage)
                    }
                    else -> HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
                }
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

        val acc1 = repo.add(
            Provider.CODEX,
            LoginResult("a1", Credential("stale-1", "old-r-1", now + 600_000L, mapOf(Credential.IDENTITY to "id-1"))),
        )
        val acc2 = repo.add(
            Provider.CODEX,
            LoginResult("a2", Credential("tok-2", extras = mapOf(Credential.IDENTITY to "id-2"))),
        )
        repo.refresh(acc1.id)
        assertEquals(emptyList<Int>(), fired)

        // Advance time so acc1 rotates its token and crosses the 10% remaining alert threshold.
        now += 600_000L
        used = 96
        blockNextWrite.set(true)

        val batchJob = launch(Dispatchers.Default) { repo.refreshAll() }
        assertTrue(secondAccountStarted.await(5, TimeUnit.SECONDS))
        assertTrue(writeStarted.await(5, TimeUnit.SECONDS))

        batchJob.cancel()
        releaseWrite.countDown()
        releaseSecondAccount.countDown()
        batchJob.join()

        assertTrue(batchJob.isCancelled)
        val onDisk = repository(FakeHttp(), store).accounts.value.first { it.id == acc1.id }
        val inMemory = repo.accounts.value.first { it.id == acc1.id }
        assertEquals("fresh-1", onDisk.credential.accessToken)
        assertEquals("fresh-r-1", onDisk.credential.refreshToken)
        assertEquals(onDisk.credential, inMemory.credential)
        assertEquals(acc2.id, repo.accounts.value.first { it.id == acc2.id }.id)
        assertEquals(emptyList<Int>(), fired)
    }

    @Test
    fun inFlightDiskWriteDoesNotBlockStateReadsOrNoOpWeeklyRenewals() = runTest {
        val writeStarted = CountDownLatch(1)
        val releaseWrite = CountDownLatch(1)
        val blockNextWrite = AtomicBoolean(false)
        val secondReadStarted = CountDownLatch(1)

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
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
            if (req.headers["Authorization"] == "Bearer tok-2") {
                secondReadStarted.countDown()
            }
            HttpResponse(200, codexUsage)
        }
        val repo = repository(http, store)
        val acc1 = repo.add(Provider.CODEX, LoginResult("a1", Credential("tok-1", extras = mapOf(Credential.IDENTITY to "id-1"))))
        val acc2 = repo.add(Provider.CODEX, LoginResult("a2", Credential("tok-2", extras = mapOf(Credential.IDENTITY to "id-2"))))

        blockNextWrite.set(true)
        val firstRefresh = launch(Dispatchers.Default) { repo.refresh(acc1.id) }
        assertTrue(writeStarted.await(5, TimeUnit.SECONDS))

        // While acc1's store.write() is paused, no-op checkWeeklyRenewals() and acc2's pre-flight state read must not block.
        repo.checkWeeklyRenewals()
        val secondRefresh = launch(Dispatchers.Default) { repo.refresh(acc2.id) }
        assertTrue("Second refresh should acquire stateMutex without waiting on store.write()", secondReadStarted.await(5, TimeUnit.SECONDS))

        releaseWrite.countDown()
        firstRefresh.join()
        secondRefresh.join()

        assertEquals(2, repo.accounts.value.count { it.lastSnapshot != null })
    }

    @Test
    fun refreshAllFiresAlertsOnlyAfterCommitAndSkipsOnWriteFailure() = runTest {
        val events = mutableListOf<String>()
        val failNextWrite = AtomicBoolean(false)
        val store = object : SecretStore {
            @Volatile var value: String? = null
            override fun read(): String? = value
            override fun write(text: String) {
                if (failNextWrite.get()) throw IllegalStateException("disk full")
                events += "write"
                value = text
            }
        }
        var used = 85
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":$used,"limit_window_seconds":18000,"reset_at":20000}}}""")
        }
        val api = ProviderApi(http)
        val repo = AccountRepository(
            store,
            ProviderLogin(api) { 0L },
            UsageService(api) { 0L },
            clock = { 0L },
            onAlerts = { _, alerts -> events += "alert:${alerts.single().threshold}" },
        )
        repo.add(Provider.CODEX, LoginResult("c", Credential("tok")))
        repo.refreshAll()
        events.clear()

        // When write succeeds, write must happen before alerts fire.
        used = 96
        repo.refreshAll()
        assertEquals(listOf("write", "alert:10"), events)

        // When write fails, alerts must not fire.
        events.clear()
        used = 98
        // Reset window by dropping below 50 first so next refresh would alert if it succeeded.
        val repo2 = AccountRepository(
            store,
            ProviderLogin(api) { 0L },
            UsageService(api) { 0L },
            clock = { 0L },
            onAlerts = { _, alerts -> events += "alert:${alerts.single().threshold}" },
        )
        used = 40
        repo2.refreshAll()
        events.clear()
        used = 96
        failNextWrite.set(true)
        val error = runCatching { repo2.refreshAll() }.exceptionOrNull()
        assertTrue(error is IllegalStateException)
        assertEquals(emptyList<String>(), events)
    }

    @Test
    fun benchmarkFiveAccountsWithMaxHistoryPoints() = runTest {
        val key = javax.crypto.KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
        val writes = AtomicInteger(0)
        val store = object : SecretStore {
            @Volatile var value: String? = null
            override fun read(): String? = value
            override fun write(text: String) {
                writes.incrementAndGet()
                val cipher = javax.crypto.Cipher.getInstance("AES/GCM/NoPadding")
                cipher.init(javax.crypto.Cipher.ENCRYPT_MODE, key)
                cipher.doFinal(text.toByteArray(Charsets.UTF_8))
                value = text
            }
        }

        val baseTime = 1_700_000_000_000L
        var now = baseTime
        val history = (0 until UsageHistoryRecorder.MAX_POINTS).map { i ->
            val at = baseTime - (UsageHistoryRecorder.MAX_POINTS - i) * 30L * 60_000L
            UsageHistoryPoint(
                atMillis = at,
                metrics = listOf(
                    Metric("5h", (i % 100).toDouble(), unit = "percent", resetsAtMillis = at + 18_000_000L),
                    Metric("Weekly", (i % 100).toDouble(), unit = "percent", resetsAtMillis = at + 604_800_000L),
                ),
            )
        }
        val initialAccounts = (1..5).map { idx ->
            Account(
                id = "bench-$idx",
                provider = Provider.CODEX,
                label = "Bench Account $idx",
                credential = Credential("tok-$idx", extras = mapOf(Credential.IDENTITY to "bench-$idx")),
                usageHistory = history,
            )
        }
        // Seed the store with 5 accounts x 672 history points each using the exact v1 StoredAccounts JSON schema.
        val accountsJson = LenientJson.encodeToString(
            kotlinx.serialization.builtins.ListSerializer(Account.serializer()),
            initialAccounts,
        )
        store.value = """{"version":1,"accounts":$accountsJson}"""

        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") { req ->
            val idx = req.headers["Authorization"]!!.removePrefix("Bearer tok-").toInt()
            HttpResponse(200, """{"rate_limit":{"primary_window":{"used_percent":${idx * 15},"limit_window_seconds":18000}}}""")
        }
        val api = ProviderApi(http)
        val repo = AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
        assertEquals(5, repo.accounts.value.size)
        assertTrue(repo.accounts.value.all { it.usageHistory.size == UsageHistoryRecorder.MAX_POINTS })

        // Warm up JIT/serializer before timing.
        repo.refreshAll()
        now += 15 * 60_000L

        // Baseline: 5 per-account refreshes (5 serialized full-store JSON encodes + AES-GCM writes).
        writes.set(0)
        val baselineStart = System.nanoTime()
        initialAccounts.forEach { repo.refresh(it.id) }
        val baselineNanos = System.nanoTime() - baselineStart
        val baselineWrites = writes.get()

        now += 15 * 60_000L

        // Post-fix: batched refreshAll() (1 full-store JSON encode + AES-GCM write).
        writes.set(0)
        val batchedStart = System.nanoTime()
        repo.refreshAll()
        val batchedNanos = System.nanoTime() - batchedStart
        val batchedWrites = writes.get()

        println(
            "Benchmark (5 accounts x ${UsageHistoryRecorder.MAX_POINTS} history points): " +
                "baseline=$baselineWrites writes in ${baselineNanos / 1_000_000.0}ms, " +
                "batched=$batchedWrites write in ${batchedNanos / 1_000_000.0}ms",
        )

        assertEquals(5, baselineWrites)
        assertEquals(1, batchedWrites)
        assertTrue(
            "Expected batched refreshAll() (${batchedNanos}ns) to be faster than 5-write baseline (${baselineNanos}ns)",
            batchedNanos < baselineNanos,
        )

        val reloaded = AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now }).accounts.value
        assertEquals(5, reloaded.size)
        reloaded.forEach { acc ->
            assertEquals(UsageHistoryRecorder.MAX_POINTS, acc.usageHistory.size)
            assertEquals(now, acc.lastUpdatedMillis)
        }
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

    @Test
    fun reauthenticatingWithAnotherStoredIdentityUpdatesMatchingAccountAndLeavesTargetUntouched() = runTest {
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

        val accountA = Account(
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
        val accountB = Account(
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

        val updated = repo.add(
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
    fun reauthenticatingWithNewDifferingIdentityInsertsNewAccountAndLeavesTargetUntouched() = runTest {
        val now = 10_000_000L
        val resetAt = now + 3_600_000L
        val historyA = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt))))
        val alertsA = mapOf("Session" to AlertMark(threshold = 20, resetsAtMillis = resetAt))
        val renewalsA = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))
        val snapshotA = UsageSnapshot("Pro", listOf(Metric("Weekly", 40.0, resetsAtMillis = resetAt)))

        val accountA = Account(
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

        val added = repo.add(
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
    fun reauthenticatingLegacyTargetOrMissingIncomingIdentityUpdatesTargetInPlace() = runTest {
        val now = 10_000_000L
        val resetAt = now + 3_600_000L
        val history = listOf(UsageHistoryPoint(now - 60_000L, listOf(Metric("Weekly", 55.0, resetsAtMillis = resetAt))))
        val alerts = mapOf("Session" to AlertMark(threshold = 50, resetsAtMillis = resetAt))
        val renewals = mapOf("Weekly" to WeeklyRenewalMark(resetsAtMillis = resetAt, notifiedLeadHours = setOf(24)))
        val snapshot = UsageSnapshot("Max", listOf(Metric("Weekly", 55.0, resetsAtMillis = resetAt)))

        // Case 1: legacy stored account without Credential.IDENTITY gets re-authenticated with a new identity.
        val legacyAccount = Account(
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
        val repo1 = repository(
            FakeHttp(),
            MemorySecretStore("""{"version":1,"accounts":[${LenientJson.encodeToString(Account.serializer(), legacyAccount)}]}"""),
            now = now,
        )
        val upgraded = repo1.add(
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
        val fallbackUpdated = repo1.add(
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
    fun blankCredentialIdentitiesAreTreatedAsAbsentAndDoNotCollide() = runTest {
        val repo = repository(FakeHttp())
        val first = repo.add(Provider.CLAUDE, LoginResult("first@exemplo.com", Credential("tok-1", extras = mapOf(Credential.IDENTITY to "   "))))
        val second = repo.add(Provider.CLAUDE, LoginResult("second@exemplo.com", Credential("tok-2", extras = mapOf(Credential.IDENTITY to ""))))

        assertEquals(2, repo.accounts.value.size)
        assertNotEquals(first.id, second.id)

        val updatedFirst = repo.add(
            provider = Provider.CLAUDE,
            result = LoginResult("first-updated@exemplo.com", Credential("tok-3", extras = mapOf(Credential.IDENTITY to " "))),
            targetAccountId = first.id,
        )
        assertEquals(2, repo.accounts.value.size)
        assertEquals(first.id, updatedFirst.id)
        assertEquals("tok-3", repo.accounts.value[0].credential.accessToken)
        assertEquals("tok-2", repo.accounts.value[1].credential.accessToken)
    }
}
