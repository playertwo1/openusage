package com.openusage.mobile

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.SystemBarStyle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import com.openusage.mobile.ui.MainScreen
import com.openusage.mobile.ui.MainViewModel
import com.openusage.mobile.ui.MobileTheme

class MainActivity : ComponentActivity() {
    private val viewModel: MainViewModel by viewModels { MainViewModel.Factory }

    override fun onCreate(savedInstanceState: Bundle?) {
        enableEdgeToEdge(
            statusBarStyle = SystemBarStyle.dark(android.graphics.Color.TRANSPARENT),
            navigationBarStyle = SystemBarStyle.dark(android.graphics.Color.BLACK),
        )
        super.onCreate(savedInstanceState)
        setContent {
            MobileTheme {
                MainScreen(viewModel)
            }
        }
    }

    override fun onResume() {
        super.onResume()
        viewModel.setResumed(true)
    }

    override fun onPause() {
        viewModel.setResumed(false)
        super.onPause()
    }

    override fun onStart() {
        super.onStart()
        viewModel.refreshIfStale()
    }
}
