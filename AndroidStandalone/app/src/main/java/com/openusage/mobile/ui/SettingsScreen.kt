package com.openusage.mobile.ui

import android.Manifest
import android.app.Activity
import android.content.Intent
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.KeyboardArrowDown
import androidx.compose.material.icons.filled.KeyboardArrowUp
import androidx.compose.material3.Button
import androidx.compose.material3.FilterChip
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.core.app.ActivityCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.mobile.MobileApp
import com.openusage.mobile.core.ProviderOrder
import com.openusage.mobile.core.QuotaAlerts
import com.openusage.mobile.data.TestNotificationResult
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import com.openusage.ui.resolveProviderVisual

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun SettingsScreen(onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val context = LocalContext.current
    val app = context.applicationContext as MobileApp
    val store = app.notificationSettings
    val settings by store.settings.collectAsStateWithLifecycle()
    val accounts by app.repository.accounts.collectAsStateWithLifecycle()
    val savedOrder by app.providerOrder.order.collectAsStateWithLifecycle()
    val shownProviders = ProviderOrder.apply(accounts.map { it.provider }, savedOrder)
    var allowed by remember { mutableStateOf(app.notifier.systemAllows()) }
    var testResult by remember { mutableStateOf<TestNotificationResult?>(null) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        val nowAllowed = app.notifier.systemAllows()
        if (nowAllowed && testResult != TestNotificationResult.Sent) {
            testResult = null
        }
        allowed = nowAllowed
    }

    val openSystemSettings = {
        context.startActivity(
            Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName),
        )
    }
    var rationaleBefore by remember { mutableStateOf(false) }
    val launcher =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
            allowed = app.notifier.systemAllows()
            val activity = context as? Activity
            val rationaleAfter =
                Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
                    activity != null &&
                    ActivityCompat.shouldShowRequestPermissionRationale(
                        activity,
                        Manifest.permission.POST_NOTIFICATIONS,
                    )
            // Android stops showing the dialog after two refusals: send the user to the system screen instead.
            if (!granted && !rationaleBefore && !rationaleAfter) openSystemSettings()
        }
    val requestPermission = {
        val activity = context as? Activity
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            activity != null &&
            !hasPostPermission(context)
        ) {
            rationaleBefore =
                ActivityCompat.shouldShowRequestPermissionRationale(
                    activity,
                    Manifest.permission.POST_NOTIFICATIONS,
                )
            launcher.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            openSystemSettings()
        }
    }

    Scaffold { padding ->
        LazyColumn(
            modifier = Modifier.fillMaxSize(),
            contentPadding =
                PaddingValues(
                    start = 20.dp,
                    end = 20.dp,
                    top = padding.calculateTopPadding() + 8.dp,
                    bottom = padding.calculateBottomPadding() + 28.dp,
                ),
            verticalArrangement = Arrangement.spacedBy(14.dp),
        ) {
            item(key = "header") {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    IconButton(onClick = onBack) {
                        Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = "Voltar", tint = CompanionTokens.ActionAccent)
                    }
                    Text("Configurações", style = MaterialTheme.typography.displaySmall, color = CompanionTokens.TextPrimary)
                }
            }

            item(key = "permission") {
                SectionTitle("Permissão")
                NotificationPermissionCard(
                    allowed = allowed,
                    testResult = testResult,
                    onSendTest = {
                        testResult = app.notifier.postTestResult()
                        allowed = app.notifier.systemAllows()
                    },
                    onRequestPermission = requestPermission,
                    onOpenSystemSettings = openSystemSettings,
                )
            }

            item(key = "quota") {
                SectionTitle("Alertas de Cota")
                GroupedCard {
                    SwitchRow("Notificações", "Liga ou desliga todos os alertas.", settings.enabled) { on ->
                        store.update { it.copy(enabled = on) }
                    }
                    GroupItemDivider()
                    SwitchRow("Sessão de 5 horas", null, settings.fiveHour, settings.enabled) { on ->
                        store.update { it.copy(fiveHour = on) }
                    }
                    GroupItemDivider()
                    SwitchRow("Semanal", null, settings.weekly, settings.enabled) { on ->
                        store.update { it.copy(weekly = on) }
                    }
                    GroupItemDivider()
                    val anyWindowEnabled = settings.fiveHour || settings.weekly
                    val alertWarning =
                        when {
                            !settings.enabled -> null
                            !anyWindowEnabled -> "Nenhuma janela ativa. Ative Sessão de 5 horas ou Semanal para receber alertas de cota."
                            settings.thresholds.isEmpty() -> "Nenhum limite selecionado. Escolha ao menos um percentual para receber alertas de cota."
                            else -> null
                        }
                    Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                        Text("Avisar quando restar", style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextPrimary)
                        FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            QuotaAlerts.thresholds.forEach { threshold ->
                                val selected = threshold in settings.thresholds
                                FilterChip(
                                    selected = selected,
                                    enabled = settings.enabled && anyWindowEnabled,
                                    onClick = {
                                        store.update {
                                            it.copy(thresholds = if (selected) it.thresholds - threshold else it.thresholds + threshold)
                                        }
                                    },
                                    label = { Text("$threshold%") },
                                )
                            }
                        }
                        alertWarning?.let { warning ->
                            Text(
                                text = warning,
                                style = MaterialTheme.typography.bodySmall,
                                color = CompanionTokens.WarningAccent,
                                modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                            )
                        }
                    }
                }
            }

            item(key = "renewal") {
                SectionTitle("Renovação Semanal")
                GroupedCard {
                    SwitchRow("2 dias antes", null, settings.renewal48h, settings.enabled) { on ->
                        store.update { it.copy(renewal48h = on) }
                    }
                    GroupItemDivider()
                    SwitchRow("1 dia antes", null, settings.renewal24h, settings.enabled) { on ->
                        store.update { it.copy(renewal24h = on) }
                    }
                }
            }

            if (shownProviders.size > 1) {
                item(key = "order") {
                    SectionTitle("Ordem dos Provedores")
                    GroupedCard {
                        shownProviders.forEachIndexed { index, provider ->
                            if (index > 0) GroupItemDivider()
                            val visual = resolveProviderVisual(provider.name)
                            Row(
                                modifier =
                                    Modifier
                                        .fillMaxWidth()
                                        .heightIn(min = CompanionTokens.MinTouchTarget)
                                        .padding(start = 16.dp, end = 4.dp),
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Text("${index + 1}", style = MaterialTheme.typography.bodyLarge, color = CompanionTokens.TextSecondary, modifier = Modifier.width(24.dp))
                                Text(visual.displayName, style = MaterialTheme.typography.bodyLarge, color = visual.accentColor, modifier = Modifier.weight(1f))
                                IconButton(onClick = { app.providerOrder.save(ProviderOrder.move(shownProviders, provider, -1, savedOrder)) }, enabled = index > 0) {
                                    Icon(Icons.Filled.KeyboardArrowUp, contentDescription = "Subir ${visual.displayName}")
                                }
                                IconButton(onClick = { app.providerOrder.save(ProviderOrder.move(shownProviders, provider, 1, savedOrder)) }, enabled = index < shownProviders.lastIndex) {
                                    Icon(Icons.Filled.KeyboardArrowDown, contentDescription = "Descer ${visual.displayName}")
                                }
                            }
                        }
                    }
                }
            }

            item(key = "footnote") {
                Text(
                    "O app confere as cotas a cada 30 minutos, mesmo fechado. Os avisos valem para cada conta separadamente.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.padding(horizontal = 4.dp),
                )
            }
        }
    }
}

