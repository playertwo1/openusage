package com.openusage.mobile.ui

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTag
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import com.openusage.mobile.MobileApp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.ProviderOrder
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import com.openusage.ui.resolveProviderVisual
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(
    viewModel: MainViewModel,
    clock: () -> Long = System::currentTimeMillis,
) {
    val accounts by viewModel.accounts.collectAsStateWithLifecycle()
    val isLoaded by viewModel.isLoaded.collectAsStateWithLifecycle()
    val loadError by viewModel.loadError.collectAsStateWithLifecycle()
    val retryingLoad by viewModel.retryingLoad.collectAsStateWithLifecycle()
    val refreshing by viewModel.refreshing.collectAsStateWithLifecycle()
    val refreshingAccountIds by viewModel.refreshingAccountIds.collectAsStateWithLifecycle()
    val signIn by viewModel.signIn.collectAsStateWithLifecycle()
    var choosingProvider by remember { mutableStateOf(false) }
    var confirmOverwriteOnAdd by remember { mutableStateOf(false) }
    var removing by remember { mutableStateOf<Account?>(null) }
    var showingSettings by rememberSaveable { mutableStateOf(false) }
    val requestAddAccount = {
        if (loadError != null && accounts.isEmpty()) {
            confirmOverwriteOnAdd = true
        } else {
            choosingProvider = true
        }
    }
    val snackbarHostState = remember { SnackbarHostState() }
    LaunchedEffect(viewModel) {
        viewModel.userMessages.collect { message ->
            snackbarHostState.showSnackbar(message)
        }
    }
    NotificationPermissionRequest(hasAccounts = accounts.isNotEmpty())
    val app = LocalContext.current.applicationContext as? MobileApp
    val savedOrder by (
        app?.providerOrder?.order ?: remember {
            MutableStateFlow(emptyList<String>())
        }
    ).collectAsStateWithLifecycle()
    var notificationsAllowed by remember { mutableStateOf(app?.notifier?.systemAllows() ?: true) }
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { notificationsAllowed = app?.notifier?.systemAllows() ?: true }
    if (showingSettings) {
        SettingsScreen(onBack = {
            showingSettings = false
            notificationsAllowed = app?.notifier?.systemAllows() ?: true
        })
        return
    }
    val now by rememberStartedClockMillis(clock = clock)

    Scaffold(
        snackbarHost = { SnackbarHost(snackbarHostState) },
    ) { padding ->
        val content: @Composable () -> Unit = {
            LazyColumn(
                modifier = Modifier.fillMaxSize(),
                contentPadding =
                    PaddingValues(
                        start = 20.dp,
                        end = 20.dp,
                        top = padding.calculateTopPadding() + 8.dp,
                        bottom =
                            padding.calculateBottomPadding() + 28.dp,
                    ),
                verticalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                item(key = "header") {
                    MainHeader(
                        refreshing = refreshing,
                        hasAccounts = accounts.isNotEmpty(),
                        onRefreshAll = viewModel::refreshAll,
                        onAddAccount = requestAddAccount,
                        onOpenSettings = { showingSettings = true },
                    )
                }

                if (accounts.isNotEmpty() && !notificationsAllowed) {
                    item(key = "notifications-blocked") {
                        NotificationsBlockedBanner(onClick = { showingSettings = true })
                    }
                }

                if (!isLoaded) {
                    item(key = "loading") {
                        Box(
                            modifier = Modifier.fillMaxWidth().padding(vertical = 48.dp),
                            contentAlignment = Alignment.Center,
                        ) {
                            CircularProgressIndicator(
                                modifier = Modifier.semantics { contentDescription = "Carregando contas" },
                            )
                        }
                    }
                } else if (accounts.isEmpty() && loadError != null) {
                    item(key = "load-error") {
                        LoadErrorState(
                            modifier = Modifier.fillMaxWidth().padding(vertical = 32.dp),
                            loadError = loadError!!,
                            retrying = retryingLoad,
                            onRetry = viewModel::retryLoad,
                            onAddNewAccount = { confirmOverwriteOnAdd = true },
                        )
                    }
                } else if (accounts.isEmpty()) {
                    item(key = "empty") {
                        EmptyState(Modifier.fillMaxWidth().padding(vertical = 32.dp)) {
                            choosingProvider = true
                        }
                    }
                }

                val byProvider = accounts.groupBy { it.provider }
                ProviderOrder.apply(accounts.map { it.provider }, savedOrder).forEach { provider ->
                    val providerAccounts = byProvider.getValue(provider)
                    item(key = "provider-${provider.name}") {
                        val visual = resolveProviderVisual(provider.name)
                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Row(
                                modifier = Modifier.fillMaxWidth().padding(horizontal = 2.dp),
                                horizontalArrangement = Arrangement.SpaceBetween,
                                verticalAlignment = Alignment.CenterVertically,
                            ) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Box(
                                        Modifier
                                            .padding(end = 9.dp)
                                            .size(9.dp)
                                            .clip(CircleShape)
                                            .background(visual.accentColor),
                                    )
                                    Text(
                                        visual.displayName,
                                        style = MaterialTheme.typography.titleMedium,
                                        color = visual.accentColor,
                                    )
                                }
                                Text(
                                    "${providerAccounts.size} ${if (providerAccounts.size == 1) "conta" else "contas"}",
                                    style = MaterialTheme.typography.labelMedium,
                                    color = CompanionTokens.TextSecondary,
                                )
                            }
                            GroupedCard {
                                providerAccounts.forEachIndexed { index, account ->
                                    if (index > 0) GroupItemDivider()
                                    AccountCard(
                                        account = account,
                                        now = now,
                                        onRefresh = { viewModel.refresh(account) },
                                        onReauthenticate = { viewModel.reauthenticate(account) },
                                        onRemove = { removing = account },
                                        isRefreshing = account.id in refreshingAccountIds,
                                    )
                                }
                            }
                        }
                    }
                }
            }
        }
        if (accounts.isNotEmpty()) {
            PullToRefreshBox(
                isRefreshing = refreshing,
                onRefresh = viewModel::refreshAll,
                modifier = Modifier.fillMaxSize(),
            ) {
                content()
            }
        } else {
            content()
        }
    }

    if (confirmOverwriteOnAdd) {
        AlertDialog(
            onDismissRequest = { confirmOverwriteOnAdd = false },
            title = { Text("Substituir contas salvas?") },
            text = {
                Text(
                    "Adicionar uma nova conta agora vai substituir os dados salvos que não puderam ser lidos. " +
                        "Se quiser tentar recuperar suas contas antes, use Tentar novamente.",
                )
            },
            confirmButton = {
                TextButton(
                    onClick = {
                        confirmOverwriteOnAdd = false
                        choosingProvider = true
                    },
                ) {
                    Text("Continuar")
                }
            },
            dismissButton = {
                TextButton(onClick = { confirmOverwriteOnAdd = false }) {
                    Text("Cancelar")
                }
            },
        )
    }
    if (choosingProvider) {
        ProviderPicker(
            onPick = {
                choosingProvider = false
                viewModel.startSignIn(it)
            },
            onDismiss = { choosingProvider = false },
        )
    }
    removing?.let { account ->
        RemoveDialog(
            account = account,
            onConfirm = {
                viewModel.remove(account)
                removing = null
            },
            onDismiss = { removing = null },
        )
    }
    if (signIn != SignInState.Idle) {
        SignInDialog(
            state = signIn,
            onPaste = viewModel::submitPastedCode,
            onUseDeviceCode = viewModel::useDeviceCode,
            onRetry = viewModel::retrySignIn,
            onUseBrowser = viewModel::useBrowser,
            onCancel = viewModel::cancelSignIn,
        )
    }
}

