package com.openusage.mobile.core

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
    private val stateMutex = Mutex()
    private val persistMutex = Mutex()
    private val refreshLocks = ConcurrentHashMap<String, Mutex>()
    private val credentialGenerations = mutableMapOf<String, Long>()
    private var stateVersion = 0L
    private var persistedVersion = 0L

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

    private data class Mutation<T>(
        val accounts: List<Account>,
        val value: T,
        val onCommitted: () -> Unit = {},
    )

    private suspend fun <T> persistMutation(
        compute: (List<Account>) -> Mutation<T>?,
    ): T? {
        currentCoroutineContext().ensureActive()
        val result = withContext(NonCancellable) {
            persistMutex.withLock {
                val (candidate, baseVersion, firstMutation) = stateMutex.withLock {
                    val mutation = compute(state.value) ?: return@withLock null
                    Triple(mutation.accounts, stateVersion, mutation)
                } ?: return@withLock null

                val encoded = LenientJson.encodeToString(StoredAccounts.serializer(), StoredAccounts(accounts = candidate))
                withContext(ioDispatcher) { store.write(encoded) }

                val (committedValue, needsFollowUpWrite) = stateMutex.withLock {
                    if (stateVersion == baseVersion) {
                        state.value = candidate
                        stateVersion += 1L
                        persistedVersion = stateVersion
                        firstMutation.onCommitted()
                        firstMutation.value to false
                    } else {
                        val rebased = compute(state.value)
                        if (rebased != null) {
                            state.value = rebased.accounts
                            stateVersion += 1L
                            rebased.onCommitted()
                            rebased.value to true
                        } else {
                            firstMutation.value to true
                        }
                    }
                }
                if (needsFollowUpWrite) {
                    persistDirtyLocked()
                }
                committedValue
            }
        }
        currentCoroutineContext().ensureActive()
        return result
    }

    private suspend fun persistDirtyState() {
        currentCoroutineContext().ensureActive()
        withContext(NonCancellable) {
            persistMutex.withLock {
                persistDirtyLocked()
            }
        }
        currentCoroutineContext().ensureActive()
    }

    private suspend fun persistDirtyStateNonCancellable() {
        withContext(NonCancellable) {
            persistMutex.withLock {
                persistDirtyLocked()
            }
        }
    }

    private suspend fun persistDirtyLocked() {
        while (true) {
            val (snapshot, version) = stateMutex.withLock {
                if (persistedVersion >= stateVersion) return
                state.value to stateVersion
            }
            val encoded = LenientJson.encodeToString(StoredAccounts.serializer(), StoredAccounts(accounts = snapshot))
            withContext(ioDispatcher) { store.write(encoded) }
            stateMutex.withLock {
                if (version > persistedVersion) persistedVersion = version
            }
        }
    }

    /** Adds a signed-in account at the bottom. Signing in to an account already in the list replaces its sign-in. */
    suspend fun add(provider: Provider, result: LoginResult, targetAccountId: String? = null): Account {
        val newId = UUID.randomUUID().toString()
        val identity = result.credential.identity()
        return persistMutation { current ->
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
            ) ?: Account(newId, provider, result.label, result.credential)
            val next = if (existing != null) current.map { if (it.id == existing.id) account else it } else current + account
            Mutation(
                accounts = next,
                value = account,
                onCommitted = {
                    if (existing != null) {
                        credentialGenerations[existing.id] = (credentialGenerations[existing.id] ?: 0L) + 1L
                        usage.forgetAccount(existing.id)
                    }
                },
            )
        }!!
    }

    private fun Credential.identity(): String? = extras[Credential.IDENTITY]?.takeIf { it.isNotBlank() }

    suspend fun remove(id: String) {
        persistMutation { current ->
            Mutation(
                accounts = current.filterNot { it.id == id },
                value = Unit,
                onCommitted = {
                    refreshLocks.remove(id)
                    credentialGenerations.remove(id)
                    usage.forgetAccount(id)
                },
            )
        }
    }

    /** Refreshes every account in parallel; one account's failure shows on its card only. */
    suspend fun refreshAll() {
        currentCoroutineContext().ensureActive()
        val ids = stateMutex.withLock { state.value.map { it.id } }
        if (ids.isEmpty()) return
        val results = coroutineScope {
            ids.map { id -> async { refreshForBatch(id) } }.awaitAll()
        }
        if (results.any { it.updated }) {
            persistDirtyState()
        }
        currentCoroutineContext().ensureActive()
        results.forEach { result ->
            result.alerts?.let { (account, fired) -> onAlerts(account, fired) }
            result.weeklyAlerts?.let { (account, reminders) -> onWeeklyRenewals(account, reminders) }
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
        val now = clock()
        val hasChanges = stateMutex.withLock {
            state.value.any { account ->
                val snapshot = account.lastSnapshot ?: return@any false
                val (marks, _) = WeeklyRenewals.evaluate(account.weeklyRenewalMarks, snapshot, now)
                marks != account.weeklyRenewalMarks
            }
        }
        if (!hasChanges) return
        val callbacks = persistMutation { current ->
            val firedCallbacks = mutableListOf<Pair<Account, List<WeeklyRenewalReminder>>>()
            val updated = current.map { account ->
                val snapshot = account.lastSnapshot ?: return@map account
                val (marks, reminders) = WeeklyRenewals.evaluate(account.weeklyRenewalMarks, snapshot, now)
                if (reminders.isNotEmpty()) firedCallbacks += account to reminders
                account.copy(weeklyRenewalMarks = marks)
            }
            if (updated == current) null else Mutation(updated, firedCallbacks)
        } ?: return
        callbacks.forEach { (account, reminders) -> onWeeklyRenewals(account, reminders) }
    }

    private data class RefreshApplyResult(
        val alerts: Pair<Account, List<QuotaAlert>>? = null,
        val weeklyAlerts: Pair<Account, List<WeeklyRenewalReminder>>? = null,
        val updated: Boolean = false,
    )

    private suspend fun refreshForBatch(id: String): RefreshApplyResult =
        refreshLocks.getOrPut(id) { Mutex() }.withLock {
            currentCoroutineContext().ensureActive()
            val (account, generation) = stateMutex.withLock {
                val current = state.value.firstOrNull { it.id == id } ?: return@withLock null
                val retryAfter = current.retryAfterMillis
                if (retryAfter != null && retryAfter > clock()) return@withLock null
                current to (credentialGenerations[id] ?: 0L)
            } ?: return@withLock RefreshApplyResult()
            val outcome = withContext(ioDispatcher + NonCancellable) { read(account) }
            val rotated = isCredentialRotated(account, outcome)
            if (!rotated) {
                currentCoroutineContext().ensureActive()
            }
            val now = clock()
            val applied = withContext(NonCancellable) {
                val result = stateMutex.withLock {
                    val current = state.value.firstOrNull { it.id == id } ?: return@withLock null
                    if ((credentialGenerations[id] ?: 0L) != generation || current.credential != account.credential) {
                        return@withLock null
                    }
                    val computed = applyOutcome(current, outcome, now)
                    state.value = state.value.map { if (it.id == id) computed.account else it }
                    stateVersion += 1L
                    computed
                } ?: return@withContext RefreshApplyResult()

                if (rotated) {
                    persistDirtyStateNonCancellable()
                }
                RefreshApplyResult(
                    alerts = result.alerts,
                    weeklyAlerts = result.weeklyAlerts,
                    updated = true,
                )
            }
            currentCoroutineContext().ensureActive()
            applied
        }

    private suspend fun refreshLocked(id: String) {
        currentCoroutineContext().ensureActive()
        val (account, generation) = stateMutex.withLock {
            val current = state.value.firstOrNull { it.id == id } ?: return
            val retryAfter = current.retryAfterMillis
            if (retryAfter != null && retryAfter > clock()) return
            current to (credentialGenerations[id] ?: 0L)
        }
        val outcome = withContext(ioDispatcher + NonCancellable) { read(account) }
        val rotated = isCredentialRotated(account, outcome)
        if (!rotated) {
            currentCoroutineContext().ensureActive()
        }
        val now = clock()
        val result = if (rotated) {
            withContext(NonCancellable) {
                persistMutation { currentList ->
                    val current = currentList.firstOrNull { it.id == id } ?: return@persistMutation null
                    if ((credentialGenerations[id] ?: 0L) != generation || current.credential != account.credential) {
                        return@persistMutation null
                    }
                    val computed = applyOutcome(current, outcome, now)
                    Mutation(
                        accounts = currentList.map { if (it.id == id) computed.account else it },
                        value = RefreshApplyResult(computed.alerts, computed.weeklyAlerts, updated = true),
                    )
                }
            }.also { currentCoroutineContext().ensureActive() }
        } else {
            persistMutation { currentList ->
                val current = currentList.firstOrNull { it.id == id } ?: return@persistMutation null
                if ((credentialGenerations[id] ?: 0L) != generation || current.credential != account.credential) {
                    return@persistMutation null
                }
                val computed = applyOutcome(current, outcome, now)
                Mutation(
                    accounts = currentList.map { if (it.id == id) computed.account else it },
                    value = RefreshApplyResult(computed.alerts, computed.weeklyAlerts, updated = true),
                )
            }
        }
        result?.alerts?.let { (updatedAccount, fired) -> onAlerts(updatedAccount, fired) }
        result?.weeklyAlerts?.let { (updatedAccount, reminders) -> onWeeklyRenewals(updatedAccount, reminders) }
    }

    private data class ComputedRefresh(
        val account: Account,
        val alerts: Pair<Account, List<QuotaAlert>>?,
        val weeklyAlerts: Pair<Account, List<WeeklyRenewalReminder>>?,
    )

    private fun isCredentialRotated(account: Account, outcome: Outcome): Boolean = when (outcome) {
        is Outcome.Success -> outcome.credential != account.credential
        is Outcome.Failure -> outcome.credential != null && outcome.credential != account.credential
    }

    private fun applyOutcome(current: Account, outcome: Outcome, now: Long): ComputedRefresh {
        var alerts: Pair<Account, List<QuotaAlert>>? = null
        var weeklyAlerts: Pair<Account, List<WeeklyRenewalReminder>>? = null
        val updated = when (outcome) {
            is Outcome.Success -> {
                val (marks, fired) = QuotaAlerts.evaluate(current.alertMarks, outcome.snapshot, notify = current.lastSnapshot != null)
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
                    if (fired.isNotEmpty()) alerts = it to fired
                    if (renewals.isNotEmpty()) weeklyAlerts = it to renewals
                }
            }
            is Outcome.Failure -> current.copy(
                credential = outcome.credential ?: current.credential,
                lastError = outcome.message,
                needsReauth = outcome.isAuthFailure,
                retryAfterMillis = outcome.retryAfterMillis,
            )
        }
        return ComputedRefresh(updated, alerts, weeklyAlerts)
    }

    private sealed interface Outcome {
        data class Success(val credential: Credential, val snapshot: UsageSnapshot) : Outcome
        data class Failure(
            val message: String,
            val credential: Credential?,
            val retryAfterMillis: Long? = null,
            val isAuthFailure: Boolean = false,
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
            Outcome.Success(credential, snapshot)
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