@Composable
internal fun NotificationPermissionCard(
    allowed: Boolean,
    testResult: TestNotificationResult?,
    onSendTest: () -> Unit,
    onRequestPermission: () -> Unit,
    onOpenSystemSettings: () -> Unit,
) {
    GroupedCard {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Text(
                if (allowed) "Notificações permitidas" else "Notificações bloqueadas",
                style = MaterialTheme.typography.titleMedium,
                color = if (allowed) CompanionTokens.ConnectedAccent else CompanionTokens.WarningAccent,
            )
            Text(
                if (allowed) {
                    "O Android deixa o OpenUsage avisar sobre as suas cotas."
                } else {
                    "Sem essa permissão o OpenUsage não consegue mostrar nenhum alerta."
                },
                style = MaterialTheme.typography.bodyMedium,
                color = CompanionTokens.TextSecondary,
            )
            if (allowed) {
                OutlinedButton(onClick = onSendTest) { Text("Enviar Notificação de Teste") }
            } else {
                Button(onClick = onRequestPermission) { Text("Permitir Notificações") }
            }
            when (testResult) {
                TestNotificationResult.Sent -> {
                    Text(
                        "Notificação de teste enviada. Se o aviso não aparecer, verifique o modo Não Perturbe ou o volume de notificações.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.ConnectedAccent,
                        modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    )
                }
                TestNotificationResult.Blocked -> {
                    Text(
                        "O Android bloqueou o envio da notificação de teste. Verifique se as notificações e o canal de alertas estão ativados.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.WarningAccent,
                        modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    )
                    TextButton(onClick = onOpenSystemSettings) {
                        Text("Abrir configurações de notificação")
                    }
                }
                TestNotificationResult.SecurityFailure -> {
                    Text(
                        "Não foi possível enviar a notificação de teste porque o Android negou a permissão. Abra as configurações para liberar os alertas.",
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.DestructiveAccent,
                        modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                    )
                    TextButton(onClick = onOpenSystemSettings) {
                        Text("Abrir configurações de notificação")
                    }
                }
                null -> Unit
            }
        }
    }
}

@Composable
private fun SectionTitle(text: String) {
    Text(
        text,
        style = MaterialTheme.typography.titleMedium,
        color = CompanionTokens.TextSecondary,
        modifier = Modifier.padding(start = 4.dp, bottom = 8.dp),
    )
}

@Composable
internal fun SwitchRow(
    title: String,
    subtitle: String?,
    checked: Boolean,
    enabled: Boolean = true,
    onChange: (Boolean) -> Unit,
) {
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .heightIn(min = CompanionTokens.MinTouchTarget)
                .toggleable(
                    value = checked,
                    enabled = enabled,
                    role = Role.Switch,
                    onValueChange = onChange,
                ).padding(horizontal = 16.dp, vertical = 10.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween,
    ) {
        Column(Modifier.weight(1f).padding(end = 12.dp)) {
            Text(
                title,
                style = MaterialTheme.typography.bodyLarge,
                color = if (enabled) CompanionTokens.TextPrimary else CompanionTokens.TextSecondary,
            )
            subtitle?.let { Text(it, style = MaterialTheme.typography.bodySmall, color = CompanionTokens.TextSecondary) }
        }
        Switch(checked = checked, onCheckedChange = null, enabled = enabled)
    }
}

private fun hasPostPermission(context: android.content.Context): Boolean =
    Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
        androidx.core.content.ContextCompat.checkSelfPermission(
            context,
            Manifest.permission.POST_NOTIFICATIONS,
        ) == android.content.pm.PackageManager.PERMISSION_GRANTED
