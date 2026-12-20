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
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import java.net.URI
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.io.IOException
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class MainViewModelTest {

    @Test
    fun refreshTracksAccountIdIgnoresDuplicatesAndClearsOnCompletion() {
        val requestStarted = CountDownLatch(1)
        val allowFinish = CountDownLatch(1)
        val calls = AtomicInteger(0)
        val http = HttpClient {
            calls.incrementAndGet()
            requestStarted.countDown()
            assertTrue("Timed out waiting to release HTTP call", allowFinish.await(5, TimeUnit.SECONDS))
            HttpResponse(200, """{"plan_type":"plus","rate_limit":{"primary_window":{"used_percent":34.0}}}""")
        }
        val api = ProviderApi(http)
        val login = ProviderLogin(api)
        val repository = AccountRepository(MemorySecretStore(), login, UsageService(api))
        val account = runBlocking {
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
        val account = runBlocking {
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
        val http = HttpClient { req ->
            when {
                req.url == ProviderLogin.CLAUDE_TOKEN ->
                    HttpResponse(200, """{"access_token":"fresh-claude","refresh_token":"fresh-refresh","expires_in":3600}""")
                req.url == ProviderLogin.CLAUDE_PROFILE ->
                    HttpResponse(200, """{"account":{"email":"dev@claude.ai"},"organization":{"organization_type":"claude_max","rate_limit_tier":"default_claude_max_5x"}}""")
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
        val initial = runBlocking {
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

        val stateParam = URI(browserState.url).rawQuery
            .split("&")
            .first { it.startsWith("state=") }
            .substringAfter("state=")
        viewModel.submitPastedCode("http://127.0.0.1/callback?code=auth-code-123&state=$stateParam")

        waitUntil {
            viewModel.signIn.value == SignInState.Idle &&
                repository.accounts.value.single().credential.accessToken == "fresh-claude" &&
                repository.accounts.value.single().lastUpdatedMillis == now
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
    fun loadsAccountsOffCallerThreadAndRefreshIfStaleWaitsForHydration() {
        val callerThread = Thread.currentThread().name
        val readThread = AtomicReference<String?>(null)
        val readStarted = CountDownLatch(1)
        val releaseRead = CountDownLatch(1)
        val usageCalls = AtomicInteger(0)

        val seedStore = MemorySecretStore()
        val seedApi = ProviderApi(HttpClient { HttpResponse(200, "{}") })
        val seedRepo = AccountRepository(seedStore, ProviderLogin(seedApi), UsageService(seedApi))
        runBlocking {
            seedRepo.add(Provider.CODEX, LoginResult("voce@exemplo.com", Credential("token")))
        }

        val blockingStore = object : SecretStore {
            override fun read(): String? {
                readThread.set(Thread.currentThread().name)
                readStarted.countDown()
                assertTrue("Timed out waiting to release store read", releaseRead.await(5, TimeUnit.SECONDS))
                return seedStore.value
            }

            override fun write(text: String) {
                seedStore.value = text
            }
        }
        val http = HttpClient {
            usageCalls.incrementAndGet()
            HttpResponse(200, """{"plan_type":"plus","rate_limit":{"primary_window":{"used_percent":42.0}}}""")
        }
        val executor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "viewmodel-test-io")
        }
        try {
            val api = ProviderApi(http)
            val login = ProviderLogin(api)
            val repository = AccountRepository(
                store = blockingStore,
                login = login,
                usage = UsageService(api),
                ioDispatcher = executor.asCoroutineDispatcher(),
            )
            // Repository creation must not run store.read synchronously.
            assertNull(readThread.get())
            assertFalse(repository.loaded.value)

            val viewModel = MainViewModel(repository, login)
            assertFalse(viewModel.loaded.value)
            assertTrue(viewModel.accounts.value.isEmpty())

            // Trigger refreshIfStale while hydration is still blocked; it must await load and then refresh.
            viewModel.refreshIfStale()
            shadowOf(android.os.Looper.getMainLooper()).idle()
            assertTrue("Expected store.read to begin on ioDispatcher", readStarted.await(5, TimeUnit.SECONDS))
            assertTrue("Expected viewmodel-test-io thread, got ${readThread.get()}", readThread.get()!!.startsWith("viewmodel-test-io"))
            assertNotEquals(callerThread, readThread.get())

            releaseRead.countDown()
            waitUntil {
                viewModel.loaded.value &&
                    viewModel.accounts.value.size == 1 &&
                    viewModel.accounts.value.single().lastSnapshot != null &&
                    !viewModel.refreshing.value
            }
            assertEquals(1, usageCalls.get())
            assertNull(viewModel.loadError.value)
        } finally {
            releaseRead.countDown()
            executor.shutdownNow()
        }
    }

    @Test
    fun exposesLoadErrorAsStateFlowWhenStoreReadFails() {
        val failingStore = object : SecretStore {
            override fun read(): String = throw IllegalStateException("keystore broken")
            override fun write(text: String) = Unit
        }
        val executor = Executors.newSingleThreadExecutor { runnable ->
            Thread(runnable, "viewmodel-error-io")
        }
        try {
            val api = ProviderApi(HttpClient { HttpResponse(200, "{}") })
            val login = ProviderLogin(api)
            val repository = AccountRepository(
                store = failingStore,
                login = login,
                usage = UsageService(api),
                ioDispatcher = executor.asCoroutineDispatcher(),
            )
            val viewModel = MainViewModel(repository, login)
            waitUntil { viewModel.loaded.value }
            assertTrue(viewModel.accounts.value.isEmpty())
            assertNotNull(viewModel.loadError.value)
        } finally {
            executor.shutdownNow()
        }
    }

    private fun waitUntil(timeoutMs: Long = 5_000L, predicate: () -> Boolean) {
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
