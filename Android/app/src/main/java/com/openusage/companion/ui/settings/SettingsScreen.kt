package com.openusage.companion.ui.settings

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.dp
import com.openusage.companion.data.CompanionUiState
import com.openusage.companion.data.SimulationScenario
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.components.GroupItemDivider
import com.openusage.companion.ui.components.GroupedCard
import com.openusage.companion.ui.components.TopBackAction
import com.openusage.companion.ui.theme.CompanionTokens

@Composable
fun SettingsScreen(
    uiState: CompanionUiState,
    onBackToCotas: () -> Unit,
    onOpenPairing: () -> Unit,
    onOpenFavorites: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()

    LazyColumn(
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-settings"),
        contentPadding = PaddingValues(
            start = CompanionTokens.ScreenHorizontalPadding,
            end = CompanionTokens.ScreenHorizontalPadding,
            top = safePadding.calculateTopPadding() + 4.dp,
            bottom = safePadding.calculateBottomPadding() + 28.dp,
        ),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(key = "header") {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TopBackAction(parentLabel = "Cotas", onBack = onBackToCotas)
                Text(
                    text = "Ajustes",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Conexão privada via Tailscale e preferências locais.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "conn-title") {
            Text(
                text = "Conexão Tailscale",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "conn-card") {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 12.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Text(
                        text = when {
                            uiState.isPaired && uiState.demoMode -> "Host pareado (simulado)"
                            uiState.isPaired -> "Host pareado via Tailscale"
                            else -> "Não conectado"
                        },
                        style = MaterialTheme.typography.bodyLarge,
                        color = CompanionTokens.TextPrimary,
                    )
                    Text(
                        text = if (uiState.isPaired) {
                            uiState.hostUrl
                        } else {
                            "Nenhum PC pareado neste celular."
                        },
                        style = MaterialTheme.typography.bodySmall,
                        color = CompanionTokens.TextSecondary,
                    )
                }
                GroupItemDivider()
                SettingsNavRow(
                    title = "Conectar ao PC",
                    subtitle = "Endereço HTTPS da tailnet e código descartável",
                    onClick = onOpenPairing,
                    testTag = "nav-pairing",
                )
            }
        }

        item(key = "widget-title") {
            Text(
                text = "Widget 4 × 2",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "widget-card") {
            GroupedCard {
                SettingsNavRow(
                    title = "Favoritos do widget",
                    subtitle = "${uiState.favorites.size} de ${CompanionUiState.MAX_FAVORITES} selecionados",
                    onClick = onOpenFavorites,
                    testTag = "nav-favorites",
                )
            }
        }

        item(key = "sim-title") {
            Text(
                text = "Cenário simulado (M1)",
                style = MaterialTheme.typography.titleMedium,
                color = CompanionTokens.TextPrimary,
            )
        }

        item(key = "sim-card") {
            GroupedCard {
                SimulationScenario.entries.forEachIndexed { index, scenario ->
                    if (index > 0) {
                        GroupItemDivider()
                    }
                    val selected = uiState.isPaired && uiState.demoMode && uiState.activeScenario == scenario
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = 56.dp)
                            .clickable(role = Role.RadioButton) {
                                onEvent(CompanionEvent.SelectScenario(scenario))
                            }
                            .testTag("scenario-${scenario.name}")
                            .padding(horizontal = 16.dp, vertical = 10.dp),
                        horizontalArrangement = Arrangement.SpaceBetween,
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Text(
                            text = scenario.title,
                            style = MaterialTheme.typography.bodyMedium,
                            color = CompanionTokens.TextPrimary,
                            modifier = Modifier.weight(1f),
                        )
                        RadioButton(selected = selected, onClick = null)
                    }
                }
            }
        }

        item(key = "danger-card") {
            GroupedCard {
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .defaultMinSize(minHeight = 56.dp)
                        .clickable(role = Role.Button) {
                            onEvent(CompanionEvent.DisconnectAndWipe)
                        }
                        .testTag("btn-disconnect-wipe")
                        .padding(horizontal = 16.dp, vertical = 14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    Text(
                        text = "Desconectar e apagar dados locais",
                        style = MaterialTheme.typography.bodyLarge,
                        color = CompanionTokens.DestructiveAccent,
                    )
                }
            }
        }
    }
}