@Composable
internal fun rememberStartedClockMillis(
    intervalMillis: Long = 30_000L,
    clock: () -> Long = System::currentTimeMillis,
): State<Long> {
    val lifecycleOwner = LocalLifecycleOwner.current
    return produceState(clock(), lifecycleOwner, intervalMillis, clock) {
        lifecycleOwner.lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            while (true) {
                value = clock()
                delay(intervalMillis)
            }
        }
    }
}

@Composable
internal fun MainHeader(
    refreshing: Boolean,
    hasAccounts: Boolean,
    onRefreshAll: () -> Unit,
    onAddAccount: () -> Unit,
    onOpenSettings: () -> Unit,
) {
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        Row(
            modifier = Modifier.fillMaxWidth(),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Text(
                "OpenUsage",
                style = MaterialTheme.typography.bodyMedium.copy(fontWeight = FontWeight.SemiBold),
                color = CompanionTokens.TextSecondary,
                modifier = Modifier.padding(vertical = 12.dp),
            )
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (refreshing) {
                    CircularProgressIndicator(
                        modifier =
                            Modifier
                                .padding(12.dp)
                                .size(24.dp)
                                .semantics { contentDescription = "Atualizando cotas" },
                        strokeWidth = 2.dp,
                    )
                } else if (hasAccounts) {
                    HeaderAction("Atualizar", Icons.Filled.Refresh, onRefreshAll)
                }
                HeaderAction("Adicionar", Icons.Filled.Add, onAddAccount)
                HeaderAction("Configurações", Icons.Filled.Settings, onOpenSettings)
            }
        }
        Text("Cotas", style = MaterialTheme.typography.displaySmall, color = CompanionTokens.TextPrimary)
        Text(
            "Acompanhe os limites das suas contas.",
            style = MaterialTheme.typography.bodyMedium,
            color = CompanionTokens.TextSecondary,
        )
    }
}

