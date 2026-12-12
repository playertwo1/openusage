package com.openusage.mobile

import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.height
import androidx.compose.material3.Card
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.unit.dp
import com.github.takahirom.roborazzi.ExperimentalRoborazziApi
import com.github.takahirom.roborazzi.captureRoboImage
import com.github.takahirom.roborazzi.captureScreenRoboImage
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Credential
import com.openusage.mobile.core.Metric
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.UsageSnapshot
import com.openusage.mobile.ui.AccountCard
import com.openusage.mobile.ui.MobileTheme
import com.openusage.mobile.ui.SignInContent
import com.openusage.mobile.ui.SignInDialog
import com.openusage.mobile.ui.SignInState
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** Renders the main screens with demonstration data into app/screenshots/ (uploaded by CI). */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
// A plain Application: the real one starts WorkManager and the Keystore, which these renders never use.
@Config(sdk = [34], qualifiers = "w412dp-h915dp-xxhdpi", application = android.app.Application::class)
class ScreenshotsTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    private val now = 1_765_550_000_000L
    private val hour = 3_600_000L

    private val accounts = listOf(
        Account(
            "1", Provider.CODEX, "voce@exemplo.com", Credential("demo"),
            UsageSnapshot("Plus", listOf(
                Metric("Session", 34.0, resetsAtMillis = now + 3 * hour + 12 * 60_000),
                Metric("Weekly", 71.0, resetsAtMillis = now + 4 * 24 * hour),
                Metric("Extra Usage", 120.0, unit = "credits"),
            )),
            lastUpdatedMillis = now - 2 * 60_000,
        ),
        Account(
            "2", Provider.CLAUDE, "voce@exemplo.com", Credential("demo"),
            UsageSnapshot("Max 5x", listOf(
                Metric("Session", 92.0, resetsAtMillis = now + 47 * 60_000),
                Metric("Weekly", 48.0, resetsAtMillis = now + 2 * 24 * hour),
                Metric("Extra Usage", 12.5, 50.0, "usd"),
            )),
            lastUpdatedMillis = now - 60_000,
        ),
        Account(
            "3", Provider.ANTIGRAVITY, "voce@gmail.com", Credential("demo"),
            UsageSnapshot("Google AI Pro", listOf(
                Metric("Gemini 5h", 15.0, resetsAtMillis = now + 2 * hour),
                Metric("Gemini", 40.0, resetsAtMillis = now + 5 * 24 * hour),
            )),
            lastUpdatedMillis = now,
            lastError = "O provedor está limitando as consultas. Tente mais tarde.",
        ),
    )

    @Test
    fun accountList() {
        compose.setContent {
            MobileTheme {
                Column(
                    Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Text("OpenUsage", style = MaterialTheme.typography.headlineSmall)
                    accounts.forEach { AccountCard(it, now, onRefresh = {}, onRemove = {}) }
                }
            }
        }
        compose.onRoot().captureRoboImage("screenshots/01-contas.png")
    }

    @OptIn(ExperimentalRoborazziApi::class)
    @Test
    fun deviceCodeSignIn() {
        compose.setContent {
            MobileTheme {
                SignInDialog(
                    state = SignInState.Device(Provider.GROK, "ABCD-EFGH", "https://accounts.x.ai/device"),
                    onPaste = {}, onUseDeviceCode = {}, onRetry = {}, onCancel = {}, openUrl = {},
                )
            }
        }
        captureScreenRoboImage("screenshots/02-login-codigo.png")
    }

    /**
     * Rendered as the dialog's body on a card: Robolectric never goes idle with a text field inside a dialog
     * window, so this one can't use captureScreenRoboImage like the device-code dialog.
     */
    @Test
    fun browserSignIn() {
        compose.setContent {
            MobileTheme {
                Column(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).padding(24.dp)) {
                    Card {
                        Column(Modifier.padding(24.dp)) {
                            Text("Entrar em ChatGPT", style = MaterialTheme.typography.headlineSmall)
                            Spacer(Modifier.height(16.dp))
                            SignInContent(
                                state = SignInState.Browser(Provider.CODEX, "https://auth.openai.com/oauth/authorize", canUseDeviceCode = true),
                                onPaste = {}, onUseDeviceCode = {}, open = {},
                            )
                        }
                    }
                }
            }
        }
        compose.onRoot().captureRoboImage("screenshots/03-login-navegador.png")
    }
}
