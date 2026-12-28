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
import com.openusage.mobile.core.MemorySecretStore
import com.openusage.mobile.core.PendingBrowserSignIn
import com.openusage.mobile.core.Provider
import com.openusage.mobile.core.ProviderException
import com.openusage.mobile.core.ProviderLogin
import com.openusage.mobile.core.RefreshResult
import com.openusage.mobile.core.SecretStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import java.io.IOException

sealed interface SignInState {
    data object Idle : SignInState

    data class Browser(
        val provider: Provider,
        val url: String,
        val canUseDeviceCode: Boolean,
        val pasteError: String? = null,
        /** Restored after the process ended: the page is already open, so don't open it again. */
        val restored: Boolean = false,
    ) : SignInState

    data class Device(
        val provider: Provider,
        val userCode: String,
        val url: String,
    ) : SignInState

    data class Working(
        val provider: Provider,
    ) : SignInState

    data class Failed(
        val provider: Provider,
        val message: String,
    ) : SignInState
}

class MainViewModel(
    private val repository: AccountRepository,
    private val login: ProviderLogin,
    private val pendingStore: SecretStore = MemorySecretStore(),
    private val clock: () -> Long = System::currentTimeMillis,
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
) : ViewModel() {
    val accounts: StateFlow<List<Account>> = repository.accounts
    val isLoaded: StateFlow<Boolean> = repository.isLoaded
    val loadError: StateFlow<String?> = repository.loadError

    private val retryingLoadState = MutableStateFlow(false)
    val retryingLoad: StateFlow<Boolean> = retryingLoadState.asStateFlow()

    private val refreshingState = MutableStateFlow(false)
    val refreshing: StateFlow<Boolean> = refreshingState.asStateFlow()

    fun retryLoad() {
        if (retryingLoadState.value) return
        viewModelScope.launch {
            retryingLoadState.value = true
            try {
                repository.retryLoad()
            } finally {
                retryingLoadState.value = false
            }
        }
    }

    private val refreshingAccountIdsState = MutableStateFlow<Set<String>>(emptySet())
    val refreshingAccountIds: StateFlow<Set<String>> = refreshingAccountIdsState.asStateFlow()

    private val signInState = MutableStateFlow<SignInState>(SignInState.Idle)
    val signIn: StateFlow<SignInState> = signInState.asStateFlow()

    private val userMessagesChannel = Channel<String>(Channel.BUFFERED)
    val userMessages: Flow<String> = userMessagesChannel.receiveAsFlow()

    private val pendingStoreMutex = Mutex()
    private var restorePendingJob: Job? = null
    private var signInJob: Job? = null
    private var pendingTargetAccountId: String? = null
    private var pastes = Channel<String>(Channel.CONFLATED)

    fun refreshAll() = refreshAll(manual = true)

    private fun refreshAll(manual: Boolean) {
        if (refreshingState.value) return
        viewModelScope.launch {
            refreshingState.value = true
            try {
                val results = repository.refreshAll()
                if (manual) {
                    val limited = results.filterIsInstance<RefreshResult.RateLimited>()
                    if (limited.isNotEmpty()) {
                        val maxRetryAfter = limited.maxOf { it.retryAfterMillis }
                        val waitText = formatCooldownRemaining(maxRetryAfter - clock())
                        val message =
                            if (limited.size == 1) {
                                "Aguardando limite de requisições (tente novamente em $waitText)."
                            } else {
                                "${limited.size} contas aguardando limite de requisições (tente novamente em $waitText)."
                            }
                        userMessagesChannel.trySend(message)
                    }
                }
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
            val now = clock()
            if (accounts.value.any { now - (it.lastUpdatedMillis ?: 0L) > 60_000 }) refreshAll(manual = false)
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
                val result = repository.refresh(account.id)
                if (result is RefreshResult.RateLimited) {
                    val waitText = formatCooldownRemaining(result.retryAfterMillis - clock())
                    userMessagesChannel.trySend(
                        "${account.label}: aguardando limite de requisições (tente novamente em $waitText).",
                    )
                }
            } finally {
                refreshingAccountIdsState.update { it - account.id }
            }
        }
    }

    private fun formatCooldownRemaining(remainingMillis: Long): String {
        val minutes = ((remainingMillis.coerceAtLeast(1_000L) + 59_999L) / 60_000L).coerceAtLeast(1L)
        return if (minutes >= 60L) {
            val hours = minutes / 60L
            val remMinutes = minutes % 60L
            if (remMinutes > 0L) "${hours}h $remMinutes min" else "${hours}h"
        } else {
            "$minutes min"
        }
    }

    fun remove(account: Account) {
        viewModelScope.launch { repository.remove(account.id) }
    }

    private val resumed = MutableStateFlow(false)

    fun setResumed(value: Boolean) {
        resumed.value = value
    }

    // After every property above is set, because a restored sign-in starts right away.
    init {
        viewModelScope.launch { repository.ensureLoaded() }
        restorePendingJob =
            viewModelScope.launch {
                readPending()?.let { pending ->
                    if (signInJob == null && signInState.value == SignInState.Idle) {
                        beginLogin(pending.provider, device = false, targetAccountId = pending.targetAccountId, pending = pending)
                    }
                }
            }
    }

    fun startSignIn(provider: Provider) = beginLogin(provider, device = login.supportsDevice(provider), targetAccountId = null)

    fun reauthenticate(account: Account) = beginLogin(account.provider, device = login.supportsDevice(account.provider), targetAccountId = account.id)

    fun retrySignIn(provider: Provider) = beginLogin(provider, device = login.supportsDevice(provider), targetAccountId = pendingTargetAccountId)

    private fun beginLogin(
        provider: Provider,
        device: Boolean,
        targetAccountId: String? = null,
        pending: PendingBrowserSignIn? = null,
    ) {
        if (pending == null) cancelSignIn()
        pendingTargetAccountId = targetAccountId
        signInState.value = SignInState.Working(provider)
        pastes = Channel(Channel.CONFLATED)
        signInJob =
            viewModelScope.launch {
                try {
                    val result = if (device) deviceSignIn(provider) else browserSignIn(provider, targetAccountId, pending)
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
                } catch (error: Exception) {
                    // Includes Keystore and file errors while saving, which are not RuntimeExceptions.
                    clearPending()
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
        restorePendingJob?.cancel()
        restorePendingJob = null
        signInJob?.cancel()
        signInJob = null
        pendingTargetAccountId = null
        signInState.value = SignInState.Idle
        viewModelScope.launch { clearPending() }
    }

    private suspend fun readPending(): PendingBrowserSignIn? =
        pendingStoreMutex.withLock {
            withContext(ioDispatcher) {
                try {
                    pendingStore
                        .read()
                        ?.takeIf { it.isNotBlank() }
                        ?.let(PendingBrowserSignIn::decode)
                        ?.takeIf { it.isFresh(System.currentTimeMillis()) }
                } catch (error: CancellationException) {
                    throw error
                } catch (error: Exception) {
                    Log.w(MobileApp.TAG, "Saved sign-in could not be read (${error.javaClass.simpleName})")
                    null
                }
            }
        }

    private suspend fun savePending(text: String) {
        currentCoroutineContext().ensureActive()
        pendingStoreMutex.withLock {
            currentCoroutineContext().ensureActive()
            withContext(NonCancellable + ioDispatcher) {
                try {
                    pendingStore.write(text)
                } catch (error: Exception) {
                    // The sign-in still works while the process lives.
                    Log.w(MobileApp.TAG, "Sign-in progress could not be saved (${error.javaClass.simpleName})")
                }
            }
        }
    }

    private suspend fun clearPending() {
        pendingStoreMutex.withLock {
            withContext(NonCancellable + ioDispatcher) {
                try {
                    pendingStore.write("")
                } catch (error: Exception) {
                    Log.w(MobileApp.TAG, "Sign-in progress could not be cleared (${error.javaClass.simpleName})")
                }
            }
        }
    }

    private suspend fun browserSignIn(
        provider: Provider,
        targetAccountId: String?,
        pending: PendingBrowserSignIn?,
    ): LoginResult {
        val signIn: BrowserSignIn =
            try {
                withContext(ioDispatcher) {
                    if (pending != null) login.resumeBrowser(pending, RETURN_LINK) else login.startBrowser(provider, RETURN_LINK)
                }
            } catch (error: ProviderException) {
                if (pending != null) {
                    clearPending()
                    throw ProviderException("O login foi interrompido. Tente de novo.")
                }
                // ChatGPT's redirect needs port 1455; when it is taken, the device code still works.
                if (provider == Provider.CODEX) return deviceSignIn(provider)
                throw error
            }
        try {
            if (pending == null) savePending(signIn.pending(targetAccountId, System.currentTimeMillis()).encode())
            val state =
                SignInState.Browser(
                    provider,
                    signIn.authorizeUrl,
                    login.supportsDevice(provider),
                    restored = pending != null,
                )
            signInState.value = state
            val code = awaitCode(signIn, state)
            signInState.value = SignInState.Working(provider)
            // A browser can deliver the local callback while Android restricts background data.
            signIn.loopback.close()
            resumed.first { it }
            // The code works once, so an interrupted exchange can't be resumed.
            clearPending()
            return withContext(ioDispatcher) { login.completeBrowser(signIn, code) }
        } finally {
            signIn.loopback.close()
        }
    }

    /** Whichever comes first: the browser's redirect, or a pasted callback URL / code the user copied. */
    private suspend fun awaitCode(
        signIn: BrowserSignIn,
        state: SignInState.Browser,
    ): String =
        coroutineScope {
            val code = CompletableDeferred<String>()
            val loopback =
                launch {
                    try {
                        code.complete(signIn.loopback.awaitCode())
                    } catch (error: ProviderException) {
                        clearPending()
                        code.completeExceptionally(error)
                    } catch (error: IOException) {
                        // Android can close the listener in the background; pasting the address still works.
                        Log.w(MobileApp.TAG, "Sign-in listener stopped (${error.javaClass.simpleName})")
                    }
                }
            val pasted =
                launch {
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
        val device = withContext(ioDispatcher) { login.startDevice(provider) }
        signInState.value = SignInState.Device(provider, device.userCode, device.verificationUrl)
        return withContext(ioDispatcher) { login.awaitDevice(device, beforePoll = { resumed.first { it } }) }
    }

    companion object {
        const val RETURN_LINK = "intent://signed-in#Intent;scheme=openusage-mobile;package=com.openusage.mobile;end"

        val Factory: ViewModelProvider.Factory =
            viewModelFactory {
                initializer {
                    val app = this[ViewModelProvider.AndroidViewModelFactory.APPLICATION_KEY] as MobileApp
                    MainViewModel(app.repository, app.login, app.pendingSignIn)
                }
            }
    }
}
