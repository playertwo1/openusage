package com.openusage.mobile.core

import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.isActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ConcurrentLinkedQueue

/** Where the encrypted account list lives. The Android app backs this with the Keystore. */
interface SecretStore {
    fun read(): String?
    fun write(text: String)
}

class MemorySecretStore(var value: String? = null) : SecretStore {
    override fun read(): String? = value
    override fun write(text: String) {
        value = text
    }
}

@Serializable
private data class StoredAccounts(val version: Int = 1, val accounts: List<Account> = emptyList())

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
) {
    private val mutex = Mutex()
    private val refreshLocks = ConcurrentHashMap<String, Mutex>()
    private val credentialGenerations = mutableMapOf<String, Long>()

    /** Set when the saved accounts could not be decrypted or read; the list starts empty and the user signs in again. */
    var loadError: String? = null
        private set

    private val state = MutableStateFlow(load())
    val accounts: StateFlow<List<Account>> = state.asStateFlow()

    private fun load(): List<Account> = try {
        val text = store.read()
        if (text == null) emptyList() else LenientJson.decodeFromString(StoredAccounts.serializer(), text).accounts
    } catch (error: Exception) {
        log("Stored accounts could not be read", error)
        loadError = "Não foi possível ler as contas salvas neste aparelho. Adicione as contas de novo."
        emptyList()
    }

    private suspend fun save(accounts: List<Account>, onCommitted: () -> Unit = {}) {
        currentCoroutineContext().ensureActive()
        val encoded = LenientJson.encodeToString(StoredAccounts.serializer(), StoredAccounts(accounts = accounts))
        withContext(NonCancellable) {
            withContext(ioDispatcher) { store.write(encoded) }
            state.value = accounts
            onCommitted()
        }
        currentCoroutineContext().ensureActive()
    }

    /** Adds a signed-in account at the bottom. Signing in to an account already in the list replaces its sign-in. */
    suspend fun add(provider: Provider, result: LoginResult, targetAccountId: String? = null): Account = mutex.withLock {
        val identity = result.credential.identity()
        val current = state.value
        val existing = identity?.let { id ->
            current.firstOrNull { it.provider == provider && it.credential.identity() == id }
        } ?: targetAccountId?.let { id ->
            current.firstOrNull { it.id == id && it.provider == provider }
                ?.takeIf { target ->
                    val targetIdentity = target.credential.identity()
                    identity == null || targetIdentity == null || targetIdentity == identity
                }
        }
        val account = existing?.copy(
            label = result.label,
            credential = result.credential,
            lastError = null,
            needsReauth = false,
            retryAfterMillis = null,
        ) ?: Account(UUID.randomUUID().toString(), provider, result.label, result.credential)
        save(
            if (existing != null) current.map { if (it.id == existing.id) account else it } else current + account,
            onCommitted = {
                if (existing != null) {
                    credentialGenerations[existing.id] = (credentialGenerations[existing.id] ?: 0L) + 1L
                    usage.forgetAccount(existing.id)
                }
            },
        )
        account
    }

    private fun Credential.identity(): String? = extras[Credential.IDENTITY]?.takeIf { it.isNotBlank() }

    suspend fun remove(id: String) = mutex.withLock {
        save(
            state.value.filterNot { it.id == id },
            onCommitted = {
                refreshLocks.remove(id)
                credentialGenerations.remove(id)
                usage.forgetAccount(id)
            },
        )
    }

    /** Refreshes every account in parallel; one account's failure shows on its card only. */
    suspend fun refreshAll() {
        val pending = ConcurrentLinkedQueue<FetchedRefresh>()
        val rotatedCallbacks = ConcurrentLinkedQueue<RefreshCallbacks>()
        val batchCallbacks: RefreshCallbacks
        try {
            coroutineScope {
                state.value.map { account ->
                    async {
                        refreshLocks.getOrPut(account.id) { Mutex() }.withLock {
                            val fetched = fetchRefresh(account.id) ?: return@withLock
                            if (fetched.outcome.credentialRotated) {
                                rotatedCallbacks.add(
                                    withContext(NonCancellable) { commitRefreshes(listOf(fetched)) },
                                )
                            } else {
                                pending.add(fetched)
                            }
                        }
                    }
                }.awaitAll()
            }
        } finally {
            val remaining = mutableListOf<FetchedRefresh>()
            while (true) {
                remaining.add(pending.poll() ?: break)
            }
            batchCallbacks = withContext(NonCancellable) {
                commitRefreshes(remaining)
            }
        }
        if (currentCoroutineContext().isActive) {
            while (true) {
                (rotatedCallbacks.poll() ?: break).dispatch(onAlerts, onWeeklyRenewals)
            }
            batchCallbacks.dispatch(onAlerts, onWeeklyRenewals)
        }
    }

    /**
     * Reads one account. Runs one at a time per account, so the app and the background refresh never spend the
     * same single-use refresh token twice.
     */
    suspend fun refresh(id: String) {
        refreshLocks.getOrPut(id) { Mutex() }.withLock { refreshLocked(id) }
    }

    /** Evaluates saved weekly reset times and notifies without making a provider request. */
    suspend fun checkWeeklyRenewals() {
        val callbacks = mutableListOf<Pair<Account, List<WeeklyRenewalReminder>>>()
        mutex.withLock {
            val now = clock()
            val updated = state.value.map { account ->
                val snapshot = account.lastSnapshot ?: return@map account
                val (marks, reminders) = WeeklyRenewals.evaluate(account.weeklyRenewalMarks, snapshot, now)
                if (reminders.isNotEmpty()) callbacks += account to reminders
                account.copy(weeklyRenewalMarks = marks)
            }
            if (updated != state.value) save(updated)
        }
        callbacks.forEach { (account, reminders) -> onWeeklyRenewals(account, reminders) }
    }

    private suspend fun refreshLocked(id: String) {
        val fetched = fetchRefresh(id) ?: return
        val callbacks = commitRefreshes(listOf(fetched))
        callbacks.dispatch(onAlerts, onWeeklyRenewals)
    }

    private suspend fun fetchRefresh(id: String): FetchedRefresh? {
        val (account, generation) = mutex.withLock {
            val current = state.value.firstOrNull { it.id == id } ?: return null
            val retryAfter = current.retryAfterMillis
            if (retryAfter != null && retryAfter > clock()) return null
            current to (credentialGenerations[id] ?: 0L)
        }
        val outcome = withContext(ioDispatcher) { read(account) }
        return FetchedRefresh(id, account, generation, outcome)
    }

    private suspend fun commitRefreshes(items: List<FetchedRefresh>): RefreshCallbacks {
        if (items.isEmpty()) return RefreshCallbacks(emptyList(), emptyList())
        val alerts = mutableListOf<Pair<Account, List<QuotaAlert>>>()
        val weeklyAlerts = mutableListOf<Pair<Account, List<WeeklyRenewalReminder>>>()
        mutex.withLock {
            var currentAccounts: List<Account> = state.value
            var changed = false
            for (item in items) {
                val index = currentAccounts.indexOfFirst { it.id == item.id }
                if (index == -1) continue
                val current = currentAccounts[index]
                if ((credentialGenerations[item.id] ?: 0L) != item.generation || current.credential != item.account.credential) {
                    continue
                }
                val updated = applyOutcome(current, item.outcome, alerts, weeklyAlerts)
                if (!changed) {
                    currentAccounts = currentAccounts.toMutableList()
                    changed = true
                }
                (currentAccounts as MutableList<Account>)[index] = updated
            }
            if (changed) {
                save(currentAccounts)
            }
        }
        return RefreshCallbacks(alerts, weeklyAlerts)
    }

    private fun applyOutcome(
        current: Account,
        outcome: Outcome,
        alerts: MutableList<Pair<Account, List<QuotaAlert>>>,
        weeklyAlerts: MutableList<Pair<Account, List<WeeklyRenewalReminder>>>,
    ): Account = when (outcome) {
        is Outcome.Success -> {
            val (marks, fired) = QuotaAlerts.evaluate(current.alertMarks, outcome.snapshot, notify = current.lastSnapshot != null)
            val now = clock()
            val (renewalMarks, renewals) = WeeklyRenewals.evaluate(current.weeklyRenewalMarks, outcome.snapshot, now)
            current.copy(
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
                if (fired.isNotEmpty()) alerts += it to fired
                if (renewals.isNotEmpty()) weeklyAlerts += it to renewals
            }
        }
        is Outcome.Failure -> current.copy(
            credential = outcome.credential ?: current.credential,
            lastError = outcome.message,
            needsReauth = outcome.isAuthFailure,
            retryAfterMillis = outcome.retryAfterMillis,
        )
    }

    private data class FetchedRefresh(
        val id: String,
        val account: Account,
        val generation: Long,
        val outcome: Outcome,
    )

    private data class RefreshCallbacks(
        val alerts: List<Pair<Account, List<QuotaAlert>>>,
        val weeklyRenewals: List<Pair<Account, List<WeeklyRenewalReminder>>>,
    ) {
        fun dispatch(
            onAlerts: (Account, List<QuotaAlert>) -> Unit,
            onWeeklyRenewals: (Account, List<WeeklyRenewalReminder>) -> Unit,
        ) {
            alerts.forEach { (account, fired) -> onAlerts(account, fired) }
            weeklyRenewals.forEach { (account, reminders) -> onWeeklyRenewals(account, reminders) }
        }
    }

    private sealed interface Outcome {
        val credentialRotated: Boolean

        data class Success(
            val credential: Credential,
            val snapshot: UsageSnapshot,
            override val credentialRotated: Boolean = false,
        ) : Outcome

        data class Failure(
            val message: String,
            val credential: Credential?,
            val retryAfterMillis: Long? = null,
            val isAuthFailure: Boolean = false,
            override val credentialRotated: Boolean = false,
        ) : Outcome
    }

    private fun read(account: Account): Outcome {
        var credential = account.credential
        var refreshed = false
        return try {
            if (login.needsRefresh(credential, clock())) {
                credential = login.refresh(account.provider, credential)
                refreshed = true
            }
            val snapshot = try {
                usage.fetch(account.provider, credential, account.id)
            } catch (error: ProviderException) {
                // An access token can be revoked before its stated expiry; one refresh is worth trying.
                if (!error.isAuthFailure || refreshed || credential.refreshToken == null) throw error
                credential = login.refresh(account.provider, credential)
                refreshed = true
                usage.fetch(account.provider, credential, account.id)
            }
            Outcome.Success(credential, snapshot, credentialRotated = refreshed)
        } catch (error: ProviderException) {
            log("${account.provider.displayName} refresh failed (HTTP ${error.statusCode ?: "-"})", null)
            // Claude limits its usage endpoint hard; the desktop app also waits an hour after a 429.
            val wait = if (account.provider == Provider.CLAUDE) 3_600_000L else 15 * 60_000L
            Outcome.Failure(
                error.message ?: "Falha ao atualizar.",
                credential.takeIf { refreshed },
                if (error.statusCode == 429) clock() + wait else null,
                isAuthFailure = error.isAuthFailure,
                credentialRotated = refreshed,
            )
        } catch (error: RuntimeException) {
            log("${account.provider.displayName} refresh failed", error)
            Outcome.Failure(
                "Falha inesperada ao atualizar. Tente de novo.",
                credential.takeIf { refreshed },
                credentialRotated = refreshed,
            )
        }
    }
}
