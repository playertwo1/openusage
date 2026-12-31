package com.openusage.mobile

import android.os.Looper
import androidx.activity.ComponentActivity
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.junit4.StateRestorationTester
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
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
import org.junit.Assert.assertEquals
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
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class MainScreenLoadingTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun mainScreenWaitsForInitialLoadDisplaysLoadErrorStateAndRecoversOnRetry() {
        val readStarted = CountDownLatch(1)
        val releaseRead = CountDownLatch(1)
        val reads = AtomicInteger(0)
        val writes = AtomicInteger(0)
        val storedJson =
            """{"version":1,"accounts":[{"id":"a1","provider":"CODEX","label":"recovered@exemplo.com","credential":{"accessToken":"tok"}}]}"""
        val store =
            object : SecretStore {
                override fun read(): String {
                    val attempt = reads.incrementAndGet()
                    if (attempt == 1) {
                        readStarted.countDown()
                        assertTrue(releaseRead.await(5, TimeUnit.SECONDS))
                        error("Keystore decryption failed")
                    }
                    return storedJson
                }

                override fun write(text: String) {
                    writes.incrementAndGet()
                }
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

            // After loading fails, MainScreen displays LoadErrorState (not EmptyState) with LiveRegionMode.Polite.
            compose.onAllNodesWithText("Nenhuma conta ainda").assertCountEquals(0)
            compose.onNodeWithText("Erro ao carregar contas").assertIsDisplayed()
            compose.onAllNodesWithText("Conta").assertCountEquals(0)
            compose.onNodeWithText("Não foi possível carregar suas contas").assertIsDisplayed()
            compose
                .onNodeWithText(
                    "Não foi possível ler as contas salvas neste aparelho. Adicione as contas de novo.",
                ).assertIsDisplayed()
                .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))

            // Tapping "Adicionar conta" while in load-error state requires overwrite confirmation.
            compose.onNodeWithText("Adicionar conta").assertIsDisplayed().performClick()
            compose.waitForIdle()
            compose.onNodeWithText("Substituir contas salvas?").assertIsDisplayed()
            compose.onNodeWithText("Cancelar").performClick()
            compose.waitForIdle()
            assertEquals("Dismissing overwrite dialog must not write to store", 0, writes.get())

            // Tapping "Tentar novamente" reloads accounts safely without overwriting.
            compose.onNodeWithText("Tentar novamente").assertIsDisplayed().performClick()
            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.accounts.value.isNotEmpty()
            }
            compose.waitForIdle()
            compose.onNodeWithText("recovered@exemplo.com").assertIsDisplayed()
            assertEquals("Retry reload must not write to store", 0, writes.get())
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

    @Test
    fun emptyStateRendersSingleAddAccountButtonAndHidesHeaderAddPill() {
        val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-screen-empty") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(200, "{}") }
            val login = ProviderLogin(api)
            val repository = AccountRepository(MemorySecretStore(), login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repository, login, MemorySecretStore(), ioDispatcher = ioDispatcher)

            compose.setContent {
                MobileTheme {
                    MainScreen(viewModel = viewModel)
                }
            }

            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.isLoaded.value
            }
            compose.waitForIdle()

            compose.onNodeWithText("Nenhuma conta ainda").assertIsDisplayed()
            compose.onNodeWithText("Conecte suas contas").assertIsDisplayed()
            compose.onAllNodesWithText("Adicionar conta").assertCountEquals(1)
            compose.onAllNodesWithText("Conta").assertCountEquals(0)
        } finally {
            executor.shutdownNow()
        }
    }

    @Test
    fun filtersPersistAcrossStateRestorationAndClearWhenWarningsResolve() {
        val storedJson =
            """
            {
              "version": 1,
              "accounts": [
                {
                  "id": "claude-1",
                  "provider": "CLAUDE",
                  "label": "alerta@claude.ai",
                  "credential": {"accessToken": "tok-1"},
                  "lastSnapshot": {
                    "plan": "Max",
                    "metrics": [{"label": "Session", "value": 92.0, "unit": "percent"}]
                  }
                },
                {
                  "id": "codex-1",
                  "provider": "CODEX",
                  "label": "saudavel@codex.ai",
                  "credential": {"accessToken": "tok-2"},
                  "lastSnapshot": {
                    "plan": "Plus",
                    "metrics": [{"label": "Session", "value": 25.0, "unit": "percent"}]
                  }
                }
              ]
            }
            """.trimIndent()
        val store = MemorySecretStore().apply { write(storedJson) }
        val executor = Executors.newSingleThreadExecutor { runnable -> Thread(runnable, "test-screen-filters") }
        try {
            val ioDispatcher = executor.asCoroutineDispatcher()
            val api = ProviderApi { HttpResponse(200, "{}") }
            val login = ProviderLogin(api)
            val repository = AccountRepository(store, login, UsageService(api), ioDispatcher = ioDispatcher)
            val viewModel = MainViewModel(repository, login, MemorySecretStore(), ioDispatcher = ioDispatcher)
            val restorationTester = StateRestorationTester(compose)

            restorationTester.setContent {
                MobileTheme {
                    MainScreen(viewModel = viewModel)
                }
            }

            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.accounts.value.size == 2
            }
            compose.waitForIdle()

            // Select Codex provider filter and verify it survives state restoration.
            compose.onAllNodesWithText("Codex")[0].performClick()
            compose.waitForIdle()
            compose.onAllNodesWithText("alerta@claude.ai").assertCountEquals(0)
            compose.onNodeWithText("saudavel@codex.ai").assertIsDisplayed()

            restorationTester.emulateSavedInstanceStateRestore()
            compose.waitForIdle()
            compose.onAllNodesWithText("alerta@claude.ai").assertCountEquals(0)
            compose.onNodeWithText("saudavel@codex.ai").assertIsDisplayed()

            // Toggle ATENÇÃO filter and verify it survives state restoration.
            compose.onNodeWithText("ATENÇÃO").performClick()
            compose.waitForIdle()
            compose.onNodeWithText("ATENÇÃO").assertIsSelected()
            compose.onNodeWithText("alerta@claude.ai").assertIsDisplayed()
            compose.onAllNodesWithText("saudavel@codex.ai").assertCountEquals(0)

            restorationTester.emulateSavedInstanceStateRestore()
            compose.waitForIdle()
            compose.onNodeWithText("ATENÇÃO").assertIsSelected()
            compose.onNodeWithText("alerta@claude.ai").assertIsDisplayed()
            compose.onAllNodesWithText("saudavel@codex.ai").assertCountEquals(0)

            // Removing the only warning account drops attentionCount to 0 and resets the filter cleanly.
            val warningAccount = viewModel.accounts.value.first { it.id == "claude-1" }
            viewModel.remove(warningAccount)
            compose.waitUntil(timeoutMillis = 5_000L) {
                shadowOf(Looper.getMainLooper()).idle()
                viewModel.accounts.value.size == 1
            }
            compose.waitForIdle()
            compose.onNodeWithText("saudavel@codex.ai").assertIsDisplayed()
        } finally {
            executor.shutdownNow()
        }
    }
}
