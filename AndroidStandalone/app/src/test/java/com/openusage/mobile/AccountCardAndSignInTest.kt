package com.openusage.mobile

import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.getBoundsInRoot
import androidx.compose.ui.test.getUnclippedBoundsInRoot
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.UsageSnapshot
import com.openusage.mobile.ui.AccountCard
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.SignInDialog
import com.openusage.mobile.ui.SignInState
import com.openusage.ui.GroupedCard
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import org.robolectric.shadows.ShadowWindowManagerImpl

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class AccountCardAndSignInTest {

    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun accountCardOptionsMenuAnchorsNearTrailingOverflowButton() {
        val now = 1_765_550_000_000L
        val account = Account(
            id = "codex-1",
            provider = Provider.CODEX,
            label = "usuario@exemplo.com",
            credential = Credential("demo"),
            lastSnapshot = UsageSnapshot(
                plan = "Plus",
                metrics = listOf(Metric("Session", 34.0, resetsAtMillis = now + 3_600_000L)),
            ),
            lastUpdatedMillis = now,
        )

        compose.setContent {
            MobileTheme {
                GroupedCard(modifier = Modifier.fillMaxWidth()) {
                    AccountCard(
                        account = account,
                        now = now,
                        onRefresh = {},
                        onRemove = {},
                    )
                }
            }
        }

        val cardBounds = compose.onRoot().getUnclippedBoundsInRoot()
        val overflowButton = compose.onNodeWithContentDescription("Opções da conta")
        val buttonBounds = overflowButton.getUnclippedBoundsInRoot()

        assertTrue(
            "Expected overflow button near trailing edge of card",
            buttonBounds.left > cardBounds.right / 2,
        )

        overflowButton.performClick()
        compose.waitForIdle()

        compose.onNodeWithText("Atualizar").assertIsDisplayed()

        val windowManagerShadow = Shadows.shadowOf(compose.activity.windowManager) as ShadowWindowManagerImpl
        val popupParams = windowManagerShadow.views
            .mapNotNull { it.layoutParams as? WindowManager.LayoutParams }
            .lastOrNull { it.type == WindowManager.LayoutParams.TYPE_APPLICATION_SUB_PANEL }
        assertTrue("Expected DropdownMenu popup window to be attached", popupParams != null)

        val cardWidthPx = with(compose.density) { cardBounds.right.toPx() }
        val popupX = popupParams!!.x
        assertTrue(
            "Expected DropdownMenu popup to anchor near trailing button rather than card left edge (popupX=$popupX, cardWidthPx=$cardWidthPx)",
            popupX > cardWidthPx * 0.25f,
        )
    }

    @Config(qualifiers = "w320dp-h480dp-xxhdpi")
    @Test
    fun codexSignInDialogKeepsBrowserFallbackVisibleAtLargeFontScaleAndCompactHeight() {
        var usedBrowser = false

        compose.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(LocalDensity provides Density(baseDensity.density, fontScale = 2.0f)) {
                MobileTheme {
                    SignInDialog(
                        state = SignInState.Device(
                            provider = Provider.CODEX,
                            userCode = "ABCD-EFGH",
                            url = "https://auth.openai.com/codex/device/very-long-verification-path",
                        ),
                        onPaste = {},
                        onUseDeviceCode = {},
                        onRetry = {},
                        onCancel = {},
                        openUrl = {},
                        onUseBrowser = { usedBrowser = true },
                    )
                }
            }
        }

        compose.waitForIdle()

        val fallbackButton = compose.onNodeWithText("Entrar pelo navegador sem código")
        fallbackButton.assertIsDisplayed()
        val fallbackBounds = fallbackButton.getBoundsInRoot()
        assertTrue("Expected fallback button height > 0dp", fallbackBounds.bottom - fallbackBounds.top > 0.dp)
        fallbackButton.performClick()
        assertTrue("Expected Codex browser fallback button to remain clickable", usedBrowser)
    }
}
