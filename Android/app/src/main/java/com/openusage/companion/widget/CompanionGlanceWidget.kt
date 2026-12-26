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
import androidx.glance.action.ActionParameters
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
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
import com.openusage.companion.data.ConnectionIssue
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.model.LimitStatus
import com.openusage.companion.model.SnapshotFormatting
import com.openusage.companion.model.SnapshotParseResult
import com.openusage.companion.model.SnapshotParser
import com.openusage.companion.model.SnapshotV1
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.work.CompanionRefreshWorker
import com.openusage.ui.CompanionTokens
import com.openusage.ui.resolveProviderVisual
import java.time.Instant
import java.time.ZoneId
import kotlin.math.roundToInt

enum class WidgetStatusBadge(
    val label: String,
    val requiresReconnect: Boolean,
) {
    RECONNECT("Reconectar", requiresReconnect = true),
    OFFLINE("Offline", requiresReconnect = false),
    STALE("Desatualizado", requiresReconnect = false),
}

data class WidgetFavoriteEntry(
    val accountId: String,
    val providerName: String,
    val accountLabel: String,
    val metricLabel: String,
    val accentColor: Color,
    val usedPercent: Double?,
    val isStale: Boolean,
    val isUnavailable: Boolean,
    val isRemoved: Boolean = false,
)

object CompanionWidgetStateMapper {
    fun buildEntries(
        snapshot: SnapshotV1?,
        favorites: List<FavoriteMetricRef>,
        now: Instant,
        connectionOnline: Boolean = true,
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
                    isRemoved = true,
                )
            } else {
                val visual = resolveProviderVisual(account.provider)
                val effective = limit.effectiveStatus(now, snapshot.effectiveTtl(), connectionOnline = connectionOnline)
                WidgetFavoriteEntry(
                    accountId = account.accountId,
                    providerName = visual.displayName,
                    accountLabel = account.label,
                    metricLabel = limit.label,
                    accentColor = visual.accentColor,
                    usedPercent = limit.usedPercent,
                    isStale = effective == LimitStatus.STALE,
                    isUnavailable = effective == LimitStatus.UNAVAILABLE || limit.usedPercent == null,
                    isRemoved = false,
                )
            }
        }
    }

    fun resolveStatusBadge(
        isPaired: Boolean,
        connectionOnline: Boolean,
        connectionIssue: ConnectionIssue?,
        isAnyStale: Boolean,
    ): WidgetStatusBadge? {
        if (!isPaired) return null
        return when {
            connectionIssue is ConnectionIssue.Revoked ||
                connectionIssue is ConnectionIssue.MissingCredentials ||
                connectionIssue is ConnectionIssue.UnpairedTransportMode -> WidgetStatusBadge.RECONNECT
            !connectionOnline -> WidgetStatusBadge.OFFLINE
            isAnyStale -> WidgetStatusBadge.STALE
            else -> null
        }
    }
}

internal object CompanionWidgetIntents {
    private const val LAUNCH_FLAGS =
        Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP

    fun homeIntent(context: Context): Intent =
        Intent(context, MainActivity::class.java).apply {
            data = "openusage://widget/home".toUri()
            flags = LAUNCH_FLAGS
        }

    fun pairingIntent(context: Context): Intent =
        Intent(context, MainActivity::class.java).apply {
            data = "openusage://widget/pairing".toUri()
            flags = LAUNCH_FLAGS
            putExtra(MainActivity.EXTRA_DESTINATION, MainActivity.DESTINATION_PAIRING)
        }

    fun favoritesIntent(context: Context): Intent =
        Intent(context, MainActivity::class.java).apply {
            data = "openusage://widget/favorites".toUri()
            flags = LAUNCH_FLAGS
            putExtra(MainActivity.EXTRA_DESTINATION, MainActivity.DESTINATION_FAVORITES)
        }

    fun accountIntent(
        context: Context,
        accountId: String,
    ): Intent =
        Intent(context, MainActivity::class.java).apply {
            data = "openusage://account/$accountId".toUri()
            flags = LAUNCH_FLAGS
            putExtra(MainActivity.EXTRA_DESTINATION, MainActivity.DESTINATION_ACCOUNT_DETAIL)
            putExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID, accountId)
        }

    fun entryIntent(
        context: Context,
        entry: WidgetFavoriteEntry,
    ): Intent = if (entry.isRemoved) favoritesIntent(context) else accountIntent(context, entry.accountId)
}

