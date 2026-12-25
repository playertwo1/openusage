package com.openusage.mobile

import androidx.activity.ComponentActivity
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.openusage.mobile.ui.rememberStartedClockMillis
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34], application = android.app.Application::class)
class MainScreenLifecycleTest {
    @get:Rule
    val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun clockStopsUpdatingWhenCreatedAndRefreshesImmediatelyWhenStarted() {
        val lifecycleOwner =
            object : LifecycleOwner {
                val registry = LifecycleRegistry(this)
                override val lifecycle: Lifecycle get() = registry
            }
        var currentTime = 1_000_000L
        var observedNow = 0L

        compose.runOnUiThread {
            lifecycleOwner.registry.currentState = Lifecycle.State.STARTED
        }

        compose.setContent {
            CompositionLocalProvider(LocalLifecycleOwner provides lifecycleOwner) {
                val now by rememberStartedClockMillis(intervalMillis = 30_000L, clock = { currentTime })
                observedNow = now
                Text("now=$now")
            }
        }

        compose.onNodeWithText("now=1000000").assertIsDisplayed()
        assertEquals(1_000_000L, observedNow)

        // While STARTED, advancing past 30s updates `now`.
        currentTime = 1_030_000L
        compose.mainClock.advanceTimeBy(30_000L)
        compose.waitForIdle()
        compose.onNodeWithText("now=1030000").assertIsDisplayed()
        assertEquals(1_030_000L, observedNow)

        // Move lifecycle to CREATED (background): advancing time must NOT update `now`.
        compose.runOnUiThread {
            lifecycleOwner.registry.currentState = Lifecycle.State.CREATED
        }
        compose.waitForIdle()

        currentTime = 1_120_000L
        compose.mainClock.advanceTimeBy(90_000L)
        compose.waitForIdle()
        compose.onNodeWithText("now=1030000").assertIsDisplayed()
        assertEquals(1_030_000L, observedNow)

        // Returning to STARTED must refresh `now` immediately without waiting 30s.
        compose.runOnUiThread {
            lifecycleOwner.registry.currentState = Lifecycle.State.STARTED
        }
        compose.waitForIdle()
        compose.onNodeWithText("now=1120000").assertIsDisplayed()
        assertEquals(1_120_000L, observedNow)
    }
}
