package com.openusage.mobile.ui

import android.content.ActivityNotFoundException
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Bundle
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.openusage.mobile.core.Provider
import com.openusage.ui.CompanionTokens
import com.openusage.ui.GroupItemDivider
import com.openusage.ui.resolveProviderVisual

@Composable
fun ProviderPicker(onPick: (Provider) -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        shape = RoundedCornerShape(CompanionTokens.GroupCornerRadius),
        containerColor = CompanionTokens.SurfaceGrouped,
        onDismissRequest = onDismiss,
        title = { Text("Adicionar conta") },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState())) {
                Provider.entries.forEachIndexed { index, provider ->
                    if (index > 0) GroupItemDivider()
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .heightIn(min = CompanionTokens.MinTouchTarget)
                            .clickable(role = Role.Button) { onPick(provider) }
                            .padding(vertical = 12.dp),
                    ) {
                        Text(provider.displayName, style = MaterialTheme.typography.titleMedium,
                            color = resolveProviderVisual(provider.name).accentColor)
                        Text(signInHint(provider), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        },
        confirmButton = {},
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancelar") } },
    )
}

private fun openInBrowser(context: Context, url: String) {
    val uri = Uri.parse(url)
    val manager = context.packageManager
    val browsers = manager.queryIntentActivities(
        Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_APP_BROWSER), 0,
    ).map { it.activityInfo.packageName }.distinct()
    val links = browsers.mapNotNull { browser ->
        Intent(Intent.ACTION_VIEW, uri).addCategory(Intent.CATEGORY_BROWSABLE)
            .setPackage(browser)
            // Browsers supporting Custom Tabs keep the authorization page in the app's task.
            .putExtras(Bundle().apply { putBinder("android.support.customtabs.extra.SESSION", null) })
            .takeIf { it.resolveActivity(manager) != null }
    }
    val preferred = manager.resolveActivity(
        Intent(Intent.ACTION_VIEW, Uri.parse("https://example.org/")),
        android.content.pm.PackageManager.MATCH_DEFAULT_ONLY,
    )?.activityInfo?.packageName
    val target = links.firstOrNull { it.`package` == preferred } ?: when (links.size) {
        0 -> null
        1 -> links.first()
        else -> Intent.createChooser(links.first(), "Escolha o navegador").apply {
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
    android.widget.Toast.makeText(context, "Ative um navegador para entrar.", android.widget.Toast.LENGTH_LONG).show()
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
    val context = LocalContext.current
    val open: (String) -> Unit = openUrl ?: { openInBrowser(context, it) }
    val provider = when (state) {
        is SignInState.Browser -> state.provider
        is SignInState.Device -> state.provider
        is SignInState.Working -> state.provider
        is SignInState.Failed -> state.provider
        SignInState.Idle -> return
    }
    AlertDialog(
        shape = RoundedCornerShape(CompanionTokens.GroupCornerRadius),
        containerColor = CompanionTokens.SurfaceGrouped,
        onDismissRequest = {},
        title = { Text("Entrar em ${provider.displayName}") },
        text = {
            Column {
                SignInContent(
                    state = state,
                    onPaste = onPaste,
                    onUseDeviceCode = onUseDeviceCode,
                    open = open,
                    modifier = Modifier.weight(1f, fill = false),
                )
                if (provider == Provider.CODEX && onUseBrowser != null &&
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
                CircularProgressIndicator()
                Text("Concluindo o login…")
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
    LaunchedEffect(state.url) { open(state.url) }
    var pasted by remember(state.url) { mutableStateOf("") }
    Text("Se o Firefox sugerir outro aplicativo, escolha “Permanecer no Firefox”. Após autorizar, volte ao OpenUsage Mobile.")
    Button(onClick = { open(state.url) }, modifier = Modifier.fillMaxWidth()) { Text("Abrir navegador de novo") }
    Spacer(Modifier.height(4.dp))
    Text(
        "Se o navegador não voltar ao app, copie o código que a página mostrar, ou o endereço inteiro da barra, e cole aqui.",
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
private fun DeviceStep(state: SignInState.Device, context: Context, open: (String) -> Unit) {
    Text("Abra a página abaixo, entre na sua conta e digite este código:")
    SelectionContainer {
        Text(
            state.userCode,
            fontFamily = FontFamily.Monospace,
            fontWeight = FontWeight.Bold,
            fontSize = 28.sp,
            modifier = Modifier.fillMaxWidth(),
        )
    }
    Button(
        onClick = {
            val clipboard = context.getSystemService(ClipboardManager::class.java)
            clipboard?.setPrimaryClip(ClipData.newPlainText("Código", state.userCode))
            open(state.url)
        },
        modifier = Modifier.fillMaxWidth(),
    ) { Text("Copiar código e abrir página") }
    Text(state.url, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
    Text("Após aprovar, volte ao OpenUsage Mobile pelo botão Voltar do Android.", style = MaterialTheme.typography.bodySmall)
}