@Composable
internal fun NotificationsBlockedBanner(onClick: () -> Unit) {
    GroupedCard(
        Modifier
            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
            .clickable(role = Role.Button, onClick = onClick),
    ) {
        Row(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .padding(16.dp),
            horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Column(
                modifier = Modifier.weight(1f),
                verticalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Text(
                    "Notificações Bloqueadas",
                    style = MaterialTheme.typography.titleMedium,
                    color = CompanionTokens.WarningAccent,
                )
                Text(
                    "Toque para permitir os alertas de cota e de renovação semanal.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
            Text(
                text = "›",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextSecondary,
                modifier =
                    Modifier.clearAndSetSemantics {
                        testTag = "notifications-blocked-chevron"
                    },
            )
        }
    }
}

@Composable
private fun HeaderAction(
    label: String,
    icon: androidx.compose.ui.graphics.vector.ImageVector,
    onClick: () -> Unit,
) {
    androidx.compose.material3.IconButton(onClick = onClick) {
        Icon(icon, contentDescription = label, tint = CompanionTokens.ActionAccent)
    }
}

@Composable
private fun LoadErrorState(
    modifier: Modifier,
    loadError: String,
    retrying: Boolean,
    onRetry: () -> Unit,
    onAddNewAccount: () -> Unit,
) {
    Box(modifier.padding(16.dp), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(
                "Não foi possível carregar suas contas",
                style = MaterialTheme.typography.titleLarge,
                textAlign = TextAlign.Center,
            )
            Spacer(Modifier.height(8.dp))
            Text(
                loadError,
                color = MaterialTheme.colorScheme.error,
                style = MaterialTheme.typography.bodyMedium,
                textAlign = TextAlign.Center,
                modifier =
                    Modifier
                        .fillMaxWidth()
                        .semantics { liveRegion = LiveRegionMode.Polite },
            )
            Spacer(Modifier.height(24.dp))
            Button(
                onClick = onRetry,
                enabled = !retrying,
                modifier = Modifier.defaultMinSize(minHeight = CompanionTokens.MinTouchTarget),
            ) {
                Text(if (retrying) "Tentando novamente…" else "Tentar novamente")
            }
            Spacer(Modifier.height(12.dp))
            OutlinedButton(
                onClick = onAddNewAccount,
                modifier = Modifier.defaultMinSize(minHeight = CompanionTokens.MinTouchTarget),
            ) {
                Text("Adicionar conta")
            }
        }
    }
}

@Composable
private fun EmptyState(
    modifier: Modifier,
    onAdd: () -> Unit,
) {
    Box(modifier.padding(16.dp), contentAlignment = Alignment.Center) {
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text("Nenhuma conta ainda", style = MaterialTheme.typography.titleLarge)
            Spacer(Modifier.height(8.dp))
            Text(
                "Entre no ChatGPT, Claude, Antigravity ou Grok para acompanhar o uso. O app só lê o uso e guarda o login criptografado neste aparelho.",
                style = MaterialTheme.typography.bodyMedium,
                textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
                modifier = Modifier.fillMaxWidth(),
            )
            Spacer(Modifier.height(24.dp))
            Button(onClick = onAdd) { Text("Adicionar conta") }
        }
    }
}

/** Asks for notification permission (Android 13+) once per install, after the first account is added. */
@Composable
private fun NotificationPermissionRequest(hasAccounts: Boolean) {
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) return
    val context = LocalContext.current
    val store = (context.applicationContext as? MobileApp)?.notificationSettings ?: return
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}
    LaunchedEffect(hasAccounts) {
        val granted =
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) ==
                PackageManager.PERMISSION_GRANTED
        if (hasAccounts && !granted && !store.permissionPromptShown) {
            store.permissionPromptShown = true
            launcher.launch(Manifest.permission.POST_NOTIFICATIONS)
        }
    }
}
