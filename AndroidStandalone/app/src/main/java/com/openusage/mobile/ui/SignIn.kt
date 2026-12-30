package com.openusage.mobile.ui

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.os.Bundle
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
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
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.window.DialogProperties
import androidx.core.net.toUri
import com.openusage.mobile.core.Provider
import com.openusage.ui.CompanionTokens
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ProviderPicker(
    onPick: (Provider) -> Unit,
    onDismiss: () -> Unit,
    connectedCounts: Map<Provider, Int> = emptyMap(),
) {
    val palette = LocalMobilePalette.current
    val sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = sheetState,
        containerColor = palette.card,
        shape = RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp),
    ) {
        Column(
            modifier =
                Modifier
                    .fillMaxWidth()
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 20.dp)
                    .padding(bottom = 24.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(
                    text = "Adicionar conta",
                    style = MaterialTheme.typography.titleMedium.copy(fontSize = 20.sp),
                    color = palette.textPrimary,
                )
                Text(
                    text = "Conecte quantas contas quiser. O login fica criptografado neste aparelho.",
                    style = MaterialTheme.typography.bodySmall,
                    color = palette.textSecondary,
                )
            }
            Spacer(Modifier.height(2.dp))
            Provider.entries.forEach { provider ->
                val accent = palette.providerAccent(provider)
                val connected = connectedCounts[provider] ?: 0
                Surface(
                    shape = RoundedCornerShape(16.dp),
                    color = palette.cardRaised,
                    border = BorderStroke(1.dp, palette.border),
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .heightIn(min = CompanionTokens.MinTouchTarget)
                            .clickable(role = Role.Button) { onPick(provider) },
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
                        horizontalArrangement = Arrangement.spacedBy(12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        ProviderBadgeIcon(
                            provider = provider,
                            accent = accent,
                            size = 40.dp,
                            cornerRadius = 12.dp,
                            iconPadding = 8.dp,
                        )
                        Column(
                            modifier = Modifier.weight(1f),
                            verticalArrangement = Arrangement.spacedBy(2.dp),
                        ) {
                            Row(
                                verticalAlignment = Alignment.CenterVertically,
                                horizontalArrangement = Arrangement.spacedBy(8.dp),
                            ) {
                                Text(
                                    text = provider.displayName,
                                    style = MaterialTheme.typography.titleMedium.copy(fontSize = 15.sp),
                                    color = palette.textPrimary,
                                )
                                if (connected > 0) {
                                    Surface(
                                        shape = RoundedCornerShape(6.dp),
                                        color = accent.copy(alpha = 0.16f),
                                    ) {
                                        Text(
                                            text = "$connected ${if (connected == 1) "conta" else "contas"}",
                                            style = MaterialTheme.typography.labelSmall.copy(fontSize = 10.sp, fontWeight = FontWeight.SemiBold),
                                            color = accent,
                                            modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp),
                                        )
                                    }
                                }
                            }
                            Text(
                                text = signInHint(provider),
                                style = MaterialTheme.typography.bodySmall,
                                color = palette.textSecondary,
                            )
                        }
                        Text(
                            text = "›",
                            style = MaterialTheme.typography.titleMedium,
                            color = palette.textSecondary,
                        )
                    }
                }
            }
            TextButton(
                onClick = onDismiss,
                modifier = Modifier.fillMaxWidth(),
            ) {
                Text("Cancelar", color = palette.textSecondary)
            }
        }
    }
}

/**
 * Claude's "Continue with Google" opens a popup that must report back to the page that opened it. Firefox puts that
 * popup in a second Custom Tab, where the report is lost and the page never signs in, so Claude gets a normal tab.
 */
internal fun usesCustomTab(provider: Provider): Boolean = provider != Provider.CLAUDE

