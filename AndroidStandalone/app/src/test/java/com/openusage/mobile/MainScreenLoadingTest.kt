package com.openusage.mobile

import android.os.Looper
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import com.openusage.mobile.core.AccountRepository
import com.openusage.mobile.core.HttpResponse
import com.openusage.mobile.core.MemorySecretStore
import com.openusage.mobile.core.ProviderApi
import com.openusage.mobile.core.ProviderLogin
import com.openusage.mobile.core.SecretStore
import com.openusage.mobile.core.UsageService
import com.openusage.mobile.ui.MainScreen
import com.openusage.mobile.ui.MainViewModel
import com.openusage.mobile.ui.MobileTheme
import kotlinx.coroutines.asCoroutineDispatcher
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class MainScreenLoadingTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun mainScreenWaitsForInitialLoadAndDisplaysReactiveLoadError() {
        val readStarted = CountDownLatch(1)
        val releaseRead = CountDownLatch(1)
        val store =
            object : SecretStore {
                override fun read(): String? {
                    readStarted.countDown()
                    assertTrue(releaseRead.await(5, TimeUnit.SECONDS))
                    error("Keystore decryption failed")
                }

                override fun write(text: String) = Unit
            }
        val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-screen-load") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(200, "{}") }
            val login = ProviderLogin(api)
            val repository = AccountRepository(store, login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repository, login, MemorySecretStore(), ioDispatcher = ioDispatcher)

            compose.setContent {
                MobileTheme {
                    MainScreen(viewModel = viewModel)
                }
            }

            assertTrue("Expected async load to start", readStarted.await(5, TimeUnit.SECONDS))
            compose.waitForIdle()

            // While loading, MainScreen must NOT flash EmptyState.
            compose.onAllNodesWithText("Nenhuma conta ainda").assertCountEquals(0)
            compose.onNodeWithContentDescription("Carregando contas").assertIsDisplayed()

            releaseRead.countDown()
            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.isLoaded.value
            }
            compose.waitForIdle()

            // After loading fails, MainScreen displays EmptyState and reactive loadError.
            compose.onNodeWithText("Nenhuma conta ainda").assertIsDisplayed()
            compose
                .onNodeWithText(
                    "Não foi possível ler as contas salvas neste aparelho. Adicione as contas de novo.",
                ).assertIsDisplayed()
        } finally {
            releaseRead.countDown()
            executor.shutdownNow()
        }
    }

    @Test
    fun mainScreenDoesNotFlashEmptyStateBeforeSavedAccountsLoad() {
        val readStarted = CountDownLatch(1)
        val releaseRead = CountDownLatch(1)
        val storedJson =
            """{"version":1,"accounts":[{"id":"a1","provider":"CODEX","label":"saved@exemplo.com","credential":{"accessToken":"tok"}}]}"""
        val store =
            object : SecretStore {
                override fun read(): String {
                    readStarted.countDown()
                    assertTrue(releaseRead.await(5, TimeUnit.SECONDS))
                    return storedJson
                }

                override fun write(text: String) = Unit
            }
        val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-screen-accounts") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(200, "{}") }
            val login = ProviderLogin(api)
            val repository = AccountRepository(store, login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repository, login, MemorySecretStore(), ioDispatcher = ioDispatcher)

            compose.setContent {
                MobileTheme {
                    MainScreen(viewModel = viewModel)
                }
            }

            assertTrue("Expected async load to start", readStarted.await(5, TimeUnit.SECONDS))
            compose.waitForIdle()

            // While loading, MainScreen must NOT flash EmptyState.
            compose.onAllNodesWithText("Nenhuma conta ainda").assertCountEquals(0)
            compose.onNodeWithContentDescription("Carregando contas").assertIsDisplayed()

            releaseRead.countDown()
            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.isLoaded.value
            }
            compose.waitForIdle()

            // Once loaded, saved accounts appear and EmptyState is never shown.
            compose.onAllNodesWithText("Nenhuma conta ainda").assertCountEquals(0)
            compose.onNodeWithText("saved@exemplo.com").assertIsDisplayed()
        } finally {
            releaseRead.countDown()
            executor.shutdownNow()
        }
    }
}
