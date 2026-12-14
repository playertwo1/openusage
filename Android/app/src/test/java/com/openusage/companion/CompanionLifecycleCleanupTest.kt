package com.openusage.companion

import android.content.Context
import androidx.lifecycle.ViewModelStore
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.AlertBand
import com.openusage.companion.data.AlertWindow
import com.openusage.companion.data.CompanionRepository
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionViewModel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.util.concurrent.atomic.AtomicInteger

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class CompanionLifecycleCleanupTest {

    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    @Test
    fun viewModelOnClearedCallsRepositoryClose() {
        val closeCalls = AtomicInteger(0)
        val fakeRepo = object : CompanionRepository {
            override val state: StateFlow<CompanionUiState> = MutableStateFlow(CompanionUiState())
            override fun selectScenario(scenario: SimulationScenario) {}
            override fun pairWithHost(rawUrl: String, rawCode: String, onSuccess: () -> Unit): Boolean = false
            override fun disconnectAndClearLocalData() {}
            override fun retryConnection() {}
            override fun refreshOnForeground() {}
            override fun updateAlertsEnabled(enabled: Boolean) {}
            override fun updateAlertWindow(window: AlertWindow, enabled: Boolean) {}
            override fun updateAlertBand(band: AlertBand, enabled: Boolean) {}
            override fun updateNotificationPermission(granted: Boolean) {}
            override fun addOrReplaceFavorite(candidate: FavoriteMetricRef, replaceIndex: Int?) {}
            override fun removeFavorite(target: FavoriteMetricRef) {}
            override fun moveFavorite(fromIndex: Int, toIndex: Int) {}
            override fun notifyMissingAccountRedirect() {}
            override fun clearNotice() {}
            override fun close() {
                closeCalls.incrementAndGet()
            }
        }

        val viewModel = CompanionViewModel(fakeRepo)
        val store = ViewModelStore()
        store.put("companion", viewModel)
        assertEquals(0, closeCalls.get())

        store.clear()
        assertEquals(1, closeCalls.get())
    }

    @Test
    fun liveRepositoryCloseCancelsScopeClosesSqliteStoreAndIsIdempotent() {
        val dbName = "companion_lifecycle_cleanup_test.db"
        context.deleteDatabase(dbName)
        val sqliteStore = CompanionSqliteStore(context, dbName = dbName)
        val openDb = sqliteStore.writableDatabase
        assertTrue(openDb.isOpen)

        val vault = object : SecretVault {
            private var token: String? = null
            override fun saveToken(token: String) {
                this.token = token
            }
            override fun readToken(): String? = token
            override fun clear() {
                token = null
            }
        }
        val api = CompanionApiClient(object : CompanionTransport {
            override fun execute(method: String, url: String, bearerToken: String?, jsonBody: String?): HttpResponseData =
                HttpResponseData(503, "")
        })
        val repo = LiveCompanionRepository(
            appContext = context,
            sqliteStore = sqliteStore,
            vault = vault,
            api = api,
            fixtureReader = { path -> context.assets.open(path).bufferedReader(Charsets.UTF_8).use { it.readText() } },
            scheduleWork = {},
            cancelWork = {},
            notifyAlerts = {},
            updateWidgets = {},
        )

        assertTrue(repo.isScopeActive)
        assertTrue(openDb.isOpen)

        repo.close()
        assertFalse(repo.isScopeActive)
        assertFalse(openDb.isOpen)

        // Calling close() a second time must be safe and idempotent.
        repo.close()
        assertFalse(repo.isScopeActive)
        assertFalse(openDb.isOpen)
    }
}