internal fun browserIntent(
    url: String,
    browser: String,
    customTab: Boolean,
): Intent =
    Intent(Intent.ACTION_VIEW, url.toUri()).addCategory(Intent.CATEGORY_BROWSABLE).setPackage(browser).apply {
        if (customTab) {
            // Browsers supporting Custom Tabs keep the authorization page in the app's task.
            putExtras(Bundle().apply { putBinder("android.support.customtabs.extra.SESSION", null) })
        } else {
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
    }

private fun openInBrowser(
    context: Context,
    url: String,
    customTab: Boolean,
) {
    val manager = context.packageManager
    val browsers =
        manager
            .queryIntentActivities(
                Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_APP_BROWSER),
                0,
            ).map { it.activityInfo.packageName }
            .distinct()
    val links =
        browsers.mapNotNull { browser ->
            browserIntent(url, browser, customTab).takeIf { it.resolveActivity(manager) != null }
        }
    val preferred =
        manager
            .resolveActivity(
                Intent(Intent.ACTION_VIEW, "https://example.org/".toUri()),
                android.content.pm.PackageManager.MATCH_DEFAULT_ONLY,
            )?.activityInfo
            ?.packageName
    val target =
        links.firstOrNull { it.`package` == preferred } ?: when (links.size) {
            0 -> null
            1 -> links.first()
            else ->
                Intent.createChooser(links.first(), "Escolha o navegador").apply {
                    putExtra(Intent.EXTRA_INITIAL_INTENTS, links.drop(1).toTypedArray())
                }
        }
    if (target != null) {
        try {
            context.startActivity(target)
            return
        } catch (_: ActivityNotFoundException) {
            // The selected browser was removed or disabled.
        }
    }
    android.widget.Toast
        .makeText(context, "Ative um navegador para entrar.", android.widget.Toast.LENGTH_LONG)
        .show()
}

@Composable
fun SignInDialog(
    state: SignInState,
    onPaste: (String) -> Unit,
    onUseDeviceCode: (Provider) -> Unit,
    onRetry: (Provider) -> Unit,
    onCancel: () -> Unit,
    openUrl: ((String) -> Unit)? = null,
    onUseBrowser: (() -> Unit)? = null,
) {
    val palette = LocalMobilePalette.current
    val context = LocalContext.current
    val provider =
        when (state) {
            is SignInState.Browser -> state.provider
            is SignInState.Device -> state.provider
            is SignInState.Working -> state.provider
            is SignInState.Failed -> state.provider
            SignInState.Idle -> return
        }
    val open: (String) -> Unit = openUrl ?: { openInBrowser(context, it, usesCustomTab(provider)) }
    AlertDialog(
        shape = RoundedCornerShape(CompanionTokens.GroupCornerRadiusLarge),
        containerColor = palette.card,
        onDismissRequest = onCancel,
        properties =
            DialogProperties(
                // Back is how people return from the browser; one press too many must not discard the sign-in.
                dismissOnBackPress = state is SignInState.Failed,
                dismissOnClickOutside = state is SignInState.Failed,
            ),
        title = {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                ProviderBadgeIcon(
                    provider = provider,
                    accent = palette.providerAccent(provider),
                    size = 32.dp,
                    cornerRadius = 10.dp,
                    iconPadding = 6.dp,
                )
                Text("Entrar em ${provider.displayName}", color = palette.textPrimary)
            }
        },
        text = {
            Column {
                SignInContent(
                    state = state,
                    onPaste = onPaste,
                    onUseDeviceCode = onUseDeviceCode,
                    open = open,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (provider == Provider.CODEX &&
                    onUseBrowser != null &&
                    (state is SignInState.Device || state is SignInState.Failed)
                ) {
                    TextButton(onClick = onUseBrowser) { Text("Entrar pelo navegador sem código") }
                }
            }
        },
        confirmButton = {
            if (state is SignInState.Failed) TextButton(onClick = { onRetry(provider) }) { Text("Tentar de novo") }
        },
        dismissButton = {
            TextButton(onClick = onCancel) { Text(if (state is SignInState.Failed) "Fechar" else "Cancelar") }
        },
    )
}

