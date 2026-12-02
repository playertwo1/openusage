package com.openusage.companion

import android.content.Intent
import android.graphics.Color
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.viewmodel.compose.viewModel
import com.openusage.companion.notifications.CompanionNotificationHelper
import com.openusage.companion.ui.CompanionEvent
import com.openusage.companion.ui.CompanionRoute
import com.openusage.companion.ui.CompanionRouteRoot
import com.openusage.companion.ui.CompanionViewModel
import com.openusage.companion.ui.theme.CompanionTheme

class MainActivity : ComponentActivity() {
    private var requestedAccountId by mutableStateOf<String?>(null)
    private var attachedViewModel: CompanionViewModel? = null

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(Color.TRANSPARENT),
        )
        super.onCreate(savedInstanceState)
        requestedAccountId = intent?.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID)
        setContent {
            CompanionTheme {
                val viewModel: CompanionViewModel = viewModel(
                    factory = CompanionViewModel.factory(applicationContext),
                )
                attachedViewModel = viewModel
                CompanionRouteRoot(
                    viewModel = viewModel,
                    initialRoute = requestedAccountId
                        ?.takeIf { it.isNotBlank() }
                        ?.let { CompanionRoute.AccountDetail(it) }
                        ?: CompanionRoute.Cotas,
                    externalAccountId = requestedAccountId,
                    onExternalNavigationHandled = { requestedAccountId = null },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        requestedAccountId = intent.getStringExtra(CompanionNotificationHelper.EXTRA_ACCOUNT_ID)
    }

    override fun onStart() {
        super.onStart()
        attachedViewModel?.onEvent(CompanionEvent.RefreshOnForeground)
    }
}
