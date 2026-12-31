package com.openusage.mobile.ui

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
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
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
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
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.ProviderOrder
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.GroupedCard
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(
    viewModel: MainViewModel,
    clock: () -> Long = System::currentTimeMillis,
) {
    val palette = LocalMobilePalette.current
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
    var selectedProviderName by rememberSaveable { mutableStateOf<String?>(null) }
    var attentionOnly by rememberSaveable { mutableStateOf(false) }
    val selectedProvider =
        selectedProviderName?.let { name -> Provider.entries.firstOrNull { it.name == name } }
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
    val orderedProviders = ProviderOrder.apply(accounts.map { it.provider }, savedOrder)
    val attentionCount = accounts.count { it.needsAttention() }
    val effectiveSelectedProvider = selectedProvider?.takeIf { it in orderedProviders }
    val effectiveAttentionOnly = attentionOnly && attentionCount > 0
    LaunchedEffect(orderedProviders, selectedProviderName) {
        if (selectedProviderName != null && effectiveSelectedProvider == null) {
            selectedProviderName = null
        }
    }
    LaunchedEffect(attentionCount) {
        if (attentionCount == 0 && attentionOnly) {
            attentionOnly = false
        }
    }
    val dashboardHealth = accounts.dashboardHealth(loadError)
    val toggleAttentionOnly = {
        val next = !effectiveAttentionOnly
        attentionOnly = next
        if (next) {
            selectedProviderName = null
        }
    }
    val selectProvider: (Provider?) -> Unit = { provider ->
        selectedProviderName = provider?.name
        attentionOnly = false
    }
    val latestUpdatedMillis = accounts.mapNotNull { it.lastUpdatedMillis }.maxOrNull()
    val syncLabel =
        if (accounts.isNotEmpty() && latestUpdatedMillis != null) {
            updatedText(latestUpdatedMillis, now)
        } else {
            null
        }

    Scaffold(
        containerColor = palette.background,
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
                        bottom = padding.calculateBottomPadding() + 28.dp,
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
                        syncLabel = syncLabel,
                        health = dashboardHealth,
                        hasLoadError = loadError != null,
                    )
                }

                if (accounts.isNotEmpty()) {
                    item(key = "summary-strip") {
                        HealthSummaryStrip(
                            accounts = accounts,
                            attentionOnly = effectiveAttentionOnly,
                            onToggleAttentionOnly = toggleAttentionOnly,
                        )
                    }
                }

                if (accounts.isNotEmpty() && !notificationsAllowed) {
                    item(key = "notifications-blocked") {
                        NotificationsBlockedBanner(onClick = { showingSettings = true })
                    }
                }

                if (orderedProviders.size > 1) {
                    item(key = "provider-filters") {
                        ProviderFilterRow(
                            providers = orderedProviders,
                            accounts = accounts,
                            selectedProvider = effectiveSelectedProvider,
                            onSelect = selectProvider,
                            attentionOnly = effectiveAttentionOnly,
                            onToggleAttentionOnly = toggleAttentionOnly,
                        )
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
                                color = palette.accent,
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

                val visibleAccounts =
                    if (effectiveAttentionOnly) {
                        accounts.filter { it.needsAttention() }
                    } else {
                        accounts
                    }
                val byProvider = visibleAccounts.groupBy { it.provider }
                val visibleProviders =
                    effectiveSelectedProvider?.let { listOf(it) } ?: orderedProviders
                visibleProviders.forEach { provider ->
                    val providerAccounts = byProvider[provider].orEmpty()
                    if (providerAccounts.isEmpty()) return@forEach
                    val hasCritical = providerAccounts.any { it.isCritical() }
                    item(key = "provider-${provider.name}") {
                        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            ProviderGroupHeader(
                                provider = provider,
                                providerAccounts = providerAccounts,
                            )
                            GroupedCard(
                                containerColor = palette.card,
                                cornerRadius = CompanionTokens.GroupCornerRadiusLarge,
                                border =
                                    BorderStroke(
                                        width = 1.dp,
                                        color = if (hasCritical) palette.danger.copy(alpha = 0.32f) else palette.border,
                                    ),
                            ) {
                                providerAccounts.forEachIndexed { index, account ->
                                    if (index > 0) {
                                        GroupItemDivider(
                                            color = palette.divider,
                                            horizontalInset = 16.dp,
                                            endInset = 16.dp,
                                        )
                                    }
                                    AccountCard(
                                        account = account,
                                        now = now,
                                        onRefresh = { viewModel.refresh(account) },
                                        onReauthenticate = { viewModel.reauthenticate(account) },
                                        onRemove = { removing = account },
                                        isRefreshing = account.id in refreshingAccountIds,
                                        ordinal = if (providerAccounts.size > 1) index + 1 else null,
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
            containerColor = palette.card,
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
            connectedCounts = accounts.groupingBy { it.provider }.eachCount(),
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
