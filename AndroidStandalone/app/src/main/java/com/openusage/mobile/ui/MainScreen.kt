package com.openusage.mobile.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Add
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExtendedFloatingActionButton
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.openusage.mobile.core.Account
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MainScreen(viewModel: MainViewModel) {
    val accounts by viewModel.accounts.collectAsStateWithLifecycle()
    val refreshing by viewModel.refreshing.collectAsStateWithLifecycle()
    val signIn by viewModel.signIn.collectAsStateWithLifecycle()
    var choosingProvider by remember { mutableStateOf(false) }
    var removing by remember { mutableStateOf<Account?>(null) }
    val now by produceState(System.currentTimeMillis()) {
        while (true) {
            delay(30_000)
            value = System.currentTimeMillis()
        }
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text("OpenUsage") },
                actions = {
                    if (refreshing) {
                        CircularProgressIndicator(Modifier.padding(12.dp).height(24.dp), strokeWidth = 2.dp)
                    } else if (accounts.isNotEmpty()) {
                        IconButton(onClick = viewModel::refreshAll) { Icon(Icons.Filled.Refresh, "Atualizar tudo") }
                    }
                },
            )
        },
        floatingActionButton = {
            if (accounts.isNotEmpty()) {
                ExtendedFloatingActionButton(
                    onClick = { choosingProvider = true },
                    icon = { Icon(Icons.Filled.Add, null) },
                    text = { Text("Adicionar conta") },
                )
            }
        },
    ) { padding ->
        if (accounts.isEmpty()) {
            EmptyState(Modifier.padding(padding)) { choosingProvider = true }
        } else {
            LazyColumn(
                contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = padding.calculateTopPadding() + 8.dp, bottom = 96.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                items(accounts, key = { it.id }) { account ->
                    AccountCard(
                        account = account,
                        now = now,
                        onRefresh = { viewModel.refresh(account) },
                        onRemove = { removing = account },
                    )
                }
            }
        }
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
            onRetry = viewModel::startSignIn,
            onCancel = viewModel::cancelSignIn,
        )
    }
}

@Composable
private fun EmptyState(modifier: Modifier, onAdd: () -> Unit) {
    Box(modifier.fillMaxSize().padding(32.dp), contentAlignment = Alignment.Center) {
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
