package com.openusage.mobile.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.MoreVert
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Card
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.Metric

@Composable
fun AccountCard(account: Account, now: Long, onRefresh: () -> Unit, onRemove: () -> Unit) {
    var menu by remember { mutableStateOf(false) }
    Card(Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp)) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Column(Modifier.weight(1f)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Text(account.provider.displayName, style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.SemiBold)
                        account.lastSnapshot?.plan?.let {
                            Spacer(Modifier.width(8.dp))
                            Surface(color = MaterialTheme.colorScheme.secondaryContainer, shape = MaterialTheme.shapes.small) {
                                Text(it, style = MaterialTheme.typography.labelSmall, modifier = Modifier.padding(horizontal = 6.dp, vertical = 2.dp))
                            }
                        }
                    }
                    Text(
                        account.label,
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                    )
                }
                IconButton(onClick = { menu = true }) { Icon(Icons.Filled.MoreVert, "Opções da conta") }
                DropdownMenu(expanded = menu, onDismissRequest = { menu = false }) {
                    DropdownMenuItem(text = { Text("Atualizar") }, onClick = { menu = false; onRefresh() })
                    DropdownMenuItem(text = { Text("Remover conta") }, onClick = { menu = false; onRemove() })
                }
            }
            account.lastError?.let {
                Spacer(Modifier.height(8.dp))
                Text(it, style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.error)
            }
            val metrics = account.lastSnapshot?.metrics.orEmpty()
            if (metrics.isNotEmpty()) {
                Spacer(Modifier.height(12.dp))
                Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
                    metrics.forEach { MetricRow(it, now) }
                }
            }
            Spacer(Modifier.height(12.dp))
            Text(
                updatedText(account.lastUpdatedMillis, now),
                style = MaterialTheme.typography.labelSmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
    }
}

@Composable
private fun MetricRow(metric: Metric, now: Long) {
    Column {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(metricLabel(metric.label), style = MaterialTheme.typography.bodyMedium, modifier = Modifier.weight(1f))
            Text(metricValue(metric), style = MaterialTheme.typography.bodyMedium, fontWeight = FontWeight.Medium)
        }
        metric.percent?.let { percent ->
            Spacer(Modifier.height(4.dp))
            val color = when {
                percent >= 90 -> MaterialTheme.colorScheme.error
                percent >= 70 -> MaterialTheme.colorScheme.tertiary
                else -> MaterialTheme.colorScheme.primary
            }
            LinearProgressIndicator(
                progress = { (percent / 100).toFloat() },
                modifier = Modifier.fillMaxWidth(),
                color = color,
                drawStopIndicator = {},
            )
        }
        resetText(metric.resetsAtMillis, now)?.let {
            Spacer(Modifier.height(2.dp))
            Text(it, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

@Composable
fun RemoveDialog(account: Account, onConfirm: () -> Unit, onDismiss: () -> Unit) {
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text("Remover conta?") },
        text = { Text("O login de ${account.provider.displayName} (${account.label}) será apagado deste aparelho.") },
        confirmButton = { TextButton(onClick = onConfirm) { Text("Remover") } },
        dismissButton = { TextButton(onClick = onDismiss) { Text("Cancelar") } },
    )
}
