package com.openusage.companion.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import com.openusage.ui.CompanionTypography
import com.openusage.ui.companionDarkColorScheme

private val CompanionColorScheme = companionDarkColorScheme()

@Composable
fun CompanionTheme(content: @Composable () -> Unit) {
    MaterialTheme(
        colorScheme = CompanionColorScheme,
        typography = CompanionTypography,
        content = content,
    )
}
