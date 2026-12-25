package com.openusage.companion.widget

import android.content.Context
import android.content.Intent
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.net.toUri
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.LocalContext
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.provideContent
import androidx.glance.background
import androidx.glance.layout.Alignment
import androidx.glance.layout.Box
import androidx.glance.layout.Column
import androidx.glance.layout.Row
import androidx.glance.layout.Spacer
import androidx.glance.layout.fillMaxSize
import androidx.glance.layout.fillMaxWidth
import androidx.glance.layout.height
import androidx.glance.layout.padding
import androidx.glance.layout.size
import androidx.glance.layout.width
import androidx.glance.text.FontWeight
import androidx.glance.text.Text
import androidx.glance.text.TextStyle
import androidx.glance.unit.ColorProvider
import com.openusage.companion.MainActivity
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.ui.CompanionTokens
import com.openusage.ui.resolveProviderVisual
import java.time.Instant
import kotlin.math.roundToInt

data class WidgetFavoriteEntry(
    val accountId: String,
    val providerName: String,
    val accountLabel: String,
    val metricLabel: String,
    val accentColor: Color,
    val usedPercent: Double?,
    val isStale: Boolean,
    val isUnavailable: Boolean,
)

object CompanionWidgetStateMapper {
    fun buildEntries(
        snapshot: SnapshotV1?,
        favorites: List<FavoriteMetricRef>,
        now: Instant,
    ): List<WidgetFavoriteEntry> {
        if (snapshot == null || favorites.isEmpty()) return emptyList()
        return favorites.take(CompanionUiState.MAX_FAVORITES).map { ref ->
            val account = snapshot.accounts.firstOrNull { it.accountId == ref.accountId }
            val limit = account?.limits?.firstOrNull { it.metricId == ref.metricId }
            if (account == null || limit == null) {
                WidgetFavoriteEntry(
                    accountId = ref.accountId,
                    providerName = "Conta removida",
                    accountLabel = "",
                    metricLabel = ref.metricId,
                    accentColor = CompanionTokens.TextSecondary,
                    usedPercent = null,
                    isStale = false,
                    isUnavailable = true,
                )
            } else {
                val visual = resolveProviderVisual(account.provider)
                val effective = limit.effectiveStatus(now, snapshot.effectiveTtl(), connectionOnline = true)
                WidgetFavoriteEntry(
                    accountId = account.accountId,
                    providerName = visual.displayName,
                    accountLabel = account.label,
                    metricLabel = limit.label,
                    accentColor = visual.accentColor,
                    usedPercent = limit.usedPercent,
                    isStale = effective == LimitStatus.STALE,
                    isUnavailable = effective == LimitStatus.UNAVAILABLE || limit.usedPercent == null,
                )
            }
        }
    }
}

/**
 * 4x2 Glance widget reading only the local SQLite cache (never calls the network directly).
 */
class CompanionGlanceWidget : GlanceAppWidget() {
    override suspend fun provideGlance(
        context: Context,
        id: GlanceId,
    ) {
        val store = CompanionSqliteStore(context)
        val persisted =
            try {
                store.load(includeWindowStates = false, includeAlertHistory = false)
            } finally {
                store.close()
            }
        val parsed = persisted.lastSnapshotJson?.let { SnapshotParser.parse(it) } as? SnapshotParseResult.Success
        val now = Instant.now()
        val entries = CompanionWidgetStateMapper.buildEntries(parsed?.snapshot, persisted.favorites, now)
        val isAnyStale = entries.any { it.isStale }

        provideContent {
            WidgetContent(
                isPaired = persisted.isPaired || persisted.demoMode,
                isAnyStale = isAnyStale,
                entries = entries,
            )
        }
    }

