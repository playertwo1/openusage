package com.openusage.mobile.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import com.openusage.ui.CompanionTokens
import com.openusage.ui.CompanionTypography
import com.openusage.ui.companionDarkColorScheme

private val CompanionColorScheme =
    companionDarkColorScheme().copy(
        surfaceContainerHigh = CompanionTokens.SurfaceGrouped,
        surfaceContainer = CompanionTokens.SurfaceGrouped,
        surfaceContainerHighest = CompanionTokens.Divider,
    )

@Composable
fun MobileTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = CompanionColorScheme,
        typography = CompanionTypography,
        content = content,
    )
}
