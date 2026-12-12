package com.openusage.mobile.core

import kotlinx.coroutines.test.runTest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class AccountRepositoryTest {
    private val codexUsage = """{"rate_limit":{"primary_window":{"used_percent":7,"limit_window_seconds":18000}}}"""

    private fun repository(http: FakeHttp, store: SecretStore = MemorySecretStore(), now: Long = 10_000_000L): AccountRepository {
        val api = ProviderApi(http)
        return AccountRepository(store, ProviderLogin(api) { now }, UsageService(api) { now }, clock = { now })
    }

    @Test
    fun addsAtTheBottomAndReplacesTheSameAccount() = runTest {
        val repo = repository(FakeHttp())
        repo.add(Provider.CLAUDE, LoginResult("a", Credential("1", extras = mapOf(Credential.IDENTITY to "x"))))
        repo.add(Provider.GROK, LoginResult("b", Credential("2", extras = mapOf(Credential.IDENTITY to "y"))))
        repo.add(Provider.CLAUDE, LoginResult("a2", Credential("3", extras = mapOf(Credential.IDENTITY to "x"))))
        assertEquals(listOf("a2", "b"), repo.accounts.value.map { it.label })
        assertEquals("3", repo.accounts.value[0].credential.accessToken)
    }

    @Test
    fun persistsAndReloads() = runTest {
        val store = MemorySecretStore()
        repository(FakeHttp(), store).add(Provider.CODEX, LoginResult("c", Credential("t", "r", 5)))
        val reloaded = repository(FakeHttp(), store).accounts.value.single()
        assertEquals("c", reloaded.label)
        assertEquals("r", reloaded.credential.refreshToken)
    }

    @Test
    fun refreshesAnExpiringTokenBeforeReading() = runTest {
        val http = FakeHttp()
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh","expires_in":3600}""")
            .on("https://chatgpt.com/backend-api/wham/usage", body = codexUsage)
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("stale", "r", 10_000_000L)))
        repo.refresh(account.id)
        val updated = repo.accounts.value.single()
        assertEquals("fresh", updated.credential.accessToken)
        assertEquals("r", updated.credential.refreshToken)
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals("Bearer fresh", http.sent.last().headers["Authorization"])
        assertNull(updated.lastError)
    }

    @Test
    fun retriesOnceAfterAnUnexpectedUnauthorized() = runTest {
        var reads = 0
        val http = FakeHttp()
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"fresh"}""")
            .on("https://chatgpt.com/backend-api/wham/usage") {
                reads++
                if (reads == 1) HttpResponse(401, "") else HttpResponse(200, codexUsage)
            }
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("old", "r", null)))
        repo.refresh(account.id)
        assertEquals("fresh", repo.accounts.value.single().credential.accessToken)
        assertEquals(2, reads)
    }

    @Test
    fun aFailureKeepsTheLastSnapshotAndShowsTheReason() = runTest {
        var fail = false
        val http = FakeHttp().on("https://chatgpt.com/backend-api/wham/usage") {
            if (fail) HttpResponse(429, "") else HttpResponse(200, codexUsage)
        }
        val repo = repository(http)
        val account = repo.add(Provider.CODEX, LoginResult("c", Credential("t")))
        repo.refresh(account.id)
        fail = true
        repo.refresh(account.id)
        val updated = repo.accounts.value.single()
        assertEquals(7.0, updated.lastSnapshot!!.metrics.single().value, 0.0)
        assertEquals("O provedor está limitando as consultas. Tente mais tarde.", updated.lastError)
    }
}
