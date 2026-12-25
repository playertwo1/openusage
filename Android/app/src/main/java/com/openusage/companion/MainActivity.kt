package com.openusage.companion

import android.content.Intent
import android.graphics.Color
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.viewmodel.compose.viewModel
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.PairingQrParser
import com.openusage.companion.network.PairingQrPayload
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionRouteRoot
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.theme.CompanionTheme

class MainActivity : ComponentActivity() {
    private var requestedAccountId by mutableStateOf<String?>(null)
    private var requestedPairing by mutableStateOf<PairingQrPayload?>(null)
    private var externalNavigationToken by mutableLongStateOf(0L)
    private var attachedViewModel: CompanionViewModel? = null
    private val hostValidator by lazy { CompanionApiClient() }

    private fun handleIntent(intent: Intent?) {
        val accountId =
            intent
                ?.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID)
                ?.takeIf { it.isNotBlank() }
        val rawUri = intent?.dataString
        val pairing = rawUri?.let { PairingQrParser.parse(it, hostValidator::validateHostUrl) }
        if (pairing != null || accountId != null) {
            requestedPairing = pairing
            requestedAccountId = if (pairing != null) null else accountId
            externalNavigationToken += 1L
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        if (savedInstanceState == null) {
            handleIntent(intent)
        }
        setContent {
            CompanionTheme {
                val viewModel: CompanionViewModel =
                    viewModel(
                        factory = CompanionViewModel.factory(applicationContext),
                    )
                attachedViewModel = viewModel
                CompanionRouteRoot(
                    viewModel = viewModel,
                    externalAccountId = requestedAccountId,
                    externalPairing = requestedPairing,
                    externalNavigationToken = externalNavigationToken,
                    onExternalNavigationHandled = {
                        requestedAccountId = null
                        requestedPairing = null
                    },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIntent(intent)
    }

    override fun onStart() {
        super.onStart()
        attachedViewModel?.onEvent(CompanionEvent.RefreshOnForeground)
    }
}
