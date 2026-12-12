package com.openusage.mobile.ui

import android.util.Log
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.openusage.mobile.MobileApp
import com.openusage.mobile.core.Account
import com.openusage.mobile.core.AccountRepository
import com.openusage.mobile.core.BrowserSignIn
import com.openusage.mobile.core.LoginResult
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.ProviderException
import com.openusage.mobile.core.ProviderLogin
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

sealed interface SignInState {
    data object Idle : SignInState
    data class Browser(
        val provider: Provider,
        val url: String,
        val canUseDeviceCode: Boolean,
        val pasteError: String? = null,
    ) : SignInState
    data class Device(val provider: Provider, val userCode: String, val url: String) : SignInState
    data class Working(val provider: Provider) : SignInState
    data class Failed(val provider: Provider, val message: String) : SignInState
}

class MainViewModel(
    private val repository: AccountRepository,
    private val login: ProviderLogin,
) : ViewModel() {
    val accounts: StateFlow<List<Account>> = repository.accounts
    val loadError: String? = repository.loadError

    private val refreshingState = MutableStateFlow(false)
    val refreshing: StateFlow<Boolean> = refreshingState.asStateFlow()

    private val signInState = MutableStateFlow<SignInState>(SignInState.Idle)
    val signIn: StateFlow<SignInState> = signInState.asStateFlow()

    private var signInJob: Job? = null
    private var pastes = Channel<String>(Channel.CONFLATED)

    fun refreshAll() {
        if (refreshingState.value) return
        viewModelScope.launch {
            refreshingState.value = true
            try {
                repository.refreshAll()
            } finally {
                refreshingState.value = false
            }
        }
    }

    /** On opening the app, refresh when the newest value is over a minute old. */
    fun refreshIfStale() {
        val now = System.currentTimeMillis()
        if (accounts.value.any { now - (it.lastUpdatedMillis ?: 0L) > 60_000 }) refreshAll()
    }

    fun refresh(account: Account) {
        viewModelScope.launch { repository.refresh(account.id) }
    }

    fun remove(account: Account) {
        viewModelScope.launch { repository.remove(account.id) }
    }

    fun startSignIn(provider: Provider) {
        cancelSignIn()
        pastes = Channel(Channel.CONFLATED)
        signInJob = viewModelScope.launch {
            try {
                val result = if (login.supportsBrowser(provider)) browserSignIn(provider) else deviceSignIn(provider)
                signInState.value = SignInState.Working(provider)
                val account = repository.add(provider, result)
                signInState.value = SignInState.Idle
                repository.refresh(account.id)
            } catch (error: ProviderException) {
                Log.w(MobileApp.TAG, "${provider.displayName} sign-in failed (HTTP ${error.statusCode ?: "-"})")
                signInState.value = SignInState.Failed(provider, error.message ?: "O login falhou.")
            } catch (error: kotlinx.coroutines.CancellationException) {
                throw error
            } catch (error: RuntimeException) {
                Log.e(MobileApp.TAG, "${provider.displayName} sign-in failed (${error.javaClass.simpleName})")
                signInState.value = SignInState.Failed(provider, "O login falhou por um erro inesperado. Tente de novo.")
            }
        }
    }

    /** ChatGPT only: switch from the browser to a device code, e.g. when the browser can't return to the app. */
    fun useDeviceCode(provider: Provider) {
        cancelSignIn()
        signInJob = viewModelScope.launch {
            try {
                val result = deviceSignIn(provider)
                signInState.value = SignInState.Working(provider)
                val account = repository.add(provider, result)
                signInState.value = SignInState.Idle
                repository.refresh(account.id)
            } catch (error: ProviderException) {
                Log.w(MobileApp.TAG, "${provider.displayName} device sign-in failed (HTTP ${error.statusCode ?: "-"})")
                signInState.value = SignInState.Failed(provider, error.message ?: "O login falhou.")
            } catch (error: kotlinx.coroutines.CancellationException) {
                throw error
            } catch (error: RuntimeException) {
                Log.e(MobileApp.TAG, "${provider.displayName} device sign-in failed (${error.javaClass.simpleName})")
                signInState.value = SignInState.Failed(provider, "O login falhou por um erro inesperado. Tente de novo.")
            }
        }
    }

    fun submitPastedCode(text: String) {
        pastes.trySend(text)
    }

    fun cancelSignIn() {
        signInJob?.cancel()
        signInJob = null
        signInState.value = SignInState.Idle
    }

    private suspend fun browserSignIn(provider: Provider): LoginResult {
        val signIn: BrowserSignIn = try {
            withContext(Dispatchers.IO) { login.startBrowser(provider, RETURN_LINK) }
        } catch (error: ProviderException) {
            // ChatGPT's redirect needs port 1455; when it is taken, the device code still works.
            if (provider == Provider.CODEX) return deviceSignIn(provider)
            throw error
        }
        try {
            val state = SignInState.Browser(provider, signIn.authorizeUrl, login.supportsDevice(provider))
            signInState.value = state
            val code = awaitCode(signIn, state)
            signInState.value = SignInState.Working(provider)
            return withContext(Dispatchers.IO) { login.completeBrowser(signIn, code) }
        } finally {
            signIn.loopback.close()
        }
    }

    /** Whichever comes first: the browser's redirect, or a pasted callback URL / code the user copied. */
    private suspend fun awaitCode(signIn: BrowserSignIn, state: SignInState.Browser): String = coroutineScope {
        val code = CompletableDeferred<String>()
        val loopback = launch {
            try {
                code.complete(signIn.loopback.awaitCode())
            } catch (error: ProviderException) {
                code.completeExceptionally(error)
            }
        }
        val pasted = launch {
            for (text in pastes) {
                try {
                    code.complete(ProviderLogin.parseAuthorizationCode(text, signIn.state))
                    break
                } catch (error: ProviderException) {
                    signInState.value = state.copy(pasteError = error.message)
                }
            }
        }
        try {
            code.await()
        } finally {
            loopback.cancel()
            pasted.cancel()
        }
    }

    private suspend fun deviceSignIn(provider: Provider): LoginResult {
        val device = withContext(Dispatchers.IO) { login.startDevice(provider) }
        signInState.value = SignInState.Device(provider, device.userCode, device.verificationUrl)
        return withContext(Dispatchers.IO) { login.awaitDevice(device) }
    }

    companion object {
        const val RETURN_LINK = "intent://signed-in#Intent;scheme=openusage-mobile;package=com.openusage.mobile;end"

        val Factory: ViewModelProvider.Factory = viewModelFactory {
            initializer {
                val app = this[ViewModelProvider.AndroidViewModelFactory.APPLICATION_KEY] as MobileApp
                MainViewModel(app.repository, app.login)
            }
        }
    }
}
