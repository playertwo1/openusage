package com.openusage.mobile.ui

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.graphics.Color
import com.openusage.mobile.core.Provider
import com.openusage.mobile.data.MobileThemeMode
import com.openusage.ui.CompanionTypography

@Immutable
data class MobilePalette(
    val isLight: Boolean,
    val background: Color,
    val card: Color,
    val cardRaised: Color,
    val border: Color,
    val divider: Color,
    val track: Color,
    val textPrimary: Color,
    val textSecondary: Color,
    val accent: Color,
    val onAccent: Color,
    val success: Color,
    val warning: Color,
    val danger: Color,
    val codex: Color,
    val claude: Color,
    val antigravity: Color,
    val grok: Color,
) {
    fun providerAccent(provider: Provider): Color =
        when (provider) {
            Provider.CODEX -> codex
            Provider.CLAUDE -> claude
            Provider.ANTIGRAVITY -> antigravity
            Provider.GROK -> grok
        }
}

private val OledPalette =
    MobilePalette(
        isLight = false,
        background = Color(0xFF000000),
        card = Color(0xFF141518),
        cardRaised = Color(0xFF1D1F24),
        border = Color(0x18FFFFFF),
        divider = Color(0x16FFFFFF),
        track = Color(0xFF2C2E35),
        textPrimary = Color(0xFFF5F6FA),
        textSecondary = Color(0xFF9CA1AE),
        accent = Color(0xFF68B2FF),
        onAccent = Color(0xFF08111F),
        success = Color(0xFF4ADE80),
        warning = Color(0xFFFBBF24),
        danger = Color(0xFFF87171),
        codex = Color(0xFF68B2FF),
        claude = Color(0xFFFF9A76),
        antigravity = Color(0xFFB998FF),
        grok = Color(0xFF2DD4BF),
    )

private val GraphitePalette =
    MobilePalette(
        isLight = false,
        background = Color(0xFF0E1015),
        card = Color(0xFF171A21),
        cardRaised = Color(0xFF20242E),
        border = Color(0x17FFFFFF),
        divider = Color(0x15FFFFFF),
        track = Color(0xFF2B303C),
        textPrimary = Color(0xFFF3F5F9),
        textSecondary = Color(0xFF949CAE),
        accent = Color(0xFF6EB5FF),
        onAccent = Color(0xFF08111F),
        success = Color(0xFF4ADE80),
        warning = Color(0xFFFBBF24),
        danger = Color(0xFFF87171),
        codex = Color(0xFF6EB5FF),
        claude = Color(0xFFFF9A76),
        antigravity = Color(0xFFB998FF),
        grok = Color(0xFF2DD4BF),
    )

private val LightPalette =
    MobilePalette(
        isLight = true,
        background = Color(0xFFF4F6FA),
        card = Color(0xFFFFFFFF),
        cardRaised = Color(0xFFEEF2F8),
        border = Color(0x160F172A),
        divider = Color(0x140F172A),
        track = Color(0xFFE2E7F0),
        textPrimary = Color(0xFF111827),
        textSecondary = Color(0xFF64748B),
        accent = Color(0xFF2563EB),
        onAccent = Color(0xFFFFFFFF),
        success = Color(0xFF16A34A),
        warning = Color(0xFFD97706),
        danger = Color(0xFFDC2626),
        codex = Color(0xFF2563EB),
        claude = Color(0xFFEA580C),
        antigravity = Color(0xFF7C3AED),
        grok = Color(0xFF0D9488),
    )

val LocalMobilePalette = staticCompositionLocalOf { OledPalette }

fun paletteFor(mode: MobileThemeMode): MobilePalette =
    when (mode) {
        MobileThemeMode.OLED -> OledPalette
        MobileThemeMode.GRAPHITE -> GraphitePalette
        MobileThemeMode.LIGHT -> LightPalette
    }

@Composable
fun MobileTheme(
    mode: MobileThemeMode = MobileThemeMode.OLED,
    content: @Composable () -> Unit,
) {
    val palette = paletteFor(mode)
    val colorScheme =
        if (palette.isLight) {
            lightColorScheme(
                primary = palette.accent,
                onPrimary = palette.onAccent,
                background = palette.background,
                onBackground = palette.textPrimary,
                surface = palette.card,
                onSurface = palette.textPrimary,
                surfaceVariant = palette.cardRaised,
                onSurfaceVariant = palette.textSecondary,
                surfaceContainer = palette.card,
                surfaceContainerHigh = palette.card,
                surfaceContainerHighest = palette.cardRaised,
                outline = palette.border,
                error = palette.danger,
            )
        } else {
            darkColorScheme(
                primary = palette.accent,
                onPrimary = palette.onAccent,
                background = palette.background,
                onBackground = palette.textPrimary,
                surface = palette.card,
                onSurface = palette.textPrimary,
                surfaceVariant = palette.cardRaised,
                onSurfaceVariant = palette.textSecondary,
                surfaceContainer = palette.card,
                surfaceContainerHigh = palette.card,
                surfaceContainerHighest = palette.cardRaised,
                outline = palette.border,
                error = palette.danger,
            )
        }

    CompositionLocalProvider(LocalMobilePalette provides palette) {
        MaterialTheme(
            colorScheme = colorScheme,
            typography = CompanionTypography,
            content = content,
        )
    }
}
