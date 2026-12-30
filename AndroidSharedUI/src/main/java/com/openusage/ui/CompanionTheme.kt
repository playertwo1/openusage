package com.openusage.ui

import androidx.compose.material3.ColorScheme
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.util.Locale

object CompanionTokens {
    val Background = Color(0xFF000000)
    val SurfaceGrouped = Color(0xFF1C1C1E)
    val Divider = Color(0xFF38383A)
    val DotTrack = Color(0xFF48484D)
    val TextPrimary = Color(0xFFF5F5F7)
    val TextSecondary = Color(0xFFA9A9B0)

    val CodexAccent = Color(0xFF79BAFF)
    val ClaudeAccent = Color(0xFFFFA889)
    val AntigravityAccent = Color(0xFFC2A8FD)
    val GrokAccent = Color(0xFF2DD4BF)
    val NeutralProviderAccent = Color(0xFFD1D1D6)

    val SurfaceCard = Color(0xFF141518)
    val SurfaceRaised = Color(0xFF1D1F24)
    val BorderSubtle = Color(0x18FFFFFF)

    val WarningAccent = Color(0xFFFFD274)
    val ConnectedAccent = Color(0xFF6BDA93)
    val ActionAccent = Color(0xFF79BAFF)
    val DisabledAction = Color(0xFF6E6E73)
    val DestructiveAccent = Color(0xFFFF6961)

    val ScreenHorizontalPadding = 20.dp
    val GroupCornerRadius = 13.dp
    val GroupCornerRadiusLarge = 20.dp
    val MinTouchTarget = 48.dp
}

data class ProviderVisual(
    val id: String,
    val displayName: String,
    val accentColor: Color,
)

fun resolveProviderVisual(providerId: String): ProviderVisual =
    when (providerId.lowercase(Locale.ROOT)) {
        "codex" -> ProviderVisual(providerId, "Codex", CompanionTokens.CodexAccent)
        "claude" -> ProviderVisual(providerId, "Claude", CompanionTokens.ClaudeAccent)
        "antigravity" -> ProviderVisual(providerId, "Antigravity", CompanionTokens.AntigravityAccent)
        "grok" -> ProviderVisual(providerId, "Grok", CompanionTokens.GrokAccent)
        else ->
            ProviderVisual(
                id = providerId,
                displayName =
                    providerId.replaceFirstChar {
                        if (it.isLowerCase()) it.titlecase(Locale.ROOT) else it.toString()
                    },
                accentColor = CompanionTokens.NeutralProviderAccent,
            )
    }

fun companionDarkColorScheme(): ColorScheme =
    darkColorScheme(
        primary = CompanionTokens.ActionAccent,
        onPrimary = CompanionTokens.Background,
        background = CompanionTokens.Background,
        onBackground = CompanionTokens.TextPrimary,
        surface = CompanionTokens.SurfaceGrouped,
        onSurface = CompanionTokens.TextPrimary,
        surfaceVariant = CompanionTokens.SurfaceGrouped,
        onSurfaceVariant = CompanionTokens.TextSecondary,
        outline = CompanionTokens.Divider,
        error = CompanionTokens.DestructiveAccent,
    )

val CompanionTypography =
    Typography(
        displaySmall =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.Bold,
                fontSize = 34.sp,
                lineHeight = 40.sp,
            ),
        titleMedium =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.Bold,
                fontSize = 18.sp,
                lineHeight = 24.sp,
            ),
        bodyLarge =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.SemiBold,
                fontSize = 16.sp,
                lineHeight = 22.sp,
            ),
        bodyMedium =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.Normal,
                fontSize = 14.sp,
                lineHeight = 20.sp,
            ),
        bodySmall =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.Normal,
                fontSize = 13.sp,
                lineHeight = 18.sp,
            ),
        labelMedium =
            TextStyle(
                fontFamily = FontFamily.SansSerif,
                fontWeight = FontWeight.SemiBold,
                fontSize = 12.sp,
                lineHeight = 16.sp,
            ),
    )
