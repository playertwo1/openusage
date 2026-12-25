package com.openusage.companion.ui.components

import android.app.Activity
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.ContextWrapper
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.core.app.ActivityCompat
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect

enum class PermissionStatus {
    Granted,
    NotRequested,
    RetryableDenied,
    PermanentlyDenied,
}

internal fun classifyPermissionDenial(
    rationaleBefore: Boolean?,
    rationaleAfter: Boolean?,
): PermissionStatus =
    when (rationaleAfter) {
        // When Activity is unavailable or Android still allows rationale, the prompt can be shown again.
        null, true -> PermissionStatus.RetryableDenied
        // After two denials (rationaleBefore == true -> rationaleAfter == false) or when the dialog
        // is already suppressed (rationaleBefore == false -> rationaleAfter == false), Android blocks
        // further runtime prompts and the user must recover via system settings.
        false ->
            if (rationaleBefore == null) {
                PermissionStatus.RetryableDenied
            } else {
                PermissionStatus.PermanentlyDenied
            }
    }

internal fun classifyPermissionsResult(
    requiredPermissions: List<String>,
    grants: Map<String, Boolean>,
    isPermissionGranted: (String) -> Boolean,
    rationaleBeforeByPermission: Map<String, Boolean?>,
    shouldShowRationaleAfter: (String) -> Boolean?,
): PermissionStatus {
    if (requiredPermissions.isEmpty()) return PermissionStatus.Granted

    val deniedPermissions =
        requiredPermissions.filter { perm ->
            grants[perm] != true && !isPermissionGranted(perm)
        }
    if (deniedPermissions.isEmpty()) return PermissionStatus.Granted

    val anyPermanentlyDenied =
        deniedPermissions.any { perm ->
            classifyPermissionDenial(
                rationaleBefore = rationaleBeforeByPermission[perm],
                rationaleAfter = shouldShowRationaleAfter(perm),
            ) == PermissionStatus.PermanentlyDenied
        }
    return if (anyPermanentlyDenied) {
        PermissionStatus.PermanentlyDenied
    } else {
        PermissionStatus.RetryableDenied
    }
}

internal fun Context.findActivity(): Activity? {
    var current: Context? = this
    while (current is ContextWrapper) {
        if (current is Activity) return current
        current = current.baseContext
    }
    return current as? Activity
}

fun buildAppDetailsSettingsIntent(packageName: String): Intent =
    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
        data = Uri.fromParts("package", packageName, null)
    }

fun buildAppNotificationSettingsIntent(packageName: String): Intent =
    Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS).apply {
        putExtra(Settings.EXTRA_APP_PACKAGE, packageName)
    }

fun resolveAppNotificationSettingsIntent(context: Context): Intent {
    val notificationIntent = buildAppNotificationSettingsIntent(context.packageName)
    return if (notificationIntent.resolveActivity(context.packageManager) != null) {
        notificationIntent
    } else {
        buildAppDetailsSettingsIntent(context.packageName)
    }
}

fun openAppDetailsSettings(context: Context): Boolean = launchSettingsIntent(context, buildAppDetailsSettingsIntent(context.packageName))

fun openAppNotificationSettings(context: Context): Boolean {
    val primaryIntent = resolveAppNotificationSettingsIntent(context)
    if (launchSettingsIntent(context, primaryIntent)) return true
    if (primaryIntent.action != Settings.ACTION_APPLICATION_DETAILS_SETTINGS) {
        return openAppDetailsSettings(context)
    }
    return false
}