    @Composable
    private fun WidgetContent(
        isPaired: Boolean,
        isAnyStale: Boolean,
        entries: List<WidgetFavoriteEntry>,
    ) {
        val context = LocalContext.current
        val homeIntent =
            Intent(context, MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP
            }

        Column(
            modifier =
                GlanceModifier
                    .fillMaxSize()
                    .background(ColorProvider(CompanionTokens.Background))
                    .cornerRadius(16.dp)
                    .padding(12.dp),
        ) {
            Row(
                modifier =
                    GlanceModifier
                        .fillMaxWidth()
                        .clickable(actionStartActivity(homeIntent)),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(
                    text = "OpenUsage",
                    style =
                        TextStyle(
                            color = ColorProvider(CompanionTokens.TextPrimary),
                            fontSize = 13.sp,
                            fontWeight = FontWeight.Bold,
                        ),
                    modifier = GlanceModifier.defaultWeight(),
                )
                if (isAnyStale) {
                    Text(
                        text = "Desatualizado",
                        style =
                            TextStyle(
                                color = ColorProvider(CompanionTokens.WarningAccent),
                                fontSize = 11.sp,
                            ),
                    )
                }
            }

            Spacer(modifier = GlanceModifier.height(6.dp))

            if (!isPaired) {
                Box(
                    modifier =
                        GlanceModifier
                            .fillMaxSize()
                            .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                            .cornerRadius(12.dp)
                            .clickable(actionStartActivity(homeIntent))
                            .padding(10.dp),
                    contentAlignment = Alignment.CenterStart,
                ) {
                    Text(
                        text = "Conecte seu PC no app OpenUsage.",
                        style = TextStyle(color = ColorProvider(CompanionTokens.TextSecondary), fontSize = 12.sp),
                    )
                }
            } else if (entries.isEmpty()) {
                Box(
                    modifier =
                        GlanceModifier
                            .fillMaxSize()
                            .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                            .cornerRadius(12.dp)
                            .clickable(actionStartActivity(homeIntent))
                            .padding(10.dp),
                    contentAlignment = Alignment.CenterStart,
                ) {
                    Text(
                        text = "Escolha até 3 favoritos em Ajustes.",
                        style = TextStyle(color = ColorProvider(CompanionTokens.TextSecondary), fontSize = 12.sp),
                    )
                }
            } else {
                Column(
                    modifier =
                        GlanceModifier
                            .fillMaxSize()
                            .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                            .cornerRadius(12.dp)
                            .padding(horizontal = 10.dp, vertical = 6.dp),
                ) {
                    entries.forEach { entry ->
                        val accountIntent =
                            Intent(context, MainActivity::class.java).apply {
                                data = "openusage://account/${entry.accountId}".toUri()
                                flags =
                                    Intent.FLAG_ACTIVITY_NEW_TASK or
                                    Intent.FLAG_ACTIVITY_CLEAR_TOP or
                                    Intent.FLAG_ACTIVITY_SINGLE_TOP
                                putExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID, entry.accountId)
                            }
                        Row(
                            modifier =
                                GlanceModifier
                                    .fillMaxWidth()
                                    .defaultWeight()
                                    .clickable(actionStartActivity(accountIntent)),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Box(
                                modifier =
                                    GlanceModifier
                                        .size(7.dp)
                                        .cornerRadius(4.dp)
                                        .background(ColorProvider(entry.accentColor)),
                            ) {}
                            Spacer(modifier = GlanceModifier.width(7.dp))
                            Text(
                                text =
                                    if (entry.accountLabel.isNotBlank()) {
                                        "${entry.providerName} ${entry.accountLabel} · ${entry.metricLabel}"
                                    } else {
                                        entry.providerName
                                    },
                                style = TextStyle(color = ColorProvider(CompanionTokens.TextPrimary), fontSize = 12.sp),
                                maxLines = 1,
                                modifier = GlanceModifier.defaultWeight(),
                            )
                            Spacer(modifier = GlanceModifier.width(6.dp))
                            if (!entry.isUnavailable && entry.usedPercent != null) {
                                val filled = ((entry.usedPercent.coerceIn(0.0, 100.0)) / 10.0).roundToInt().coerceIn(0, 10)
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    for (i in 0 until 10) {
                                        val active = i < filled
                                        Box(
                                            modifier =
                                                GlanceModifier
                                                    .size(4.dp)
                                                    .cornerRadius(2.dp)
                                                    .background(
                                                        ColorProvider(if (active) entry.accentColor else CompanionTokens.DotTrack),
                                                    ),
                                        ) {}
                                        if (i < 9) Spacer(modifier = GlanceModifier.width(1.5.dp))
                                    }
                                }
                                Spacer(modifier = GlanceModifier.width(6.dp))
                                Text(
                                    text = SnapshotFormatting.formatPercentExact(entry.usedPercent),
                                    style =
                                        TextStyle(
                                            color =
                                                ColorProvider(
                                                    if (entry.usedPercent >= 80.0) {
                                                        CompanionTokens.WarningAccent
                                                    } else {
                                                        CompanionTokens.TextPrimary
                                                    },
                                                ),
                                            fontSize = 12.sp,
                                            fontWeight = FontWeight.Bold,
                                        ),
                                )
                            } else {
                                Text(
                                    text = "Indisp.",
                                    style = TextStyle(color = ColorProvider(CompanionTokens.TextSecondary), fontSize = 11.sp),
                                )
                            }
                        }
                    }
                }
            }
        }
    }

    companion object {
        suspend fun updateAll(context: Context) {
            runCatching {
                val manager = GlanceAppWidgetManager(context)
                val ids = manager.getGlanceIds(CompanionGlanceWidget::class.java)
                val widget = CompanionGlanceWidget()
                for (id in ids) {
                    widget.update(context, id)
                }
            }
        }
    }
}

class CompanionGlanceWidgetReceiver : GlanceAppWidgetReceiver() {
    override val glanceAppWidget: GlanceAppWidget = CompanionGlanceWidget()
}
