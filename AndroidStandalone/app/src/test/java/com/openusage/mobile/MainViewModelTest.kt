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
import com.openusage.mobile.core.UsageService
import com.openusage.mobile.ui.MainViewModel
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.io.IOException
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger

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
