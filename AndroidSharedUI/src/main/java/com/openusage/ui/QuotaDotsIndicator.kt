package com.openusage.ui

import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.semantics.SemanticsPropertyKey
import androidx.compose.ui.semantics.SemanticsPropertyReceiver
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

val QuotaFilledDotsFractionKey = SemanticsPropertyKey<Float>("QuotaFilledDotsFraction")
var SemanticsPropertyReceiver.quotaFilledDotsFraction by QuotaFilledDotsFractionKey

val QuotaExpectedPacePercentKey = SemanticsPropertyKey<Float>("QuotaExpectedPacePercent")
var SemanticsPropertyReceiver.quotaExpectedPacePercent by QuotaExpectedPacePercentKey

/**
 * Ten-dot indicator where each circle represents 10 percentage points and the boundary dot
 * fills proportionally. Emits no TalkBack child text so parent rows own a single merged label.
 */
@Composable
fun QuotaDotsIndicator(
    usedPercent: Double?,
    isUnavailable: Boolean,
    fillColor: Color,
    modifier: Modifier = Modifier,
    dotDiameter: Dp = 6.dp,
    dotSpacing: Dp = 6.dp,
    expectedPercent: Double? = null,
    trackColor: Color = CompanionTokens.DotTrack,
    haloColor: Color = CompanionTokens.SurfaceGrouped,
    tickColor: Color = CompanionTokens.TextPrimary,
) {
    val totalDots = 10
    val clampedPercent =
        if (isUnavailable || usedPercent == null) {
            null
        } else {
            usedPercent.coerceIn(0.0, 100.0)
        }
    val validExpected =
        if (isUnavailable || expectedPercent == null || !expectedPercent.isFinite() || expectedPercent <= 0.0 || expectedPercent >= 100.0) {
            null
        } else {
            expectedPercent
        }
    val filledDotsEquivalent = clampedPercent?.let { (it / 10.0).toFloat() } ?: 0f
    val animatedPercent by
        animateFloatAsState(
            targetValue = clampedPercent?.toFloat() ?: 0f,
            animationSpec = tween(durationMillis = 260, easing = FastOutSlowInEasing),
            label = "quotaDotsPercent",
        )
    val totalWidth = (dotDiameter * totalDots) + (dotSpacing * (totalDots - 1))

    Canvas(
        modifier =
            modifier
                .size(width = totalWidth, height = dotDiameter)
                .semantics {
                    quotaFilledDotsFraction = filledDotsEquivalent
                    if (validExpected != null) {
                        quotaExpectedPacePercent = validExpected.toFloat()
                    }
                },
    ) {
        val radius = dotDiameter.toPx() / 2f
        val step = dotDiameter.toPx() + dotSpacing.toPx()
        val cy = size.height / 2f

        for (index in 0 until totalDots) {
            val cx = radius + index * step
            drawCircle(
                color = trackColor,
                radius = radius,
                center = Offset(cx, cy),
            )
            if (clampedPercent != null && animatedPercent > index * 10f) {
                val dotFraction = ((animatedPercent - index * 10f) / 10f).coerceIn(0f, 1f)
                if (dotFraction >= 0.999f) {
                    drawCircle(
                        color = fillColor,
                        radius = radius,
                        center = Offset(cx, cy),
                    )
                } else if (dotFraction > 0f) {
                    val left = cx - radius
                    val right = left + (dotDiameter.toPx() * dotFraction)
                    clipRect(left = left, top = 0f, right = right, bottom = size.height) {
                        drawCircle(
                            color = fillColor,
                            radius = radius,
                            center = Offset(cx, cy),
                        )
                    }
                }
            }
        }

        if (validExpected != null) {
            val tickWidth = 2.dp.toPx()
            val haloWidth = 3.5.dp.toPx()
            val overhang = 2.dp.toPx()
            val rawX = ((validExpected / 100.0) * size.width).toFloat()
            val centerX = rawX.coerceIn(haloWidth / 2f, (size.width - haloWidth / 2f).coerceAtLeast(haloWidth / 2f))
            val tickHeight = size.height + overhang * 2f
            drawRoundRect(
                color = haloColor,
                topLeft = Offset(centerX - haloWidth / 2f, -overhang - 0.5.dp.toPx()),
                size = Size(haloWidth, tickHeight + 1.dp.toPx()),
                cornerRadius = CornerRadius(haloWidth / 2f, haloWidth / 2f),
            )
            drawRoundRect(
                color = tickColor,
                topLeft = Offset(centerX - tickWidth / 2f, -overhang),
                size = Size(tickWidth, tickHeight),
                cornerRadius = CornerRadius(tickWidth / 2f, tickWidth / 2f),
            )
        }
    }
}
