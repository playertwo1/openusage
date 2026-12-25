package com.openusage.mobile

import android.Manifest
import android.app.Application
import android.app.NotificationManager
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.unit.Density
import com.openusage.mobile.data.NotificationSettingsStore
import com.openusage.mobile.data.QuotaNotifier
import com.openusage.mobile.data.TestNotificationResult
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.NotificationPermissionCard
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = Application::class)
class NotificationFeedbackTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun quotaNotifierReturnsTypedResultsAndPreservesPostTestBoolean() {
        val app = compose.activity.application
        val shadowApp = Shadows.shadowOf(app)
        val settings = NotificationSettingsStore(app)

        // Allowed and posted successfully -> Sent / true
        shadowApp.grantPermissions(Manifest.permission.POST_NOTIFICATIONS)
        val notificationManager = app.getSystemService(NotificationManager::class.java)
        Shadows.shadowOf(notificationManager).setNotificationsEnabled(true)

        var dispatched = false
        val okNotifier = QuotaNotifier(app, settings) { _, _ -> dispatched = true }
        assertEquals(TestNotificationResult.Sent, okNotifier.postTestResult())
        assertTrue(dispatched)
        assertTrue(okNotifier.postTest())

        // SecurityException thrown while posting -> SecurityFailure / false
        val failingNotifier =
            QuotaNotifier(app, settings) { _, _ ->
                throw SecurityException("Permission revoked")
            }
        assertEquals(TestNotificationResult.SecurityFailure, failingNotifier.postTestResult())
        assertFalse(failingNotifier.postTest())

        // Permission revoked / system disallows -> Blocked / false
        shadowApp.denyPermissions(Manifest.permission.POST_NOTIFICATIONS)
        assertEquals(TestNotificationResult.Blocked, okNotifier.postTestResult())
        assertFalse(okNotifier.postTest())
    }

    @Test
    fun permissionCardShowsPoliteInlineFeedbackOnSent() {
        var testResult by mutableStateOf<TestNotificationResult?>(null)

        compose.setContent {
            MobileTheme {
                NotificationPermissionCard(
                    allowed = true,
                    testResult = testResult,
                    onSendTest = { testResult = TestNotificationResult.Sent },
                    onRequestPermission = {},
                    onOpenSystemSettings = {},
                )
            }
        }

        compose.onNodeWithText("Enviar Notificação de Teste").assertIsDisplayed().performClick()
        compose
            .onNodeWithText("Notificação de teste enviada", substring = true)
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))
        compose.onNodeWithText("Não Perturbe", substring = true).assertIsDisplayed()
        compose.onAllNodesWithText("Abrir configurações de notificação").assertCountEquals(0)
    }

    @Test
    fun permissionCardShowsFailureFeedbackAndSettingsActionWhenPostingFails() {
        var testResult by mutableStateOf<TestNotificationResult?>(null)
        var openedSettings = 0

        compose.setContent {
            MobileTheme {
                NotificationPermissionCard(
                    allowed = true,
                    testResult = testResult,
                    onSendTest = { testResult = TestNotificationResult.Blocked },
                    onRequestPermission = {},
                    onOpenSystemSettings = { openedSettings += 1 },
                )
            }
        }

        compose.onNodeWithText("Enviar Notificação de Teste").performClick()
        compose
            .onNodeWithText("O Android bloqueou o envio da notificação de teste", substring = true)
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))
        compose.onNodeWithText("Abrir configurações de notificação").assertIsDisplayed().performClick()
        assertEquals(1, openedSettings)

        testResult = TestNotificationResult.SecurityFailure
        compose.waitForIdle()
        compose
            .onNodeWithText("o Android negou a permissão", substring = true)
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))
        compose.onNodeWithText("Abrir configurações de notificação").assertIsDisplayed().performClick()
        assertEquals(2, openedSettings)
    }

    @Config(qualifiers = "w320dp-h480dp-xxhdpi")
    @Test
    fun permissionCardInlineFeedbackRemainsAccessibleAtLargeFontScale() {
        var openedSettings = 0
        compose.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(baseDensity.density, fontScale = 2.0f)) {
                MobileTheme {
                    Column(Modifier.verticalScroll(rememberScrollState())) {
                        NotificationPermissionCard(
                            allowed = true,
                            testResult = TestNotificationResult.SecurityFailure,
                            onSendTest = {},
                            onRequestPermission = {},
                            onOpenSystemSettings = { openedSettings += 1 },
                        )
                    }
                }
            }
        }

        compose
            .onNodeWithText("o Android negou a permissão", substring = true)
            .performScrollTo()
            .assertIsDisplayed()
        compose
            .onNodeWithText("Abrir configurações de notificação")
            .performScrollTo()
            .assertIsDisplayed()
            .performClick()
        assertEquals(1, openedSettings)
    }
}
