package com.openusage.companion

import android.Manifest
import android.content.pm.ActivityInfo
import android.content.pm.ResolveInfo
import android.provider.Settings
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.unit.dp
import androidx.core.app.ActivityOptionsCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.security.SecretVault
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.alerts.AlertsScreen
import com.openusage.companion.ui.components.PermissionStatus
import com.openusage.companion.ui.components.buildAppDetailsSettingsIntent
import com.openusage.companion.ui.components.buildAppNotificationSettingsIntent
import com.openusage.companion.ui.components.classifyPermissionsResult
import com.openusage.companion.ui.components.resolveAppNotificationSettingsIntent
import com.openusage.companion.ui.settings.BluetoothPairingScreen
import com.openusage.companion.ui.settings.PairingScreen
import com.openusage.companion.ui.theme.CompanionTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import java.io.File

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi")
class PermissionRecoveryTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    private class FakeVault : SecretVault {
        private var token: String? = null
        private var btToken: String? = null

        override fun saveToken(token: String) {
            this.token = token
        }

        override fun readToken(): String? = token

        override fun saveBluetoothToken(token: String) {
            btToken = token
        }

        override fun readBluetoothToken(): String? = btToken

        override fun clearBluetoothToken() {
            btToken = null
        }

        override fun clear() {
            token = null
            btToken = null
        }
    }

    private fun fakeRegistryOwner(
        onSinglePermission: ((String) -> Boolean)? = null,
        onMultiplePermissions: ((Array<String>) -> Map<String, Boolean>)? = null,
    ): ActivityResultRegistryOwner =
        object : ActivityResultRegistryOwner {
            override val activityResultRegistry: ActivityResultRegistry =
                object : ActivityResultRegistry() {
                    override fun <I, O> onLaunch(
                        requestCode: Int,
                        contract: ActivityResultContract<I, O>,
                        input: I,
                        options: ActivityOptionsCompat?,
                    ) {
                        when (input) {
                            is String -> {
                                val granted = onSinglePermission?.invoke(input) ?: false
                                dispatchResult(requestCode, granted)
                            }
                            is Array<*> -> {
                                @Suppress("UNCHECKED_CAST")
                                val perms = input as Array<String>
                                val grants =
                                    onMultiplePermissions?.invoke(perms)
                                        ?: perms.associateWith { false }
                                dispatchResult(requestCode, grants)
                            }
                        }
                    }
                }
        }

    private fun registerNotificationSettingsActivity() {
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        val intent = buildAppNotificationSettingsIntent(composeRule.activity.packageName)
        val resolveInfo =
            ResolveInfo().apply {
                activityInfo =
                    ActivityInfo().apply {
                        packageName = "com.android.settings"
                        name = "com.android.settings.NotificationSettings"
                    }
            }
        @Suppress("DEPRECATION")
        pm.addResolveInfoForIntent(intent, resolveInfo)
    }

    @Test
    fun classifyPermissionsResultHandlesRetryableAndPermanentDenials() {
        // Granted
        assertEquals(
            PermissionStatus.Granted,
            classifyPermissionsResult(
                requiredPermissions = listOf(Manifest.permission.CAMERA),
                grants = mapOf(Manifest.permission.CAMERA to true),
                isPermissionGranted = { false },
                rationaleBeforeByPermission = mapOf(Manifest.permission.CAMERA to false),
                shouldShowRationaleAfter = { false },
            ),
        )

        // First denial: rationaleBefore = false, rationaleAfter = true -> RetryableDenied
        assertEquals(
            PermissionStatus.RetryableDenied,
            classifyPermissionsResult(
                requiredPermissions = listOf(Manifest.permission.CAMERA),
                grants = mapOf(Manifest.permission.CAMERA to false),
                isPermissionGranted = { false },
                rationaleBeforeByPermission = mapOf(Manifest.permission.CAMERA to false),
                shouldShowRationaleAfter = { true },
            ),
        )

        // Second denial: rationaleBefore = true, rationaleAfter = false -> PermanentlyDenied
        assertEquals(
            PermissionStatus.PermanentlyDenied,
            classifyPermissionsResult(
                requiredPermissions = listOf(Manifest.permission.CAMERA),
                grants = mapOf(Manifest.permission.CAMERA to false),
                isPermissionGranted = { false },
                rationaleBeforeByPermission = mapOf(Manifest.permission.CAMERA to true),
                shouldShowRationaleAfter = { false },
            ),
        )

        // Suppressed dialog: rationaleBefore = false, rationaleAfter = false -> PermanentlyDenied
        assertEquals(
            PermissionStatus.PermanentlyDenied,
            classifyPermissionsResult(
                requiredPermissions = listOf(Manifest.permission.CAMERA),
                grants = mapOf(Manifest.permission.CAMERA to false),
                isPermissionGranted = { false },
                rationaleBeforeByPermission = mapOf(Manifest.permission.CAMERA to false),
                shouldShowRationaleAfter = { false },
            ),
        )

        // Multi-permission: one granted, one permanently denied -> PermanentlyDenied
        assertEquals(
            PermissionStatus.PermanentlyDenied,
            classifyPermissionsResult(
                requiredPermissions =
                    listOf(
                        Manifest.permission.BLUETOOTH_SCAN,
                        Manifest.permission.BLUETOOTH_CONNECT,
                    ),
                grants =
                    mapOf(
                        Manifest.permission.BLUETOOTH_SCAN to true,
                        Manifest.permission.BLUETOOTH_CONNECT to false,
                    ),
                isPermissionGranted = { it == Manifest.permission.BLUETOOTH_SCAN },
                rationaleBeforeByPermission =
                    mapOf(
                        Manifest.permission.BLUETOOTH_SCAN to false,
                        Manifest.permission.BLUETOOTH_CONNECT to true,
                    ),
                shouldShowRationaleAfter = { perm ->
                    perm != Manifest.permission.BLUETOOTH_CONNECT
                },
            ),
        )

        // Empty required permissions (e.g. API < 31 Bluetooth or API < 33 notifications) -> Granted
        assertEquals(
            PermissionStatus.Granted,
            classifyPermissionsResult(
                requiredPermissions = emptyList(),
                grants = emptyMap(),
                isPermissionGranted = { false },
                rationaleBeforeByPermission = emptyMap(),
                shouldShowRationaleAfter = { false },
            ),
        )
    }

    @Test
    fun settingsIntentHelpersBuildExpectedActionsAndFallback() {
        val pkg = composeRule.activity.packageName
        val detailsIntent = buildAppDetailsSettingsIntent(pkg)
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, detailsIntent.action)
        assertEquals("package:$pkg", detailsIntent.dataString)

        val notifIntent = buildAppNotificationSettingsIntent(pkg)
        assertEquals(Settings.ACTION_APP_NOTIFICATION_SETTINGS, notifIntent.action)
        assertEquals(pkg, notifIntent.getStringExtra(Settings.EXTRA_APP_PACKAGE))

        // Without a registered notification settings handler, fallback to app details settings.
        val fallback = resolveAppNotificationSettingsIntent(composeRule.activity)
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, fallback.action)
        assertEquals("package:$pkg", fallback.dataString)

        // With a registered notification settings handler, resolve to notification settings.
        registerNotificationSettingsActivity()
        val resolved = resolveAppNotificationSettingsIntent(composeRule.activity)
        assertEquals(Settings.ACTION_APP_NOTIFICATION_SETTINGS, resolved.action)
        assertEquals(pkg, resolved.getStringExtra(Settings.EXTRA_APP_PACKAGE))
    }

    @Test
    fun liveRepositoryDoesNotMutateNotificationPermissionToFalseWhileOsAllowsIt() {
        val app = composeRule.activity.application
        Shadows.shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS)

        val dbFile = File.createTempFile("perm-recovery-live-", ".db")
        val store = CompanionSqliteStore(composeRule.activity, dbName = dbFile.absolutePath)
        val repo =
            LiveCompanionRepository(
                appContext = composeRule.activity,
                sqliteStore = store,
                vault = FakeVault(),
                api = CompanionApiClient(),
                fixtureReader = { "{}" },
                scheduleWork = {},
                cancelWork = {},
                notifyAlerts = {},
                updateWidgets = {},
            )
        try {
            assertFalse(repo.state.value.demoMode)
            assertTrue(repo.state.value.alertPrefs.notificationsPermissionGranted)

            // Live mode must NOT clear notificationsPermissionGranted to false while OS grants it.
            repo.updateNotificationPermission(false)
            assertTrue(repo.state.value.alertPrefs.notificationsPermissionGranted)

            // Revoke OS permission and refreshOnForeground -> updates immediately to false.
            Shadows.shadowOf(app).denyPermissions(Manifest.permission.POST_NOTIFICATIONS)
            repo.refreshOnForeground()
            assertFalse(repo.state.value.alertPrefs.notificationsPermissionGranted)

            // Grant OS permission and refreshOnForeground -> updates immediately to true.
            Shadows.shadowOf(app).grantPermissions(Manifest.permission.POST_NOTIFICATIONS)
            repo.refreshOnForeground()
            assertTrue(repo.state.value.alertPrefs.notificationsPermissionGranted)

            // Demo mode preserves simulated toggling.
            repo.selectScenario(SimulationScenario.VALID)
            assertTrue(repo.state.value.demoMode)
            repo.updateNotificationPermission(false)
            assertFalse(repo.state.value.alertPrefs.notificationsPermissionGranted)
            repo.updateNotificationPermission(true)
            assertTrue(repo.state.value.alertPrefs.notificationsPermissionGranted)
        } finally {
            repo.close()
            store.close()
            dbFile.delete()
        }
    }

    @Test
    fun pairingScreenCameraPermanentDenialShowsSettingsButtonAndRecoversOnResume() {
        val app = composeRule.activity.application
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        Shadows.shadowOf(app).denyPermissions(Manifest.permission.CAMERA)
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.CAMERA, false)

        var cameraAttempts = 0
        val registryOwner =
            fakeRegistryOwner(
                onSinglePermission = { perm ->
                    cameraAttempts += 1
                    if (cameraAttempts == 1) {
                        pm.setShouldShowRequestPermissionRationale(perm, true)
                    } else {
                        pm.setShouldShowRequestPermissionRationale(perm, false)
                    }
                    false
                },
            )

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val liveState = repo.state.value.copy(demoMode = false)

        composeRule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides registryOwner) {
                CompanionTheme {
                    PairingScreen(
                        uiState = liveState,
                        onBackToSettings = {},
                        onPairedSuccess = {},
                        onEvent = {},
                    )
                }
            }
        }

        // First denial: retryable warning, no settings recovery button yet.
        composeRule.onNodeWithTag("btn-scan-qr").performClick()
        composeRule.onNodeWithText("Permissão de câmera negada", substring = true).assertIsDisplayed()
        composeRule.onNodeWithTag("btn-camera-open-settings").assertDoesNotExist()

        // Manual entry remains usable while camera is denied.
        composeRule.onNodeWithTag("input-pair-code").performTextInput("MANUAL-123")
        composeRule.onNodeWithText("MANUAL-123").assertIsDisplayed()

        // Second denial: permanently denied, shows explanation + "Abrir ajustes" button.
        composeRule.onNodeWithTag("btn-scan-qr").performClick()
        composeRule
            .onNodeWithText("O Android bloqueou novos pedidos de câmera", substring = true)
            .assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-camera-open-settings")
            .assertIsDisplayed()
            .assertHeightIsAtLeast(48.dp)
            .performClick()

        val startedIntent = Shadows.shadowOf(composeRule.activity).nextStartedActivity
        assertNotNull("Expected settings intent on permanent camera denial", startedIntent)
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, startedIntent.action)
        assertEquals("package:${composeRule.activity.packageName}", startedIntent.dataString)

        // Simulate user granting CAMERA in system settings and returning to app (ON_RESUME).
        Shadows.shadowOf(app).grantPermissions(Manifest.permission.CAMERA)
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        composeRule.waitForIdle()

        // Warning clears and QR scanner opens immediately.
        composeRule.onNodeWithTag("qr-scanner-overlay").assertIsDisplayed()
    }

    @Test
    fun bluetoothPairingScreenPermanentDenialShowsSettingsButtonAndResumesScanOnGrant() {
        val app = composeRule.activity.application
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        Shadows.shadowOf(app).denyPermissions(
            Manifest.permission.BLUETOOTH_SCAN,
            Manifest.permission.BLUETOOTH_CONNECT,
        )
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_SCAN, false)
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_CONNECT, false)

        var btAttempts = 0
        val registryOwner =
            fakeRegistryOwner(
                onMultiplePermissions = { perms ->
                    btAttempts += 1
                    if (btAttempts == 1) {
                        perms.forEach { pm.setShouldShowRequestPermissionRationale(it, true) }
                    } else {
                        perms.forEach { pm.setShouldShowRequestPermissionRationale(it, false) }
                    }
                    mapOf(
                        Manifest.permission.BLUETOOTH_SCAN to (btAttempts >= 2),
                        Manifest.permission.BLUETOOTH_CONNECT to false,
                    )
                },
            )

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val liveState = repo.state.value.copy(demoMode = false)
        val events = mutableListOf<CompanionEvent>()

        composeRule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides registryOwner) {
                CompanionTheme {
                    BluetoothPairingScreen(
                        uiState = liveState,
                        onBackToSettings = {},
                        onPairedSuccess = {},
                        onEvent = { events.add(it) },
                    )
                }
            }
        }

        // First denial: retryable message with Tailscale fallback, no settings button.
        composeRule.onNodeWithTag("btn-scan-bluetooth").performClick()
        composeRule.onNodeWithText("Tailscale continua funcionando", substring = true).assertIsDisplayed()
        composeRule.onNodeWithTag("btn-bluetooth-open-settings").assertDoesNotExist()

        // Second denial: permanently denied, keeps Tailscale fallback and shows "Abrir ajustes".
        composeRule.onNodeWithTag("btn-scan-bluetooth").performClick()
        composeRule
            .onNodeWithText("O Android bloqueou novos pedidos de dispositivos próximos", substring = true)
            .assertIsDisplayed()
        composeRule.onNodeWithText("Tailscale continua funcionando", substring = true).assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-bluetooth-open-settings")
            .assertIsDisplayed()
            .assertHeightIsAtLeast(48.dp)
            .performClick()

        val startedIntent = Shadows.shadowOf(composeRule.activity).nextStartedActivity
        assertNotNull("Expected settings intent on permanent Bluetooth denial", startedIntent)
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, startedIntent.action)
        assertEquals("package:${composeRule.activity.packageName}", startedIntent.dataString)

        // Simulate granting both Nearby Devices permissions and returning to the screen.
        Shadows.shadowOf(app).grantPermissions(
            Manifest.permission.BLUETOOTH_SCAN,
            Manifest.permission.BLUETOOTH_CONNECT,
        )
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        composeRule.waitForIdle()

        assertTrue(
            "Expected ScanBluetoothHosts event after returning with Bluetooth permissions granted",
            events.contains(CompanionEvent.ScanBluetoothHosts),
        )
        composeRule.onNodeWithTag("btn-bluetooth-open-settings").assertDoesNotExist()
    }

    @Test
    fun alertsScreenLiveModePermanentDenialOpensNotificationSettingsInOneTap() {
        registerNotificationSettingsActivity()
        val app = composeRule.activity.application
        val pm = Shadows.shadowOf(composeRule.activity.packageManager)
        Shadows.shadowOf(app).denyPermissions(Manifest.permission.POST_NOTIFICATIONS)
        pm.setShouldShowRequestPermissionRationale(Manifest.permission.POST_NOTIFICATIONS, false)

        var notifAttempts = 0
        val registryOwner =
            fakeRegistryOwner(
                onSinglePermission = { perm ->
                    notifAttempts += 1
                    if (notifAttempts == 1) {
                        pm.setShouldShowRequestPermissionRationale(perm, true)
                    } else {
                        pm.setShouldShowRequestPermissionRationale(perm, false)
                    }
                    false
                },
            )

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val liveDeniedState =
            repo.state.value.copy(
                demoMode = false,
                alertPrefs =
                    repo.state.value.alertPrefs
                        .copy(notificationsPermissionGranted = false),
            )
        val events = mutableListOf<CompanionEvent>()

        composeRule.setContent {
            CompositionLocalProvider(LocalActivityResultRegistryOwner provides registryOwner) {
                CompanionTheme {
                    AlertsScreen(
                        uiState = liveDeniedState,
                        onBackToCotas = {},
                        onOpenAccount = {},
                        onEvent = { events.add(it) },
                    )
                }
            }
        }

        composeRule.onNodeWithTag("card-alert-permission").assertIsDisplayed()
        composeRule.onNodeWithText("Notificações bloqueadas").assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertIsDisplayed()
            .assertHeightIsAtLeast(48.dp)
            .assertTextEquals("Permitir notificações")

        // First denial: retryable, button stays "Permitir notificações".
        composeRule.onNodeWithTag("btn-alert-permission-action").performClick()
        composeRule.onNodeWithTag("btn-alert-permission-action").assertTextEquals("Permitir notificações")

        // Second denial: permanently denied, button switches to "Abrir ajustes".
        composeRule.onNodeWithTag("btn-alert-permission-action").performClick()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertTextEquals("Abrir ajustes")
            .performClick()

        val startedIntent = Shadows.shadowOf(composeRule.activity).nextStartedActivity
        assertNotNull("Expected notification settings intent", startedIntent)
        assertEquals(Settings.ACTION_APP_NOTIFICATION_SETTINGS, startedIntent.action)
        assertEquals(composeRule.activity.packageName, startedIntent.getStringExtra(Settings.EXTRA_APP_PACKAGE))

        // Resuming dispatches RefreshOnForeground so OS permission changes apply immediately.
        events.clear()
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.STARTED)
        composeRule.activityRule.scenario.moveToState(Lifecycle.State.RESUMED)
        composeRule.waitForIdle()
        assertTrue(
            "Expected RefreshOnForeground on resume in live mode",
            events.contains(CompanionEvent.RefreshOnForeground),
        )
    }

    @Test
    fun alertsScreenLiveModeGrantedOpensNotificationSettingsWithoutMutatingState() {
        registerNotificationSettingsActivity()
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val liveGrantedState =
            repo.state.value.copy(
                demoMode = false,
                alertPrefs =
                    repo.state.value.alertPrefs
                        .copy(notificationsPermissionGranted = true),
            )
        val events = mutableListOf<CompanionEvent>()

        composeRule.setContent {
            CompanionTheme {
                AlertsScreen(
                    uiState = liveGrantedState,
                    onBackToCotas = {},
                    onOpenAccount = {},
                    onEvent = { events.add(it) },
                )
            }
        }

        composeRule.onNodeWithText("Notificações permitidas").assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertTextEquals("Abrir ajustes")
            .performClick()

        val startedIntent = Shadows.shadowOf(composeRule.activity).nextStartedActivity
        assertNotNull("Expected notification settings intent when granted in live mode", startedIntent)
        assertEquals(Settings.ACTION_APP_NOTIFICATION_SETTINGS, startedIntent.action)
        assertFalse(
            "Live mode must not dispatch SetNotificationPermission(false)",
            events.contains(CompanionEvent.SetNotificationPermission(false)),
        )
    }

    @Test
    fun alertsScreenDemoModeTogglesSimulatedPermissionWithoutLaunchingSystemIntents() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                AlertsScreen(
                    uiState = state,
                    onBackToCotas = {},
                    onOpenAccount = {},
                    onEvent = vm::onEvent,
                )
            }
        }

        assertTrue(vm.uiState.value.demoMode)
        assertTrue(vm.uiState.value.alertPrefs.notificationsPermissionGranted)
        composeRule.onNodeWithText("Notificações permitidas (simulado)").assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertTextEquals("Simular bloqueio")
            .performClick()

        assertFalse(vm.uiState.value.alertPrefs.notificationsPermissionGranted)
        composeRule.onNodeWithText("Notificações bloqueadas (simulado)").assertIsDisplayed()
        composeRule
            .onNodeWithTag("btn-alert-permission-action")
            .assertTextEquals("Simular permissão")
            .performClick()

        assertTrue(vm.uiState.value.alertPrefs.notificationsPermissionGranted)
        assertNull(
            "Demo mode must not launch Android system settings intents",
            Shadows.shadowOf(composeRule.activity).nextStartedActivity,
        )
    }
}
