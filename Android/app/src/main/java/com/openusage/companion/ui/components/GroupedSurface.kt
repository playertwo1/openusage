package com.openusage.companion.ui.components

import androidx.compose.foundation.Canvas
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.openusage.companion.ui.theme.CompanionTokens
import kotlin.math.cos
import kotlin.math.sin

@Composable
fun GroupedCard(
    modifier: Modifier = Modifier,
    content: @Composable ColumnScope.() -> Unit,
) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(CompanionTokens.GroupCornerRadius),
        color = CompanionTokens.SurfaceGrouped,
        tonalElevation = 0.dp,
        shadowElevation = 0.dp,
    ) {
        Column(modifier = Modifier.fillMaxWidth(), content = content)
    }
}

@Composable
fun GroupItemDivider() {
    HorizontalDivider(
        modifier = Modifier.padding(start = 16.dp),
        thickness = 0.75.dp,
        color = CompanionTokens.Divider,
    )
}

@Composable
fun TopBackAction(
    parentLabel: String,
    onBack: () -> Unit,
    modifier: Modifier = Modifier,
) {
    Row(
        modifier = modifier
            .defaultMinSize(minWidth = CompanionTokens.MinTouchTarget, minHeight = CompanionTokens.MinTouchTarget)
            .clickable(role = Role.Button, onClick = onBack)
            .semantics { contentDescription = "Voltar para $parentLabel" }
            .testTag("back-button")
            .padding(vertical = 8.dp, horizontal = 4.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        Text(
            text = "‹",
            style = MaterialTheme.typography.titleMedium,
            color = CompanionTokens.ActionAccent,
            modifier = Modifier.clearAndSetSemantics {},
        )
        Text(
            text = parentLabel,
            style = MaterialTheme.typography.bodyLarge,
            color = CompanionTokens.ActionAccent,
        )
    }
}

@Composable
fun BellIcon(tint: Color, modifier: Modifier = Modifier) {
    Canvas(
        modifier = modifier
            .size(18.dp)
            .clearAndSetSemantics {},
    ) {
        val stroke = Stroke(width = 1.7.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round)
        val w = size.width
        val h = size.height
        val path = Path().apply {
            moveTo(w * 0.2f, h * 0.72f)
            lineTo(w * 0.8f, h * 0.72f)
            lineTo(w * 0.7f, h * 0.56f)
            lineTo(w * 0.7f, h * 0.42f)
            cubicTo(w * 0.7f, h * 0.22f, w * 0.3f, h * 0.22f, w * 0.3f, h * 0.42f)
            lineTo(w * 0.3f, h * 0.56f)
            close()
        }
        drawPath(path = path, color = tint, style = stroke)
        drawLine(
            color = tint,
            start = Offset(w * 0.42f, h * 0.84f),
            end = Offset(w * 0.58f, h * 0.84f),
            strokeWidth = stroke.width,
            cap = StrokeCap.Round,
        )
    }
}

@Composable
fun GearIcon(tint: Color, modifier: Modifier = Modifier) {
    Canvas(
        modifier = modifier
            .size(18.dp)
            .clearAndSetSemantics {},
    ) {
        val strokeWidth = 1.7.dp.toPx()
        val center = Offset(size.width / 2f, size.height / 2f)
        val innerR = size.minDimension * 0.23f
        val outerStart = size.minDimension * 0.34f
        val outerEnd = size.minDimension * 0.46f
        drawCircle(color = tint, radius = innerR, center = center, style = Stroke(width = strokeWidth))
        for (tooth in 0 until 8) {
            val angle = Math.toRadians((tooth * 45).toDouble())
            val sx = center.x + (cos(angle) * outerStart).toFloat()
            val sy = center.y + (sin(angle) * outerStart).toFloat()
            val ex = center.x + (cos(angle) * outerEnd).toFloat()
            val ey = center.y + (sin(angle) * outerEnd).toFloat()
            drawLine(
                color = tint,
                start = Offset(sx, sy),
                end = Offset(ex, ey),
                strokeWidth = strokeWidth,
                cap = StrokeCap.Round,
            )
        }
    }
}
