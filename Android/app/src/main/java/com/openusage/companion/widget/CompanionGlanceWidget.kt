package com.openusage.companion.widget

import android.content.Context
import android.content.Intent
import androidx.compose.runtime.Composable
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.net.toUri
import androidx.datastore.preferences.core.Preferences
import androidx.datastore.preferences.core.booleanPreferencesKey
import androidx.glance.GlanceId
import androidx.glance.GlanceModifier
import androidx.glance.LocalContext
import androidx.glance.LocalSize
import androidx.glance.action.ActionParameters
import androidx.glance.action.clickable
import androidx.glance.appwidget.GlanceAppWidget
import androidx.glance.appwidget.GlanceAppWidgetManager
import androidx.glance.appwidget.GlanceAppWidgetReceiver
import androidx.glance.appwidget.SizeMode
import androidx.glance.appwidget.action.ActionCallback
import androidx.glance.appwidget.action.actionRunCallback
import androidx.glance.appwidget.action.actionStartActivity
import androidx.glance.appwidget.cornerRadius
import androidx.glance.appwidget.provideContent
import androidx.glance.appwidget.state.updateAppWidgetState
import androidx.glance.background
import androidx.glance.currentState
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
import androidx.glance.semantics.contentDescription
import androidx.glance.semantics.semantics
import androidx.glance.state.GlanceStateDefinition
import androidx.glance.state.PreferencesGlanceStateDefinition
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

    fun formatRowTitle(entry: WidgetFavoriteEntry): String =
        when {
            entry.isRemoved && entry.metricLabel.isNotBlank() ->
                "${entry.providerName} · ${entry.metricLabel}"
            entry.accountLabel.isNotBlank() ->
                "${entry.providerName} ${entry.accountLabel} · ${entry.metricLabel}"
            entry.metricLabel.isNotBlank() ->
                "${entry.providerName} · ${entry.metricLabel}"
            else -> entry.providerName
        }

    fun describeEntry(entry: WidgetFavoriteEntry): String {
        if (entry.isRemoved) {
            val metricPart =
                entry.metricLabel
                    .takeIf { it.isNotBlank() }
                    ?.let { ", $it" }
                    .orEmpty()
            return "Conta removida$metricPart, indisponível. Abrir Favoritos para substituir."
        }
        val titlePart =
            if (entry.accountLabel.isNotBlank()) {
                "${entry.providerName} ${entry.accountLabel}, ${entry.metricLabel}"
            } else {
                "${entry.providerName}, ${entry.metricLabel}"
            }
        val statusPart =
            if (entry.isUnavailable || entry.usedPercent == null) {
                "indisponível"
            } else {
                "${SnapshotFormatting.formatPercentExact(entry.usedPercent)} usado"
            }
        val stalePart = if (entry.isStale) ", desatualizado" else ""
        return "$titlePart, $statusPart$stalePart."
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
            putExtra(MainActivity.EXTRA_DESTINATION, MainActivity.DESTINATION_COTAS)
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
        val store = CompanionSqliteStore(context)
        val isDemo =
            try {
                store.load(includeWindowStates = false, includeAlertHistory = false).demoMode
            } finally {
                store.close()
            }
        if (isDemo) return
        CompanionGlanceWidget.setRefreshing(context, glanceId, refreshing = true)
        CompanionRefreshWorker.enqueueImmediate(context)
    }
}

/**
 * Responsive Glance widget reading only the local SQLite cache (never calls the network directly).
 */
class CompanionGlanceWidget : GlanceAppWidget() {
    override val stateDefinition: GlanceStateDefinition<*> = PreferencesGlanceStateDefinition

