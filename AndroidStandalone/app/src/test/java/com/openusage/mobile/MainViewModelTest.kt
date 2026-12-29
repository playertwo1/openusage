package com.openusage.mobile

import com.openusage.mobile.core.AccountRepository
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.HttpClient
import com.openusage.mobile.core.HttpResponse
import com.openusage.mobile.core.LoginResult
import com.openusage.mobile.core.MemorySecretStore
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.ProviderApi
import com.openusage.mobile.core.ProviderLogin
import com.openusage.mobile.core.SecretStore
import com.openusage.mobile.core.UsageService
import com.openusage.mobile.ui.MainViewModel
import com.openusage.mobile.ui.SignInState
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.io.IOException
import java.net.URI
import java.util.Collections
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class MainViewModelTest {
    @Test
    fun refreshTracksAccountIdIgnoresDuplicatesAndClearsOnCompletion() {
        val requestStarted = CountDownLatch(1)
        val allowFinish = CountDownLatch(1)
        val calls = AtomicInteger(0)
        val http =
            HttpClient {
                calls.incrementAndGet()
                requestStarted.countDown()
                assertTrue("Timed out waiting to release HTTP call", allowFinish.await(5, TimeUnit.SECONDS))
                HttpResponse(200, """{"plan_type":"plus","rate_limit":{"primary_window":{"used_percent":34.0}}}""")
            }
        val api = ProviderApi(http)
        val login = ProviderLogin(api)
        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api))
        val account =
            runBlocking {
                repository.add(Provider.CODEX, LoginResult("voce@exemplo.com", Credential("token")))
            }
        val viewModel = MainViewModel(repository, login)

        viewModel.refresh(account)
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertTrue("Expected HTTP request to start", requestStarted.await(5, TimeUnit.SECONDS))
        assertTrue(account.id in viewModel.refreshingAccountIds.value)

        // Duplicate refresh for the same account while in-flight must be ignored.
        viewModel.refresh(account)
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(1, calls.get())

        allowFinish.countDown()
        waitUntil { account.id !in viewModel.refreshingAccountIds.value }
        assertFalse(account.id in viewModel.refreshingAccountIds.value)
        assertEquals(1, calls.get())
    }

    @Test
    fun refreshClearsAccountIdWhenRequestFails() {
        val http = HttpClient { throw IOException("network down") }
        val api = ProviderApi(http)
        val login = ProviderLogin(api)
        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api))
        val account =
            runBlocking {
                repository.add(Provider.CODEX, LoginResult("voce@exemplo.com", Credential("token")))
            }
        val viewModel = MainViewModel(repository, login)

        viewModel.refresh(account)
        waitUntil { account.id !in viewModel.refreshingAccountIds.value }
        assertFalse(account.id in viewModel.refreshingAccountIds.value)
    }

    @Test
    fun reauthenticateUpdatesAccountInPlaceAndPreservesHistory() {
        var now = 1_765_550_000_000L
        var expireReads = false
        val http =
            HttpClient { req ->
                when {
                    req.url == ProviderLogin.CLAUDE_TOKEN ->
                        HttpResponse(
                            200,
                            """{"access_token":"fresh-claude","refresh_token":"fresh-refresh","expires_in":3600}""",
                        )
                    req.url == ProviderLogin.CLAUDE_PROFILE ->
                        HttpResponse(
                            200,
                            """{"account":{"email":"dev@claude.ai"},"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""",
                        )
                    req.url == "https://api.anthropic.com/api/oauth/usage" -> {
                        if (expireReads) {
                            HttpResponse(401, "")
                        } else {
                            HttpResponse(
                                200,
                                """{"five_hour":{"utilization":85.0,"resets_at":"2025-12-12T20:00:00Z"},"seven_day":{"utilization":48.0,"resets_at":"2025-12-13T18:00:00Z"}}""",
                            )
                        }
                    }
                    else -> HttpResponse(404, "")
                }
            }
        val api = ProviderApi(http)
        val login = ProviderLogin(api) { now }
        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api) { now }, clock = { now })

        // Seed an account without Credential.IDENTITY, populate history/alert/renewal marks, then expire it with HTTP 401.
        val initial =
            runBlocking {
                val added = repository.add(Provider.CLAUDE, LoginResult("dev@claude.ai", Credential("expired-token")))
                repository.refresh(added.id)
                expireReads = true
                repository.refresh(added.id)
                repository.accounts.value.single()
            }
        assertTrue(initial.needsReauth)
        assertEquals("Sessão expirada. Entre de novo para atualizar esta conta.", initial.lastError)
        assertTrue(initial.usageHistory.isNotEmpty())
        assertTrue(initial.alertMarks.isNotEmpty())
        assertTrue(initial.weeklyRenewalMarks.isNotEmpty())

        expireReads = false
        now += 60_000L
        val viewModel = MainViewModel(repository, login)
        viewModel.setResumed(true)

        viewModel.reauthenticate(initial)
        waitUntil { viewModel.signIn.value is SignInState.Browser }
        val browserState = viewModel.signIn.value as SignInState.Browser
        assertEquals(Provider.CLAUDE, browserState.provider)

        val stateParam =
            URI(browserState.url)
                .rawQuery
                .split("&")
                .first { it.startsWith("state=") }
                .substringAfter("state=")
        viewModel.submitPastedCode("http://127.0.0.1/callback?code=auth-code-123&state=$stateParam")

        waitUntil {
            viewModel.signIn.value == SignInState.Idle &&
                repository.accounts.value
                    .single()
                    .credential.accessToken == "fresh-claude" &&
                repository.accounts.value
                    .single()
                    .lastUpdatedMillis == now
        }

        val updated = repository.accounts.value.single()
        assertEquals(1, repository.accounts.value.size)
        assertEquals(initial.id, updated.id)
        assertFalse(updated.needsReauth)
        assertNull(updated.lastError)
        assertEquals(initial.alertMarks, updated.alertMarks)
        assertEquals(initial.weeklyRenewalMarks, updated.weeklyRenewalMarks)
        assertTrue(updated.usageHistory.containsAll(initial.usageHistory))
    }

    @Test
    fun claudeSignInSurvivesProcessDeathAndCompletesOnTheSamePort() {
        val http =
            HttpClient { req ->
                when (req.url) {
                    ProviderLogin.CLAUDE_TOKEN ->
                        HttpResponse(
                            200,
                            """{"access_token":"at","refresh_token":"rt","expires_in":3600}""",
                        )
                    ProviderLogin.CLAUDE_PROFILE ->
                        HttpResponse(
                            200,
                            """{"account":{"email":"dev@claude.ai","uuid":"u"},"organization":{"uuid":"o"}}""",
                        )
                    else -> HttpResponse(200, """{"five_hour":{"utilization":12.0}}""")
                }
            }
        val api = ProviderApi(http)
        val pending = MemorySecretStore()
        val login = ProviderLogin(api)

        val firstRepository = AccountRepository(MemorySecretStore(), login, UsageService(api))
        val first = MainViewModel(firstRepository, login, pending)
        val owner = androidx.lifecycle.ViewModelStore().apply { put("first", first) }
        first.startSignIn(Provider.CLAUDE)
        waitUntil { first.signIn.value is SignInState.Browser }
        val query =
            URI((first.signIn.value as SignInState.Browser).url)
                .rawQuery
                .split("&")
                .associate { it.substringBefore("=") to java.net.URLDecoder.decode(it.substringAfter("="), "UTF-8") }
        val redirect = URI(query.getValue("redirect_uri"))

        // The process ends: its scope and listener go away, only the saved sign-in stays.
        owner.clear()
        waitUntil { runCatching { java.net.Socket("127.0.0.1", redirect.port).close() }.isFailure }

        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api))
        val second = MainViewModel(repository, login, pending)
        waitUntil { second.signIn.value is SignInState.Browser }
        assertTrue((second.signIn.value as SignInState.Browser).restored)
        java.net.Socket("127.0.0.1", redirect.port).use { socket ->
            socket.getOutputStream().write(
                "GET /callback?code=c1&state=${query["state"]} HTTP/1.1\r\nHost: localhost\r\n\r\n".toByteArray(),
            )
            assertTrue(
                socket
                    .getInputStream()
                    .readBytes()
                    .decodeToString()
                    .startsWith("HTTP/1.1 200"),
            )
        }
        second.setResumed(true)

        waitUntil {
            repository.accounts.value
                .singleOrNull()
                ?.lastSnapshot != null
        }
        assertEquals(
            "dev@claude.ai",
            repository.accounts.value
                .single()
                .label,
        )
        assertEquals(SignInState.Idle, second.signIn.value)
        assertEquals("", pending.value)
    }

    @Test
    fun cancelledOrStaleSignInIsNotRestored() {
        val api = ProviderApi { HttpResponse(404, "") }
        val login = ProviderLogin(api)
        val pending = MemorySecretStore()

        fun viewModel() = MainViewModel(AccountRepository(MemorySecretStore(), login, UsageService(api)), login, pending)

        val cancelled = viewModel()
        cancelled.startSignIn(Provider.CLAUDE)
        waitUntil { cancelled.signIn.value is SignInState.Browser }
        assertTrue(pending.value!!.isNotBlank())
        cancelled.cancelSignIn()
        waitUntil { pending.value == "" }
        val afterCancel = viewModel()
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(SignInState.Idle, afterCancel.signIn.value)

        pending.value =
            com.openusage.mobile.core
                .PendingBrowserSignIn(Provider.CLAUDE, "s", "v", 0, null, 0L)
                .encode()
        val afterStale = viewModel()
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertEquals(SignInState.Idle, afterStale.signIn.value)
    }

    @Test
    fun failureWhileSavingTheAccountIsShownInsteadOfCrashing() {
        val api = ProviderApi { HttpResponse(200, """{"access_token":"at"}""") }
        val login = ProviderLogin(api)
        val broken =
            object : com.openusage.mobile.core.SecretStore {
                override fun read(): String? = null

                override fun write(text: String) = throw IOException("disk")
            }
        val viewModel = MainViewModel(AccountRepository(broken, login, UsageService(api)), login)
        viewModel.setResumed(true)
        viewModel.startSignIn(Provider.CLAUDE)
        waitUntil { viewModel.signIn.value is SignInState.Browser }
        val state = (viewModel.signIn.value as SignInState.Browser).url.substringAfter("&state=").substringBefore("&")
        viewModel.submitPastedCode("code#$state")
        waitUntil { viewModel.signIn.value is SignInState.Failed }
        assertTrue(viewModel.accounts.value.isEmpty())
    }

    @Test
    fun manualRefreshEmitsCooldownMessageWhileRefreshIfStaleStaysSilent() {
        val now = 1_765_550_000_000L
        val http = HttpClient { HttpResponse(429, "") }
        val api = ProviderApi(http)
        val login = ProviderLogin(api) { now }
        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api) { now }, clock = { now })
        val account =
            runBlocking {
                val added = repository.add(Provider.CODEX, LoginResult("voce@exemplo.com", Credential("token")))
                // Trigger 429 once so account enters 15-minute cooldown.
                repository.refresh(added.id)
                repository.accounts.value.single()
            }
        val viewModel = MainViewModel(repository, login, clock = { now })
        val messages = mutableListOf<String>()
        val collector =
            kotlinx.coroutines.CoroutineScope(kotlinx.coroutines.Dispatchers.Unconfined).launch {
                viewModel.userMessages.collect { messages += it }
            }
        try {
            // Automatic refreshIfStale must stay silent even when account is in cooldown.
            viewModel.refreshIfStale()
            waitUntil { !viewModel.refreshing.value }
            assertTrue("refreshIfStale must not emit cooldown snackbar", messages.isEmpty())

            // Manual single-account refresh must emit pt-BR cooldown message.
            viewModel.refresh(account)
            waitUntil { account.id !in viewModel.refreshingAccountIds.value && messages.size == 1 }
            assertTrue(messages[0].contains("voce@exemplo.com") && messages[0].contains("15 min"))

            // Manual refreshAll must emit pt-BR cooldown message.
            viewModel.refreshAll()
            waitUntil { !viewModel.refreshing.value && messages.size == 2 }
            assertTrue(messages[1].contains("aguardando limite de requisições", ignoreCase = true))
        } finally {
            collector.cancel()
        }
    }

    @Test
    fun pendingStoreReadsAndWritesRunOnInjectedIoDispatcher() {
        val mainThread = Thread.currentThread().name
        val readThreads = Collections.synchronizedList(mutableListOf<String>())
        val writeThreads = Collections.synchronizedList(mutableListOf<String>())
        val pending =
            object : SecretStore {
                @Volatile var value: String? = null

                override fun read(): String? {
                    readThreads += Thread.currentThread().name
                    return value
                }

                override fun write(text: String) {
                    writeThreads += Thread.currentThread().name
                    value = text
                }
            }
        val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-pending-io") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(200, """{"access_token":"at"}""") }
            val login = ProviderLogin(api)
            val repo = AccountRepository(MemorySecretStore(), login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repo, login, pending, ioDispatcher = ioDispatcher)

            waitUntil { readThreads.isNotEmpty() }
            assertEquals(1, readThreads.size)
            assertTrue(
                "Expected test-pending-io thread, got ${readThreads.single()}",
                readThreads.single().startsWith("test-pending-io"),
            )
            assertNotEquals(mainThread, readThreads.single())

            viewModel.startSignIn(Provider.CLAUDE)
            waitUntil { viewModel.signIn.value is SignInState.Browser }
            viewModel.cancelSignIn()
            waitUntil { pending.value == "" && writeThreads.size >= 2 }

            writeThreads.forEach { threadName ->
                assertTrue("Expected test-pending-io thread, got $threadName", threadName.startsWith("test-pending-io"))
                assertNotEquals(mainThread, threadName)
            }
        } finally {
            executor.shutdownNow()
        }
    }

    @Test
    fun cancelSignInSerializesAfterInFlightSavePending() {
        val saveStarted = CountDownLatch(1)
        val releaseSave = CountDownLatch(1)
        val blockFirstNonEmptyWrite = AtomicBoolean(true)
        val activeWrites = AtomicInteger(0)
        val overlappingWrites = AtomicInteger(0)
        val writtenValues = Collections.synchronizedList(mutableListOf<String>())
        val pending =
            object : SecretStore {
                @Volatile var value: String? = null

                override fun read(): String? = value

                override fun write(text: String) {
                    if (activeWrites.incrementAndGet() > 1) {
                        overlappingWrites.incrementAndGet()
                    }
                    try {
                        if (text.isNotEmpty() && blockFirstNonEmptyWrite.compareAndSet(true, false)) {
                            saveStarted.countDown()
                            assertTrue(releaseSave.await(5, TimeUnit.SECONDS))
                        }
                        value = text
                        writtenValues += text
                    } finally {
                        activeWrites.decrementAndGet()
                    }
                }
            }

        val executor = Executors.newFixedThreadPool(2) { runnable -> Thread(runnable, "test-pending-pool") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(404, "") }
            val login = ProviderLogin(api)
            val repo = AccountRepository(MemorySecretStore(), login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repo, login, pending, ioDispatcher = ioDispatcher)

            viewModel.startSignIn(Provider.CLAUDE)
            waitUntil { saveStarted.count == 0L }

            // Cancel while savePending is still blocked inside pendingStore.write().
            viewModel.cancelSignIn()
            assertEquals(SignInState.Idle, viewModel.signIn.value)

            releaseSave.countDown()
            waitUntil { writtenValues.size >= 2 && writtenValues.last() == "" }

            assertEquals("pendingStore writes must not overlap", 0, overlappingWrites.get())
            assertEquals("Final pendingStore value must be cleared after cancelSignIn", "", pending.value)
        } finally {
            executor.shutdownNow()
        }
    }

    private fun waitUntil(
        timeoutMs: Long = 5_000L,
        predicate: () -> Boolean,
    ) {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            shadowOf(android.os.Looper.getMainLooper()).idle()
            if (predicate()) return
            Thread.sleep(10)
        }
        shadowOf(android.os.Looper.getMainLooper()).idle()
        assertTrue("Condition not met within ${timeoutMs}ms", predicate())
    }
}
