package com.openusage.companion.ui.components

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.semantics.SemanticsPropertyKey
import androidx.compose.ui.semantics.SemanticsPropertyReceiver
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.openusage.companion.ui.theme.CompanionTokens

val QuotaFilledDotsFractionKey = SemanticsPropertyKey<Float>("QuotaFilledDotsFraction")
var SemanticsPropertyReceiver.quotaFilledDotsFraction by QuotaFilledDotsFractionKey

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
) {
    val totalDots = 10
    val clampedPercent = if (isUnavailable || usedPercent == null) {
        null
    } else {
        usedPercent.coerceIn(0.0, 100.0)
    }
    val filledDotsEquivalent = clampedPercent?.let { (it / 10.0).toFloat() } ?: 0f
    val totalWidth = (dotDiameter * totalDots) + (dotSpacing * (totalDots - 1))

    Canvas(
        modifier = modifier
            .size(width = totalWidth, height = dotDiameter)
            .semantics {
                quotaFilledDotsFraction = filledDotsEquivalent
            },
    ) {
        val radius = dotDiameter.toPx() / 2f
        val step = dotDiameter.toPx() + dotSpacing.toPx()
        val cy = size.height / 2f

        for (index in 0 until totalDots) {
            val cx = radius + index * step
            drawCircle(
                color = CompanionTokens.DotTrack,
                radius = radius,
                center = Offset(cx, cy),
            )
            if (clampedPercent != null && clampedPercent > index * 10.0) {
                val dotFraction = ((clampedPercent - index * 10.0) / 10.0).coerceIn(0.0, 1.0).toFloat()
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
    }
}