    override val sizeMode: SizeMode =
        SizeMode.Responsive(setOf(COMPACT_SIZE, STANDARD_SIZE, EXPANDED_SIZE))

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
            val prefs = currentState<Preferences>()
            val isRefreshing = prefs[KEY_IS_REFRESHING] == true && !persisted.demoMode
            WidgetContent(
                isPaired = isPaired,
                isDemoMode = persisted.demoMode,
                isRefreshing = isRefreshing,
                statusBadge = statusBadge,
                latestObservedText = latestObservedText,
                entries = entries,
            )
        }
    }

    @Composable
    private fun WidgetContent(
        isPaired: Boolean,
        isDemoMode: Boolean,
        isRefreshing: Boolean,
        statusBadge: WidgetStatusBadge?,
        latestObservedText: String?,
        entries: List<WidgetFavoriteEntry>,
    ) {
        val context = LocalContext.current
        val widgetSize = LocalSize.current
        val isCompactWidth = widgetSize.width < COMPACT_BREAKPOINT_WIDTH
        val homeIntent = CompanionWidgetIntents.homeIntent(context)
        val pairingIntent = CompanionWidgetIntents.pairingIntent(context)
        val favoritesIntent = CompanionWidgetIntents.favoritesIntent(context)

        val headerDescription =
            if (latestObservedText != null) {
                "OpenUsage, lido às $latestObservedText. Abrir Cotas."
            } else {
                "OpenUsage. Abrir Cotas."
            }

        Column(
            modifier =
                GlanceModifier
                    .fillMaxSize()
                    .background(ColorProvider(CompanionTokens.Background))
                    .cornerRadius(16.dp)
                    .padding(horizontal = 12.dp, vertical = 8.dp),
        ) {
            Row(
                modifier = GlanceModifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(
                    modifier =
                        GlanceModifier
                            .defaultWeight()
                            .height(CompanionTokens.MinTouchTarget)
                            .semantics { contentDescription = headerDescription }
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
                    val badgeIntent = if (statusBadge.requiresReconnect) pairingIntent else homeIntent
                    val badgeDescription =
                        if (statusBadge.requiresReconnect) {
                            "${statusBadge.label}. Abrir conexão com o PC."
                        } else {
                            "${statusBadge.label}. Abrir Cotas."
                        }
                    Box(
                        modifier =
                            GlanceModifier
                                .height(CompanionTokens.MinTouchTarget)
                                .semantics { contentDescription = badgeDescription }
                                .clickable(actionStartActivity(badgeIntent))
                                .padding(horizontal = 2.dp),
                        contentAlignment = Alignment.Center,
                    ) {
                        Box(
                            modifier =
                                GlanceModifier
                                    .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                    .cornerRadius(8.dp)
                                    .padding(horizontal = 8.dp, vertical = 6.dp),
                            contentAlignment = Alignment.Center,
                        ) {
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
                }
                if (isDemoMode) {
                    Spacer(modifier = GlanceModifier.width(4.dp))
                    Box(
                        modifier =
                            GlanceModifier
                                .height(CompanionTokens.MinTouchTarget)
                                .semantics { contentDescription = "Modo demonstração ativo." },
                        contentAlignment = Alignment.Center,
                    ) {
                        Box(
                            modifier =
                                GlanceModifier
                                    .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                    .cornerRadius(8.dp)
                                    .padding(horizontal = 8.dp, vertical = 6.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = "Demo",
                                style =
                                    TextStyle(
                                        color = ColorProvider(CompanionTokens.TextSecondary),
                                        fontSize = 10.sp,
                                        fontWeight = FontWeight.Bold,
                                    ),
                                maxLines = 1,
                            )
                        }
                    }
                } else if (isPaired) {
                    Spacer(modifier = GlanceModifier.width(4.dp))
                    val refreshModifier =
                        if (isRefreshing) {
                            GlanceModifier
                                .height(CompanionTokens.MinTouchTarget)
                                .semantics { contentDescription = "Atualizando leituras." }
                        } else {
                            GlanceModifier
                                .height(CompanionTokens.MinTouchTarget)
                                .semantics { contentDescription = "Atualizar leituras." }
                                .clickable(actionRunCallback<RefreshWidgetAction>())
                        }
                    Box(
                        modifier = refreshModifier,
                        contentAlignment = Alignment.Center,
                    ) {
                        Box(
                            modifier =
                                GlanceModifier
                                    .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                                    .cornerRadius(8.dp)
                                    .padding(horizontal = 8.dp, vertical = 6.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            Text(
                                text = if (isRefreshing) "Atualizando…" else "Atualizar",
                                style =
                                    TextStyle(
                                        color =
                                            ColorProvider(
                                                if (isRefreshing) CompanionTokens.TextSecondary else CompanionTokens.ActionAccent,
                                            ),
                                        fontSize = 10.sp,
                                        fontWeight = FontWeight.Bold,
                                    ),
                                maxLines = 1,
                            )
                        }
                    }
                }
            }

            Spacer(modifier = GlanceModifier.height(4.dp))

            if (!isPaired) {
                Box(
                    modifier =
                        GlanceModifier
                            .fillMaxSize()
                            .background(ColorProvider(CompanionTokens.SurfaceGrouped))
                            .cornerRadius(12.dp)
                            .semantics { contentDescription = "Conecte seu PC no app OpenUsage." }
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
                            .semantics { contentDescription = "Escolha até 3 favoritos em Ajustes." }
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
                        val rowDescription = CompanionWidgetStateMapper.describeEntry(entry)
                        Row(
                            modifier =
                                GlanceModifier
                                    .fillMaxWidth()
                                    .defaultWeight()
                                    .semantics { contentDescription = rowDescription }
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
                                text = CompanionWidgetStateMapper.formatRowTitle(entry),
                                style = TextStyle(color = ColorProvider(CompanionTokens.TextPrimary), fontSize = 12.sp),
                                maxLines = 1,
                                modifier = GlanceModifier.defaultWeight(),
                            )
                            Spacer(modifier = GlanceModifier.width(6.dp))
                            if (!entry.isUnavailable && entry.usedPercent != null) {
                                if (!isCompactWidth) {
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
                                }
                                if (entry.isStale) {
                                    Text(
                                        text = "Desat.",
                                        style =
                                            TextStyle(
                                                color = ColorProvider(CompanionTokens.WarningAccent),
                                                fontSize = 10.sp,
                                                fontWeight = FontWeight.Bold,
                                            ),
                                        maxLines = 1,
                                    )
                                    Spacer(modifier = GlanceModifier.width(4.dp))
                                }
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
        internal val KEY_IS_REFRESHING = booleanPreferencesKey("is_refreshing")
        internal val COMPACT_SIZE = DpSize(180.dp, 110.dp)
        internal val STANDARD_SIZE = DpSize(250.dp, 110.dp)
        internal val EXPANDED_SIZE = DpSize(250.dp, 180.dp)
        private val COMPACT_BREAKPOINT_WIDTH = 230.dp

        suspend fun setRefreshing(
            context: Context,
            glanceId: GlanceId,
            refreshing: Boolean,
        ) {
            runCatching {
                updateAppWidgetState(context, PreferencesGlanceStateDefinition, glanceId) { prefs ->
                    prefs.toMutablePreferences().apply {
                        this[KEY_IS_REFRESHING] = refreshing
                    }
                }
                CompanionGlanceWidget().update(context, glanceId)
            }
        }

        suspend fun setRefreshing(
            context: Context,
            refreshing: Boolean,
        ) {
            runCatching {
                val manager = GlanceAppWidgetManager(context)
                val ids = manager.getGlanceIds(CompanionGlanceWidget::class.java)
                val widget = CompanionGlanceWidget()
                for (id in ids) {
                    updateAppWidgetState(context, PreferencesGlanceStateDefinition, id) { prefs ->
                        prefs.toMutablePreferences().apply {
                            this[KEY_IS_REFRESHING] = refreshing
                        }
                    }
                    widget.update(context, id)
                }
            }
        }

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