class RefreshWidgetAction : ActionCallback {
    override suspend fun onAction(
        context: Context,
        glanceId: GlanceId,
        parameters: ActionParameters,
    ) {
        CompanionRefreshWorker.enqueueImmediate(context)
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
        val snapshot = parsed?.snapshot
        val now = Instant.now()
        val isPaired = persisted.isPaired || persisted.demoMode
        val entries =
            CompanionWidgetStateMapper.buildEntries(
                snapshot = snapshot,
                favorites = persisted.favorites,
                now = now,
                connectionOnline = persisted.lastSyncOnline,
            )
        val isAnyStale = entries.any { it.isStale }
        val statusBadge =
            CompanionWidgetStateMapper.resolveStatusBadge(
                isPaired = isPaired,
                connectionOnline = persisted.lastSyncOnline,
                connectionIssue = persisted.lastConnectionIssue,
                isAnyStale = isAnyStale,
            )
        val latestObservedText =
            snapshot?.latestObservedAt()?.let {
                SnapshotFormatting.formatClockTime(it, ZoneId.systemDefault())
            }

        provideContent {
            WidgetContent(
                isPaired = isPaired,
                statusBadge = statusBadge,
                latestObservedText = latestObservedText,
                entries = entries,
            )
        }
    }

    @Composable
    private fun WidgetContent(
        isPaired: Boolean,
        statusBadge: WidgetStatusBadge?,
        latestObservedText: String?,
        entries: List<WidgetFavoriteEntry>,
    ) {
        val context = LocalContext.current
        val homeIntent = CompanionWidgetIntents.homeIntent(context)
        val pairingIntent = CompanionWidgetIntents.pairingIntent(context)
        val favoritesIntent = CompanionWidgetIntents.favoritesIntent(context)

        Column(
            modifier =
                GlanceModifier
                    .fillMaxSize()
                    .background(ColorProvider(CompanionTokens.Background))
                    .cornerRadius(16.dp)
                    .padding(12.dp),
        ) {
            Row(
                modifier = GlanceModifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier =
                        GlanceModifier
                            .defaultWeight()
                            .clickable(actionStartActivity(homeIntent)),
                ) {
                    Text(
                        text = "OpenUsage",
                        style =
                            TextStyle(
                                color = ColorProvider(CompanionTokens.TextPrimary),
                                fontSize = 13.sp,
                                fontWeight = FontWeight.Bold,
                            ),
                        maxLines = 1,
                    )
                    if (latestObservedText != null) {
                        Text(
                            text = "Lido às $latestObservedText",
                            style =
                                TextStyle(
                                    color = ColorProvider(CompanionTokens.TextSecondary),
                                    fontSize = 10.sp,
                                ),
                            maxLines = 1,
                        )
                    }
                }
                if (statusBadge != null) {
                    val badgeColor =
                        if (statusBadge.requiresReconnect) {
                            CompanionTokens.DestructiveAccent
                        } else {
                            CompanionTokens.WarningAccent
                        }
                    val badgeModifier =
                        if (statusBadge.requiresReconnect) {
                            GlanceModifier
                                .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                .cornerRadius(8.dp)
                                .clickable(actionStartActivity(pairingIntent))
                                .padding(horizontal = 6.dp, vertical = 3.dp)
                        } else {
                            GlanceModifier
                                .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                .cornerRadius(8.dp)
                                .clickable(actionStartActivity(homeIntent))
                                .padding(horizontal = 6.dp, vertical = 3.dp)
                        }
                    Box(modifier = badgeModifier) {
                        Text(
                            text = statusBadge.label,
                            style =
                                TextStyle(
                                    color = ColorProvider(badgeColor),
                                    fontSize = 10.sp,
                                    fontWeight = FontWeight.Bold,
                                ),
                            maxLines = 1,
                        )
                    }
                }
                if (isPaired) {
                    Spacer(modifier = GlanceModifier.width(6.dp))
                    Box(
                        modifier =
                            GlanceModifier
                                .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                .cornerRadius(8.dp)
                                .clickable(actionRunCallback<RefreshWidgetAction>())
                                .padding(horizontal = 7.dp, vertical = 3.dp),
                    ) {
                        Text(
                            text = "Atualizar",
                            style =
                                TextStyle(
                                    color = ColorProvider(CompanionTokens.ActionAccent),
                                    fontSize = 10.sp,
                                    fontWeight = FontWeight.Bold,
                                ),
                            maxLines = 1,
                        )
                    }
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
                            .clickable(actionStartActivity(pairingIntent))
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
                            .clickable(actionStartActivity(favoritesIntent))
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
                        val rowIntent = CompanionWidgetIntents.entryIntent(context, entry)
                        Row(
                            modifier =
                                GlanceModifier
                                    .fillMaxWidth()
                                    .defaultWeight()
                                    .clickable(actionStartActivity(rowIntent)),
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
