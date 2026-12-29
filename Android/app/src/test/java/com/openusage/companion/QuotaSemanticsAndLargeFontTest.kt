package com.openusage.companion

import androidx.activity.ComponentActivity
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.companion.data.SimulatedCompanionRepository
import com.openusage.companion.ui.CompanionApp
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.theme.CompanionTheme
import com.openusage.ui.QuotaFilledDotsFractionKey
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], qualifiers = "w320dp-h640dp-port")
class QuotaSemanticsAndLargeFontTest {
    @get:Rule
    val composeRule = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun missingQuotaIsDistinctFromZeroPercentAndNeverAnnouncesTenDots() {
        val zeroVsMissingJson =
            """
            {
              "schemaVersion": 1,
              "generatedAt": "2026-12-01T12:41:00Z",
              "accounts": [
                {
                  "accountId": "acc-zero",
                  "provider": "codex",
                  "label": "Conta Zero",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": 0,
                      "observedAt": "2026-12-01T12:40:00Z",
                      "resetsAt": null,
                      "windowId": "w-zero",
                      "status": "current"
                    }
                  ]
                },
                {
                  "accountId": "acc-missing",
                  "provider": "claude",
                  "label": "Conta Sem Dado",
                  "limits": [
                    {
                      "metricId": "5h",
                      "kind": "session",
                      "label": "Janela de 5 h",
                      "usedPercent": null,
                      "observedAt": null,
                      "resetsAt": null,
                      "windowId": null,
                      "status": "unavailable"
                    }
                  ]
                }
              ]
            }
            """.trimIndent()

        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        repo.applySnapshotJson(
            rawJson = zeroVsMissingJson,
            now = Instant.parse("2026-12-01T12:41:00Z"),
            connectionOnline = true,
            allowReplaceOlder = true,
        )
        val vm = CompanionViewModel(repo)

        composeRule.setContent {
            CompanionTheme {
                val state by vm.uiState.collectAsStateWithLifecycle()
                CompanionApp(uiState = state, onEvent = vm::onEvent)
            }
        }

        // Zero-usage row renders "0%" + "usado", whereas missing-data row renders "Indisponível".
        composeRule
            .onNodeWithTag("account-row-acc-zero")
            .performScrollTo()
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(QuotaFilledDotsFractionKey, 0f))
        composeRule.onNodeWithText("0%").assertIsDisplayed()
        composeRule.onNodeWithText("usado").assertIsDisplayed()

        composeRule
            .onNodeWithTag("account-row-acc-missing")
            .performScrollTo()
            .assertIsDisplayed()
            .assert(SemanticsMatcher.expectValue(QuotaFilledDotsFractionKey, 0f))
        composeRule.onNodeWithText("Indisponível").assertIsDisplayed()

        // Dots must never expose individual contentDescriptions to TalkBack.
        assertEquals(
            0,
            composeRule.onAllNodesWithContentDescription("ponto", substring = true).fetchSemanticsNodes().size,
        )

        // Check detail screen for unknown reset ("Renovação não informada") on 0% quota.
        composeRule.onNodeWithTag("account-row-acc-zero").performClick()
        composeRule.onNodeWithTag("screen-detail-acc-zero").assertIsDisplayed()
        composeRule.onNodeWithText("0%").assertIsDisplayed()
        composeRule.onNodeWithText("Renovação não informada").assertIsDisplayed()

        composeRule.onNodeWithTag("back-button").performClick()
        composeRule.onNodeWithTag("account-row-acc-missing").performScrollTo().performClick()
        composeRule.onNodeWithTag("screen-detail-acc-missing").assertIsDisplayed()
        composeRule.onNodeWithText("Indisponível").assertIsDisplayed()
        composeRule.onNodeWithText("Sem leitura disponível do provedor").assertIsDisplayed()
        composeRule.onNodeWithText("0%").assertDoesNotExist()
    }

    @Test
    fun largeFont1_3xAnd2_0xAt320dpKeepsVitalTextReadableAndTouchTargetsAtLeast48dp() {
        val repo = SimulatedCompanionRepository.fromContext(composeRule.activity)
        val vm = CompanionViewModel(repo)
        var currentFontScale by mutableFloatStateOf(1.3f)

        composeRule.setContent {
            val baseDensity = LocalDensity.current
            CompositionLocalProvider(
                LocalDensity provides
                    Density(
                        density = baseDensity.density,
                        fontScale = currentFontScale,
                    ),
            ) {
                CompanionTheme {
                    val state by vm.uiState.collectAsStateWithLifecycle()
                    CompanionApp(uiState = state, onEvent = vm::onEvent)
                }
            }
        }

        for (scale in listOf(1.3f, 2.0f)) {
            composeRule.runOnUiThread { currentFontScale = scale }
            composeRule.waitForIdle()

            val rootBounds = composeRule.onNodeWithTag("screen-cotas").fetchSemanticsNode().boundsInRoot
            val minTargetPx = with(composeRule.density) { 48.dp.toPx() } - 0.5f

            val codexRow =
                composeRule
                    .onNodeWithTag("screen-cotas")
                    .performScrollToNode(hasTestTag("account-row-test-co-1"))
                    .let { composeRule.onNodeWithTag("account-row-test-co-1") }
                    .assertIsDisplayed()
                    .fetchSemanticsNode()
            assertTrue("Row height >= 48dp at ${scale}x", codexRow.boundsInRoot.height >= minTargetPx)
            assertTrue("Row fits within 320dp width at ${scale}x", codexRow.boundsInRoot.right <= rootBounds.right + 1f)

            composeRule.onNodeWithText("68%").assertIsDisplayed()

            composeRule
                .onNodeWithTag("screen-cotas")
                .performScrollToNode(hasTestTag("account-row-test-anti-2"))
            composeRule
                .onNodeWithTag("account-row-test-anti-2")
                .assertIsDisplayed()
                .performClick()

            composeRule.onNodeWithTag("screen-detail-test-anti-2").assertIsDisplayed()
            composeRule
                .onNodeWithTag("screen-detail-test-anti-2")
                .performScrollToNode(hasText("Gemini Pro"))
            composeRule.onNodeWithText("Gemini Pro").assertIsDisplayed()
            composeRule.onNodeWithText("63%").assertIsDisplayed()
            composeRule
                .onNodeWithTag("screen-detail-test-anti-2")
                .performScrollToNode(hasText("Claude no Antigravity"))
            composeRule.onNodeWithText("Claude no Antigravity").assertIsDisplayed()
            composeRule.onNodeWithText("77%").assertIsDisplayed()

            // Return to Cotas before next fontScale iteration.
            composeRule
                .onNodeWithTag("screen-detail-test-anti-2")
                .performScrollToNode(hasTestTag("back-button"))
            composeRule.onNodeWithTag("back-button").performClick()
            composeRule.onNodeWithTag("screen-cotas").assertIsDisplayed()
        }
    }
}