@Composable
fun PairingScreen(
    uiState: CompanionUiState,
    onBackToSettings: () -> Unit,
    onPairedSuccess: () -> Unit,
    onEvent: (CompanionEvent) -> Unit,
    modifier: Modifier = Modifier,
) {
    val safePadding = WindowInsets.safeDrawing.asPaddingValues()
    var hostInput by rememberSaveable {
        mutableStateOf(uiState.hostUrl.ifBlank { CompanionUiState.DEFAULT_SIMULATED_HOST })
    }
    var codeInput by rememberSaveable { mutableStateOf("849201") }

    LazyColumn(
        modifier = modifier
            .fillMaxSize()
            .background(CompanionTokens.Background)
            .testTag("screen-pairing"),
        contentPadding = PaddingValues(
            start = CompanionTokens.ScreenHorizontalPadding,
            end = CompanionTokens.ScreenHorizontalPadding,
            top = safePadding.calculateTopPadding() + 4.dp,
            bottom = safePadding.calculateBottomPadding() + 28.dp,
        ),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(key = "header") {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                TopBackAction(parentLabel = "Ajustes", onBack = onBackToSettings)
                Text(
                    text = "Conectar ao PC",
                    style = MaterialTheme.typography.displaySmall,
                    color = CompanionTokens.TextPrimary,
                )
                Text(
                    text = "Acesse seu OpenUsage pela rede Tailscale.",
                    style = MaterialTheme.typography.bodyMedium,
                    color = CompanionTokens.TextSecondary,
                )
            }
        }

        item(key = "form") {
            GroupedCard {
                Column(
                    modifier = Modifier.padding(16.dp),
                    verticalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    OutlinedTextField(
                        value = hostInput,
                        onValueChange = { hostInput = it },
                        label = { Text("Endereço do Windows") },
                        placeholder = { Text("https://seu-pc.sua-rede.ts.net") },
                        singleLine = true,
                        modifier = Modifier
                            .fillMaxWidth()
                            .testTag("input-host-url"),
                    )
                    OutlinedTextField(
                        value = codeInput,
                        onValueChange = { codeInput = it },
                        label = { Text("Código de pareamento") },
                        placeholder = { Text("Digite o código mostrado no PC") },
                        singleLine = true,
                        modifier = Modifier
                            .fillMaxWidth()
                            .testTag("input-pair-code"),
                    )
                    if (uiState.pairingError != null) {
                        Text(
                            text = uiState.pairingError,
                            style = MaterialTheme.typography.bodySmall,
                            color = CompanionTokens.WarningAccent,
                        )
                    }
                    Button(
                        onClick = {
                            onEvent(
                                CompanionEvent.SubmitPairing(
                                    hostUrl = hostInput,
                                    code = codeInput,
                                    onSuccess = onPairedSuccess,
                                ),
                            )
                        },
                        colors = ButtonDefaults.buttonColors(
                            containerColor = CompanionTokens.ActionAccent,
                            contentColor = CompanionTokens.Background,
                        ),
                        modifier = Modifier
                            .fillMaxWidth()
                            .defaultMinSize(minHeight = CompanionTokens.MinTouchTarget)
                            .testTag("btn-submit-pair"),
                    ) {
                        Text(
                            text = "Conectar",
                            style = MaterialTheme.typography.bodyLarge,
                        )
                    }
                }
            }
        }

        item(key = "steps") {
            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                Text(
                    text = "1. Abra OpenUsage no Windows.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "2. Em Ajustes, ative o compartilhamento.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "3. Gere o código e conecte seu Galaxy ao Tailscale.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                )
                Text(
                    text = "Nenhuma senha do Codex, Claude ou Google é enviada para o celular.",
                    style = MaterialTheme.typography.bodySmall,
                    color = CompanionTokens.TextSecondary,
                    modifier = Modifier.padding(top = 6.dp),
                )
            }
        }
    }
}

@Composable
private fun SettingsNavRow(
    title: String,
    subtitle: String,
    onClick: () -> Unit,
    testTag: String,
) {
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .defaultMinSize(minHeight = 60.dp)
            .clickable(role = Role.Button, onClick = onClick)
            .testTag(testTag)
            .padding(horizontal = 16.dp, vertical = 12.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Column(
            modifier = Modifier
                .weight(1f)
                .padding(end = 12.dp),
            verticalArrangement = Arrangement.spacedBy(2.dp),
        ) {
            Text(
                text = title,
                style = MaterialTheme.typography.bodyLarge,
                color = CompanionTokens.TextPrimary,
            )
            Text(
                text = subtitle,
                style = MaterialTheme.typography.bodySmall,
                color = CompanionTokens.TextSecondary,
            )
        }
        Text(
            text = "›",
            style = MaterialTheme.typography.titleMedium,
            color = CompanionTokens.TextSecondary,
            modifier = Modifier.clearAndSetSemantics {},
        )
    }
}
