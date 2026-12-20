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
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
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
    val loadError: StateFlow<String?> = repository.loadError
    val loaded: StateFlow<Boolean> = repository.loaded

    private val refreshingState = MutableStateFlow(false)
    val refreshing: StateFlow<Boolean> = refreshingState.asStateFlow()

    private val refreshingAccountIdsState = MutableStateFlow<Set<String>>(emptySet())
    val refreshingAccountIds: StateFlow<Set<String>> = refreshingAccountIdsState.asStateFlow()

    private val signInState = MutableStateFlow<SignInState>(SignInState.Idle)
    val signIn: StateFlow<SignInState> = signInState.asStateFlow()

    private var signInJob: Job? = null
    private var pendingTargetAccountId: String? = null
    private var pastes = Channel<String>(Channel.CONFLATED)

    init {
        viewModelScope.launch { repository.ensureLoaded() }
    }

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
        viewModelScope.launch {
            repository.ensureLoaded()
            repository.checkWeeklyRenewals()
            val now = System.currentTimeMillis()
            if (accounts.value.any { now - (it.lastUpdatedMillis ?: 0L) > 60_000 }) refreshAll()
        }
    }

    fun refresh(account: Account) {
        var added = false
        refreshingAccountIdsState.update { current ->
            if (account.id in current) {
                current
            } else {
                added = true
                current + account.id
            }
        }
        if (!added) return
        viewModelScope.launch {
            try {
                repository.refresh(account.id)
            } finally {
                refreshingAccountIdsState.update { it - account.id }
            }
        }
    }

    fun remove(account: Account) {
        viewModelScope.launch { repository.remove(account.id) }
    }

    private val resumed = MutableStateFlow(false)

    fun setResumed(value: Boolean) {
        resumed.value = value
    }

    fun startSignIn(provider: Provider) = beginLogin(provider, device = login.supportsDevice(provider), targetAccountId = null)

    fun reauthenticate(account: Account) =
        beginLogin(account.provider, device = login.supportsDevice(account.provider), targetAccountId = account.id)

    fun retrySignIn(provider: Provider) =
        beginLogin(provider, device = login.supportsDevice(provider), targetAccountId = pendingTargetAccountId)

    private fun beginLogin(provider: Provider, device: Boolean, targetAccountId: String? = null) {
        cancelSignIn()
        pendingTargetAccountId = targetAccountId
        signInState.value = SignInState.Working(provider)
        pastes = Channel(Channel.CONFLATED)
        signInJob = viewModelScope.launch {
            try {
                val result = if (device) deviceSignIn(provider) else browserSignIn(provider)
                signInState.value = SignInState.Working(provider)
                val account = repository.add(provider, result, targetAccountId = targetAccountId)
                pendingTargetAccountId = null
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

    fun useDeviceCode(provider: Provider) = beginLogin(provider, device = true, targetAccountId = pendingTargetAccountId)

    fun useBrowser() = beginLogin(Provider.CODEX, device = false, targetAccountId = pendingTargetAccountId)

    fun submitPastedCode(text: String) {
        pastes.trySend(text)
    }

    fun cancelSignIn() {
        signInJob?.cancel()
        signInJob = null
        pendingTargetAccountId = null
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
            // A browser can deliver the local callback while Android restricts background data.
            signIn.loopback.close()
            resumed.first { it }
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
        return withContext(Dispatchers.IO) { login.awaitDevice(device, beforePoll = { resumed.first { it } }) }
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