private fun launchSettingsIntent(
    context: Context,
    intent: Intent,
): Boolean {
    val launchIntent =
        Intent(intent).apply {
            if (context.findActivity() == null) {
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
        }
    return try {
        context.startActivity(launchIntent)
        true
    } catch (_: ActivityNotFoundException) {
        false
    }
}

@Stable
class RuntimePermissionsState(
    private val statusProvider: () -> PermissionStatus,
    private val onRequest: () -> Unit,
    private val onOpenAppSettings: () -> Boolean,
    private val onOpenNotificationSettings: () -> Boolean,
    private val onRefresh: () -> Unit,
) {
    val status: PermissionStatus
        get() = statusProvider()

    val isGranted: Boolean
        get() = status == PermissionStatus.Granted

    val isPermanentlyDenied: Boolean
        get() = status == PermissionStatus.PermanentlyDenied

    fun request() = onRequest()

    fun openAppSettings(): Boolean = onOpenAppSettings()

    fun openNotificationSettings(): Boolean = onOpenNotificationSettings()

    fun refresh() = onRefresh()
}

@Composable
fun rememberRuntimePermissionState(
    permission: String,
    onGranted: () -> Unit = {},
    onResult: (PermissionStatus) -> Unit = {},
): RuntimePermissionsState =
    rememberRuntimePermissionsState(
        permissions = listOf(permission),
        onGranted = onGranted,
        onResult = onResult,
    )

@Composable
fun rememberRuntimePermissionsState(
    permissions: List<String>,
    onGranted: () -> Unit = {},
    onResult: (PermissionStatus) -> Unit = {},
): RuntimePermissionsState {
    val context = LocalContext.current
    val currentOnGranted by rememberUpdatedState(onGranted)
    val currentOnResult by rememberUpdatedState(onResult)

    fun isPermissionGranted(permission: String): Boolean = ContextCompat.checkSelfPermission(context, permission) == PackageManager.PERMISSION_GRANTED

    fun allPermissionsGranted(): Boolean = permissions.all(::isPermissionGranted)

    var status by remember(permissions) {
        mutableStateOf(
            if (allPermissionsGranted()) PermissionStatus.Granted else PermissionStatus.NotRequested,
        )
    }
    var rationaleBeforeByPermission by remember(permissions) {
        mutableStateOf<Map<String, Boolean?>>(emptyMap())
    }
    var pendingSettingsReturn by remember(permissions) {
        mutableStateOf(false)
    }

    val singleLauncher =
        rememberLauncherForActivityResult(
            contract = ActivityResultContracts.RequestPermission(),
        ) { granted ->
            val permission = permissions.firstOrNull() ?: return@rememberLauncherForActivityResult
            val activity = context.findActivity()
            val outcome =
                classifyPermissionsResult(
                    requiredPermissions = permissions,
                    grants = mapOf(permission to granted),
                    isPermissionGranted = ::isPermissionGranted,
                    rationaleBeforeByPermission = rationaleBeforeByPermission,
                    shouldShowRationaleAfter = { perm ->
                        activity?.let { ActivityCompat.shouldShowRequestPermissionRationale(it, perm) }
                    },
                )
            status = outcome
            currentOnResult(outcome)
            if (outcome == PermissionStatus.Granted) {
                currentOnGranted()
            }
        }

    val multiLauncher =
        rememberLauncherForActivityResult(
            contract = ActivityResultContracts.RequestMultiplePermissions(),
        ) { grants ->
            val activity = context.findActivity()
            val outcome =
                classifyPermissionsResult(
                    requiredPermissions = permissions,
                    grants = grants,
                    isPermissionGranted = ::isPermissionGranted,
                    rationaleBeforeByPermission = rationaleBeforeByPermission,
                    shouldShowRationaleAfter = { perm ->
                        activity?.let { ActivityCompat.shouldShowRequestPermissionRationale(it, perm) }
                    },
                )
            status = outcome
            currentOnResult(outcome)
            if (outcome == PermissionStatus.Granted) {
                currentOnGranted()
            }
        }

    fun refreshState() {
        val grantedNow = allPermissionsGranted()
        val wasPendingSettings = pendingSettingsReturn
        pendingSettingsReturn = false
        if (grantedNow) {
            val changed = status != PermissionStatus.Granted
            status = PermissionStatus.Granted
            if (changed || wasPendingSettings) {
                currentOnResult(PermissionStatus.Granted)
            }
            if (wasPendingSettings) {
                currentOnGranted()
            }
        } else if (status == PermissionStatus.Granted) {
            status = PermissionStatus.NotRequested
            currentOnResult(PermissionStatus.NotRequested)
        }
    }

    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) {
        refreshState()
    }

    return remember(permissions, context) {
        RuntimePermissionsState(
            statusProvider = { status },
            onRequest = {
                if (allPermissionsGranted()) {
                    status = PermissionStatus.Granted
                    currentOnResult(PermissionStatus.Granted)
                    currentOnGranted()
                } else {
                    val activity = context.findActivity()
                    rationaleBeforeByPermission =
                        permissions.associateWith { perm ->
                            activity?.let { ActivityCompat.shouldShowRequestPermissionRationale(it, perm) }
                        }
                    if (permissions.size == 1) {
                        singleLauncher.launch(permissions.first())
                    } else {
                        multiLauncher.launch(permissions.toTypedArray())
                    }
                }
            },
            onOpenAppSettings = {
                pendingSettingsReturn = true
                val opened = openAppDetailsSettings(context)
                if (!opened) pendingSettingsReturn = false
                opened
            },
            onOpenNotificationSettings = {
                pendingSettingsReturn = true
                val opened = openAppNotificationSettings(context)
                if (!opened) pendingSettingsReturn = false
                opened
            },
            onRefresh = ::refreshState,
        )
    }
}
