package com.openusage.mobile.core

import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/** Where the encrypted account list lives. The Android app backs this with the Keystore. */
interface SecretStore {
    fun read(): String?

    fun write(text: String)
}

class MemorySecretStore(
    var value: String? = null,
) : SecretStore {
    override fun read(): String? = value

    override fun write(text: String) {
        value = text
    }
}

@Serializable
private data class StoredAccounts(
    val version: Int = 1,
    val accounts: List<Account> = emptyList(),
)

sealed interface RefreshResult {
    val accountId: String

    data class Refreshed(
        override val accountId: String,
    ) : RefreshResult

    data class Failed(
        override val accountId: String,
        val message: String,
    ) : RefreshResult

    data class RateLimited(
        override val accountId: String,
        val retryAfterMillis: Long,
    ) : RefreshResult

    data class NotFound(
        override val accountId: String,
    ) : RefreshResult
}

/**
 * Keeps the user's accounts in the order they added them, refreshes tokens before they expire, and stores the
 * last usage snapshot so the app opens with values while a refresh runs.
 */
class AccountRepository(
    private val store: SecretStore,
    private val login: ProviderLogin,
    private val usage: UsageService,
    private val clock: () -> Long = System::currentTimeMillis,
    private val log: (String, Throwable?) -> Unit = { _, _ -> },
    private val onAlerts: (Account, List<QuotaAlert>) -> Unit = { _, _ -> },
    private val onWeeklyRenewals: (Account, List<WeeklyRenewalReminder>) -> Unit = { _, _ -> },
    private val ioDispatcher: CoroutineDispatcher = Dispatchers.IO,
    private val onAccountCountChanged: (Int) -> Unit = {},
) {
    private val mutex = Mutex()
    private val refreshLocks = ConcurrentHashMap<String, Mutex>()
    private val credentialGenerations = mutableMapOf<String, Long>()

    /** Set when the saved accounts could not be decrypted or read; the list starts empty and the user signs in again. */
    private val loadErrorState = MutableStateFlow<String?>(null)
    val loadError: StateFlow<String?> = loadErrorState.asStateFlow()

    private val loadedState = MutableStateFlow(false)
    val isLoaded: StateFlow<Boolean> = loadedState.asStateFlow()

    private val state = MutableStateFlow<List<Account>>(emptyList())
    val accounts: StateFlow<List<Account>> = state.asStateFlow()

    /** Loads persisted accounts once on [ioDispatcher]. Safe to call repeatedly or concurrently. */
    suspend fun ensureLoaded() {
        if (loadedState.value) return
        mutex.withLock { ensureLoadedLocked() }
    }

    /** Retries reading persisted accounts after a load error without overwriting the backing store. */
    suspend fun retryLoad() {
        mutex.withLock {
            loadedState.value = false
            ensureLoadedLocked()
        }
    }

    private suspend fun ensureLoadedLocked() {
        if (loadedState.value) return
        val (loadedAccounts, error) =
            withContext(ioDispatcher) {
                try {
                    val text = store.read()
                    val parsed =
                        if (text == null) {
                            emptyList()
                        } else {
                            LenientJson.decodeFromString(StoredAccounts.serializer(), text).accounts
                        }
                    parsed to null
                } catch (error: CancellationException) {
                    throw error
                } catch (error: Exception) {
                    log("Stored accounts could not be read", error)
                    emptyList<Account>() to
                        "Não foi possível ler as contas salvas neste aparelho. Adicione as contas de novo."
                }
            }
        state.value = loadedAccounts
        loadErrorState.value = error
        loadedState.value = true
    }

    private suspend fun save(
        accounts: List<Account>,
        onCommitted: () -> Unit = {},
    ) {
        currentCoroutineContext().ensureActive()
        val encoded = LenientJson.encodeToString(StoredAccounts.serializer(), StoredAccounts(accounts = accounts))
        withContext(NonCancellable) {
            withContext(ioDispatcher) { store.write(encoded) }
            state.value = accounts
            loadErrorState.value = null
            onCommitted()
        }
        currentCoroutineContext().ensureActive()
    }

    /** Adds a signed-in account at the bottom. Signing in to an account already in the list replaces its sign-in. */
    suspend fun add(
        provider: Provider,
        result: LoginResult,
        targetAccountId: String? = null,
    ): Account =
        mutex.withLock {
            ensureLoadedLocked()
            val identity = result.credential.identity()
            val current = state.value
            val existing =
                identity?.let { id ->
                    current.firstOrNull { it.provider == provider && it.credential.identity() == id }
                } ?: targetAccountId?.let { id ->
                    current
                        .firstOrNull { it.id == id && it.provider == provider }
                        ?.takeIf { target ->
                            val targetIdentity = target.credential.identity()
                            identity == null || targetIdentity == null || targetIdentity == identity
                        }
                }
            val account =
                existing?.copy(
                    label = result.label,
                    credential = result.credential,
                    lastError = null,
                    needsReauth = false,
                    retryAfterMillis = null,
                ) ?: Account(UUID.randomUUID().toString(), provider, result.label, result.credential)
            val updated =
                if (existing !=
                    null
                ) {
                    current.map { if (it.id == existing.id) account else it }
                } else {
                    current + account
                }
            save(
                updated,
                onCommitted = {
                    if (existing != null) {
                        credentialGenerations[existing.id] = (credentialGenerations[existing.id] ?: 0L) + 1L
                        usage.forgetAccount(existing.id)
                    }
                    if (updated.size != current.size) {
                        onAccountCountChanged(updated.size)
                    }
                },
            )
            account
        }

    private fun Credential.identity(): String? = extras[Credential.IDENTITY]?.takeIf { it.isNotBlank() }

    suspend fun remove(id: String) =
        mutex.withLock {
            ensureLoadedLocked()
            val current = state.value
            val updated = current.filterNot { it.id == id }
            save(
                updated,
                onCommitted = {
                    refreshLocks.remove(id)
                    credentialGenerations.remove(id)
                    usage.forgetAccount(id)
                    if (updated.size != current.size) {
                        onAccountCountChanged(updated.size)
                    }
                },
            )
        }

    /** Refreshes every account in parallel; one account's failure shows on its card only. */
    suspend fun refreshAll(): List<RefreshResult> {
        ensureLoaded()
        return coroutineScope {
            state.value.map { account -> async { refresh(account.id) } }.awaitAll()
        }
    }

    /**
     * Reads one account. Runs one at a time per account, so the app and the background refresh never spend the
     * same single-use refresh token twice.
     */
    suspend fun refresh(id: String): RefreshResult = refreshLocks.getOrPut(id) { Mutex() }.withLock { refreshLocked(id) }

    /** Evaluates saved weekly reset times and notifies without making a provider request. */
    suspend fun checkWeeklyRenewals() {
        val callbacks = mutableListOf<Pair<Account, List<WeeklyRenewalReminder>>>()
        mutex.withLock {
            ensureLoadedLocked()
            val now = clock()
            val updated =
                state.value.map { account ->
                    val snapshot = account.lastSnapshot ?: return@map account
                    val (marks, reminders) = WeeklyRenewals.evaluate(account.weeklyRenewalMarks, snapshot, now)
                    if (reminders.isNotEmpty()) callbacks += account to reminders
                    account.copy(weeklyRenewalMarks = marks)
                }
            if (updated != state.value) save(updated)
        }
        callbacks.forEach { (account, reminders) -> onWeeklyRenewals(account, reminders) }
    }

    private suspend fun refreshLocked(id: String): RefreshResult {
        val (account, generation) =
            mutex.withLock {
                ensureLoadedLocked()
                val current = state.value.firstOrNull { it.id == id } ?: return RefreshResult.NotFound(id)
                val retryAfter = current.retryAfterMillis
                if (retryAfter != null && retryAfter > clock()) return RefreshResult.RateLimited(id, retryAfter)
                current to (credentialGenerations[id] ?: 0L)
            }
        val outcome = withContext(ioDispatcher) { read(account, generation) }
        var alerts: Pair<Account, List<QuotaAlert>>? = null
        var weeklyAlerts: Pair<Account, List<WeeklyRenewalReminder>>? = null
        var committed = false
        mutex.withLock {
            val current = state.value.firstOrNull { it.id == id } ?: return@withLock
            if ((credentialGenerations[id] ?: 0L) != generation) {
                return@withLock
            }
            val updated =
                when (outcome) {
                    is Outcome.Success -> {
                        val (marks, fired) =
                            QuotaAlerts.evaluate(
                                current.alertMarks,
                                outcome.snapshot,
                                notify =
                                    current.lastSnapshot != null,
                            )
                        val now = clock()
                        val (renewalMarks, renewals) =
                            WeeklyRenewals.evaluate(
                                current.weeklyRenewalMarks,
                                outcome.snapshot,
                                now,
                            )
                        current
                            .copy(
                                credential = outcome.credential,
                                lastSnapshot = outcome.snapshot,
                                lastUpdatedMillis = now,
                                lastError = null,
                                needsReauth = false,
                                retryAfterMillis = null,
                                alertMarks = marks,
                                usageHistory = UsageHistoryRecorder.append(current.usageHistory, outcome.snapshot, now),
                                weeklyRenewalMarks = renewalMarks,
                            ).also {
                                if (fired.isNotEmpty()) alerts = it to fired
                                if (renewals.isNotEmpty()) weeklyAlerts = it to renewals
                            }
                    }
                    is Outcome.Failure ->
                        current.copy(
                            credential = outcome.credential ?: current.credential,
                            lastError = outcome.message,
                            needsReauth = outcome.isAuthFailure,
                            retryAfterMillis = outcome.retryAfterMillis,
                        )
                }
            save(state.value.map { if (it.id == id) updated else it })
            committed = true
        }
        alerts?.let { (account, fired) -> onAlerts(account, fired) }
        weeklyAlerts?.let { (account, reminders) -> onWeeklyRenewals(account, reminders) }
        if (!committed) return RefreshResult.NotFound(id)
        return when (outcome) {
            is Outcome.Success -> RefreshResult.Refreshed(id)
            is Outcome.Failure -> RefreshResult.Failed(id, outcome.message)
        }
    }

    private sealed interface Outcome {
        data class Success(
            val credential: Credential,
            val snapshot: UsageSnapshot,
        ) : Outcome

        data class Failure(
            val message: String,
            val credential: Credential?,
            val retryAfterMillis: Long? = null,
            val isAuthFailure: Boolean = false,
        ) : Outcome
    }

    /**
     * Renews the sign-in and saves it before anything else runs. The provider retires the old refresh token as it
     * hands out the new one, so losing the new one (app closed, worker stopped) would sign the account out.
     */
    private suspend fun renew(
        account: Account,
        credential: Credential,
        generation: Long,
    ): Credential =
        withContext(NonCancellable) {
            val renewed = login.refresh(account.provider, credential)
            try {
                mutex.withLock {
                    val isCurrent =
                        state.value.any { it.id == account.id } &&
                            (credentialGenerations[account.id] ?: 0L) == generation
                    if (isCurrent) {
                        save(state.value.map { if (it.id == account.id) it.copy(credential = renewed) else it })
                    }
                }
            } catch (error: Exception) {
                // The save after the usage read tries again with the same credential.
                log("${account.provider.displayName} renewed sign-in could not be saved yet", error)
            }
            renewed
        }

    private suspend fun read(
        account: Account,
        generation: Long,
    ): Outcome {
        var credential = account.credential
        var refreshed = false
        return try {
            if (login.needsRefresh(credential, clock())) {
                credential = renew(account, credential, generation)
                refreshed = true
            }
            val snapshot =
                try {
                    usage.fetch(account.provider, credential, account.id)
                } catch (error: ProviderException) {
                    // An access token can be revoked before its stated expiry; one refresh is worth trying.
                    if (!error.isAuthFailure || refreshed || credential.refreshToken == null) throw error
                    credential = renew(account, credential, generation)
                    refreshed = true
                    usage.fetch(account.provider, credential, account.id)
                }
            Outcome.Success(credential, snapshot)
        } catch (error: CancellationException) {
            throw error
        } catch (error: ProviderException) {
            log("${account.provider.displayName} refresh failed (HTTP ${error.statusCode ?: "-"})", null)
            // Claude limits its usage endpoint hard; the desktop app also waits an hour after a 429.
            val wait = if (account.provider == Provider.CLAUDE) 3_600_000L else 15 * 60_000L
            Outcome.Failure(
                error.message ?: "Falha ao atualizar.",
                credential.takeIf { refreshed },
                if (error.statusCode == 429) clock() + wait else null,
                isAuthFailure = error.isAuthFailure,
            )
        } catch (error: RuntimeException) {
            log("${account.provider.displayName} refresh failed", error)
            Outcome.Failure("Falha inesperada ao atualizar. Tente de novo.", credential.takeIf { refreshed })
        }
    }
}
