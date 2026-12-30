package com.openusage.ui

import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

@Composable
fun GroupedCard(
    modifier: Modifier = Modifier,
    containerColor: Color = CompanionTokens.SurfaceGrouped,
    cornerRadius: Dp = CompanionTokens.GroupCornerRadius,
    border: BorderStroke? = null,
    content: @Composable ColumnScope.() -> Unit,
) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = RoundedCornerShape(cornerRadius),
        color = containerColor,
        border = border,
        tonalElevation = 0.dp,
        shadowElevation = 0.dp,
    ) {
        Column(modifier = Modifier.fillMaxWidth(), content = content)
    }
}

@Composable
fun GroupItemDivider(
    color: Color = CompanionTokens.Divider,
    horizontalInset: Dp = 16.dp,
    endInset: Dp = 0.dp,
) {
    HorizontalDivider(
        modifier = Modifier.padding(start = horizontalInset, end = endInset),
        thickness = 0.75.dp,
        color = color,
    )
}
