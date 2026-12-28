package com.openusage.companion.ui.settings

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupedCard

@Composable
internal fun PairingScreenScaffold(
    screenTestTag: String,
    parentLabel: String,
    onBack: () -> Unit,
    title: String,
    subtitle: String,
    formItemKey: String,
    steps: List<String>,
    modifier: Modifier = Modifier,
    footerNote: String? = null,
    formContent: @Composable ColumnScope.() -> Unit,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()

    LazyColumn(
        modifier =
            modifier
                .fillMaxSize()
                .background(CompanionTokens.Background)
                .testTag(screenTestTag),
        contentPadding =
            PaddingValues(
                start = CompanionTokens.ScreenHorizontalPadding,
                end = CompanionTokens.ScreenHorizontalPadding,
                top = safePadding.calculateTopPadding() + 4.dp,
                bottom = safePadding.calculateBottomPadding() + 28.dp,
            ),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(key = "header") {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TopBackAction(parentLabel = parentLabel, onBack = onBack)
                Text(
                    text = title,
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = subtitle,
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = formItemKey) {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                    content = formContent,
                )
            }
        }

        item(key = "steps") {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                steps.forEach { step ->
                    Text(
                        text = step,
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                }
                if (footerNote != null) {
                    Text(
                        text = footerNote,
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                        modifier = Modifier.padding(top = 6.dp),
                    )
                }
            }
        }
    }
}

@Composable
internal fun PairingLiveWarningText(
    text: String,
    modifier: Modifier = Modifier,
) {
    Text(
        text = text,
        style = MaterialTheme.typography.bodySmall,
        color = CompanionTokens.WarningAccent,
        modifier = modifier.semantics { liveRegion = LiveRegionMode.Polite },
    )
}

@Composable
internal fun PairingOpenSettingsButton(
    onClick: () -> Unit,
    testTag: String,
    modifier: Modifier = Modifier,
) {
    OutlinedButton(
        onClick = onClick,
        border = BorderStroke(1.dp, CompanionTokens.WarningAccent),
        colors =
            ButtonDefaults.outlinedButtonColors(
                contentColor = CompanionTokens.WarningAccent,
            ),
        modifier =
            modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                .testTag(testTag),
    ) {
        Text(
            text = "Abrir ajustes",
            style = MaterialTheme.typography.bodyLarge,
        )
    }
}

@Composable
internal fun PairingPrerequisiteHint(
    text: String,
    testTag: String,
    modifier: Modifier = Modifier,
) {
    Text(
        text = text,
        style = MaterialTheme.typography.bodySmall,
        color = CompanionTokens.TextSecondary,
        modifier =
            modifier
                .fillMaxWidth()
                .testTag(testTag),
    )
}

@Composable
internal fun PairingBusyButtonContent(
    isBusy: Boolean,
    busyLabel: String,
    idleLabel: String,
    spinnerTestTag: String,
) {
    if (isBusy) {
        Row(
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            CircularProgressIndicator(
                modifier =
                    Modifier
                        .size(16.dp)
                        .testTag(spinnerTestTag),
                strokeWidth = 2.dp,
                color = LocalContentColor.current,
            )
            Text(
                text = busyLabel,
                style = MaterialTheme.typography.bodyLarge,
            )
        }
    } else {
        Text(
            text = idleLabel,
            style = MaterialTheme.typography.bodyLarge,
        )
    }
}

@Composable
internal fun PairingSubmitButton(
    onClick: () -> Unit,
    enabled: Boolean,
    isBusy: Boolean,
    busyLabel: String,
    idleLabel: String,
    buttonTestTag: String,
    spinnerTestTag: String,
    modifier: Modifier = Modifier,
) {
    Button(
        onClick = onClick,
        enabled = enabled,
        colors =
            ButtonDefaults.buttonColors(
                containerColor = CompanionTokens.ActionAccent,
                contentColor = CompanionTokens.Background,
            ),
        modifier =
            modifier
                .fillMaxWidth()
                .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                .testTag(buttonTestTag),
    ) {
        PairingBusyButtonContent(
            isBusy = isBusy,
            busyLabel = busyLabel,
            idleLabel = idleLabel,
            spinnerTestTag = spinnerTestTag,
        )
    }
}