/** The body of the sign-in dialog for one step. */
@Composable
fun SignInContent(
    state: SignInState,
    onPaste: (String) -> Unit,
    onUseDeviceCode: (Provider) -> Unit,
    open: (String) -> Unit,
    modifier: Modifier = Modifier,
) {
    val context = LocalContext.current
    Column(
        modifier = modifier.verticalScroll(rememberScrollState()),
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        when (state) {
            is SignInState.Browser -> BrowserStep(state, open, onPaste, onUseDeviceCode)
            is SignInState.Device -> DeviceStep(state, context, open)
            is SignInState.Working -> {
                Row(
                    modifier =
                        Modifier
                            .fillMaxWidth()
                            .semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite },
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    CircularProgressIndicator(
                        modifier = Modifier.size(24.dp),
                        strokeWidth = 2.5.dp,
                    )
                    Text("Concluindo o login…")
                }
                Text(
                    "Para interromper o login, use Cancelar.",
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            is SignInState.Failed -> Text(state.message, color = MaterialTheme.colorScheme.error)
            SignInState.Idle -> Unit
        }
    }
}

@Composable
private fun BrowserStep(
    state: SignInState.Browser,
    open: (String) -> Unit,
    onPaste: (String) -> Unit,
    onUseDeviceCode: (Provider) -> Unit,
) {
    LaunchedEffect(state.url) { if (!state.restored) open(state.url) }
    var pasted by remember(state.url) { mutableStateOf("") }
    Text(
        "Se o Firefox sugerir outro aplicativo, escolha “Permanecer no Firefox”. Após autorizar, volte ao OpenUsage Mobile.",
    )
    Button(onClick = { open(state.url) }, modifier = Modifier.fillMaxWidth()) { Text("Abrir navegador de novo") }
    Spacer(Modifier.height(4.dp))
    Text(
        "Se a página ficar carregando depois de autorizar, volte ao app. Se o login não concluir, copie o código que a página mostrar, ou o endereço inteiro da barra, e cole aqui.",
        style = MaterialTheme.typography.bodySmall,
    )
    OutlinedTextField(
        value = pasted,
        onValueChange = { pasted = it },
        label = { Text("Código ou endereço") },
        singleLine = true,
        isError = state.pasteError != null,
        supportingText = state.pasteError?.let { { Text(it) } },
        modifier = Modifier.fillMaxWidth(),
    )
    OutlinedButton(onClick = { onPaste(pasted) }, enabled = pasted.isNotBlank(), modifier = Modifier.fillMaxWidth()) {
        Text("Usar este código")
    }
    if (state.canUseDeviceCode) {
        TextButton(onClick = { onUseDeviceCode(state.provider) }) { Text("Entrar com código de dispositivo") }
    }
}

@Composable
private fun DeviceStep(
    state: SignInState.Device,
    context: Context,
    open: (String) -> Unit,
) {
    val palette = LocalMobilePalette.current
    val accent = palette.providerAccent(state.provider)
    var copiedTick by remember(state.userCode) { mutableIntStateOf(0) }
    var showCopied by remember(state.userCode) { mutableStateOf(false) }
    LaunchedEffect(state.userCode, copiedTick) {
        if (copiedTick > 0) {
            delay(3_000L)
            showCopied = false
        }
    }
    val copyCode = {
        val clipboard = context.getSystemService(ClipboardManager::class.java)
        clipboard?.setPrimaryClip(ClipData.newPlainText("Código", state.userCode))
        showCopied = true
        copiedTick += 1
    }

    Text("Abra a página abaixo, entre na sua conta e digite este código:")
    Surface(
        shape = RoundedCornerShape(16.dp),
        color = palette.cardRaised,
        border = BorderStroke(1.dp, accent.copy(alpha = 0.4f)),
        modifier = Modifier.fillMaxWidth(),
    ) {
        SelectionContainer {
            Text(
                text = state.userCode,
                fontFamily = FontFamily.Monospace,
                fontWeight = FontWeight.Bold,
                fontSize = 26.sp,
                letterSpacing = 2.sp,
                textAlign = TextAlign.Center,
                color = palette.textPrimary,
                modifier = Modifier.fillMaxWidth().padding(vertical = 14.dp, horizontal = 12.dp),
            )
        }
    }
    Button(
        onClick = {
            copyCode()
            open(state.url)
        },
        modifier = Modifier.fillMaxWidth(),
    ) { Text("Copiar código e abrir página") }
    OutlinedButton(
        onClick = copyCode,
        modifier = Modifier.fillMaxWidth(),
    ) { Text("Copiar código") }
    if (showCopied) {
        Text(
            "Código copiado",
            style = MaterialTheme.typography.bodySmall,
            color = palette.success,
            modifier = Modifier.semantics { liveRegion = LiveRegionMode.Polite },
        )
    }
    Text(state.url, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    Text(
        "Após aprovar, volte ao OpenUsage Mobile pelo botão Voltar do Android.",
        style = MaterialTheme.typography.bodySmall,
    )
}
