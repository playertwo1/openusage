package com.openusage.mobile.core

import kotlinx.coroutines.async
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.Socket

class LoginTest {
    @Test
    fun pkceMatchesRfc7636Example() {
        assertEquals("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"))
    }

    @Test
    fun parsesPastedCallbackUrlAndClaudeCodeState() {
        assertEquals("abc", ProviderLogin.parseAuthorizationCode("http://localhost:1455/auth/callback?code=abc&state=s1", "s1"))
        assertEquals("xyz", ProviderLogin.parseAuthorizationCode("  xyz#s2 ", "s2"))
        assertThrows(ProviderException::class.java) { ProviderLogin.parseAuthorizationCode("xyz#other", "s2") }
        assertThrows(ProviderException::class.java) {
            ProviderLogin.parseAuthorizationCode("http://localhost/cb?code=a&state=s&state=t", "s")
        }
    }

    @Test
    fun authorizeUrlsCarryProviderSpecificParameters() {
        val login = ProviderLogin(ProviderApi(FakeHttp()))
        val pkce = Pkce("v", "c")
        val claude = login.authorizeUrl(Provider.CLAUDE, "http://localhost:5/callback", "st", pkce)
        assertTrue(claude.startsWith("https://claude.ai/oauth/authorize?client_id=9d1c250a"))
        assertTrue(claude.contains("scope=user%3Aprofile") && claude.contains("code=true"))
        val google = login.authorizeUrl(Provider.ANTIGRAVITY, "http://localhost:51121/oauth-callback", "st", pkce)
        assertTrue(google.contains("access_type=offline") && google.contains("prompt=consent"))
        val codex = login.authorizeUrl(Provider.CODEX, "http://localhost:1455/auth/callback", "st", pkce)
        assertTrue(codex.contains("codex_cli_simplified_flow=true") && codex.contains("code_challenge_method=S256"))
    }

    @Test
    fun loopbackIgnoresWrongStateAndReturnsTheRightCode() = runBlocking<Unit> {
        LoopbackServer("good", 0, "/callback").use { server ->
            fun hit(path: String): String = Socket("127.0.0.1", server.port).use { socket ->
                socket.getOutputStream().write("GET $path HTTP/1.1\r\nHost: localhost\r\n\r\n".toByteArray())
                socket.getInputStream().readBytes().toString(Charsets.UTF_8)
            }
            val waiting = async(kotlinx.coroutines.Dispatchers.IO) { server.awaitCode() }
            assertTrue(hit("/callback?code=bad&state=evil").startsWith("HTTP/1.1 400"))
            assertTrue(hit("/other?code=x&state=good").startsWith("HTTP/1.1 404"))
            assertTrue(hit("/callback?code=the-code&state=good").startsWith("HTTP/1.1 200"))
            assertEquals("the-code", withTimeout(5_000) { waiting.await() })
        }
    }

    @Test
    fun claudeExchangeSendsJsonAndNamesTheAccount() {
        val http = FakeHttp()
            .on(ProviderLogin.CLAUDE_TOKEN, body = """{"access_token":"at","refresh_token":"rt","expires_in":3600}""")
            .on(ProviderLogin.CLAUDE_PROFILE, body = """{"account":{"email":"a@b.c","uuid":"u1"},"organization":{"uuid":"o1"}}""")
        val login = ProviderLogin(ProviderApi(http)) { 1_000L }
        val signIn = login.startBrowser(Provider.CLAUDE)
        val result = login.completeBrowser(signIn, "code1")
        assertEquals("a@b.c", result.label)
        assertEquals("u1/o1", result.credential.extras[Credential.IDENTITY])
        assertEquals(1_000L + 3_600_000, result.credential.expiresAtMillis)
        val tokenRequest = http.sent.first()
        assertTrue(tokenRequest.body!!.contains("\"code_verifier\""))
        assertEquals("application/json", tokenRequest.headers["Content-Type"])
    }

    @Test
    fun grokDevicePollWaitsThenCompletes() {
        var polls = 0
        val access = jwt("""{"sub":"x1","email":"g@x.ai"}""")
        val http = FakeHttp()
            .on("https://auth.x.ai/oauth2/device/code", body = """{"device_code":"dc","user_code":"ABCD","verification_uri":"https://accounts.x.ai/device","expires_in":600,"interval":1}""")
            .on(ProviderLogin.GROK_TOKEN) {
                polls++
                if (polls == 1) HttpResponse(400, """{"error":"authorization_pending"}""")
                else HttpResponse(200, """{"access_token":"$access","refresh_token":"r","expires_in":100}""")
            }
        val login = ProviderLogin(ProviderApi(http))
        val signIn = login.startDevice(Provider.GROK)
        assertEquals("ABCD", signIn.userCode)
        assertEquals(ProviderLogin.DevicePoll.Pending, login.pollDevice(signIn))
        val done = login.pollDevice(signIn) as ProviderLogin.DevicePoll.Done
        assertEquals("g@x.ai", done.result.label)
        assertEquals("x1", done.result.credential.extras[Credential.IDENTITY])
    }

    @Test
    fun codexDeviceTreatsForbiddenAsPendingAndExchangesTheCode() {
        var polls = 0
        val access = jwt("""{"https://api.openai.com/auth":{"chatgpt_account_id":"acc"}}""")
        val id = jwt("""{"email":"c@o.com"}""")
        val http = FakeHttp()
            .on("https://auth.openai.com/api/accounts/deviceauth/usercode", body = """{"device_auth_id":"d1","user_code":"WXYZ","interval":"5"}""")
            .on("https://auth.openai.com/api/accounts/deviceauth/token") {
                polls++
                if (polls == 1) HttpResponse(403, "") else HttpResponse(200, """{"authorization_code":"ac","code_verifier":"cv"}""")
            }
            .on(ProviderLogin.CODEX_TOKEN, body = """{"access_token":"$access","id_token":"$id","refresh_token":"r"}""")
        val login = ProviderLogin(ProviderApi(http))
        val signIn = login.startDevice(Provider.CODEX)
        assertEquals(ProviderLogin.DevicePoll.Pending, login.pollDevice(signIn))
        val done = login.pollDevice(signIn) as ProviderLogin.DevicePoll.Done
        assertEquals("c@o.com", done.result.label)
        assertEquals("acc", done.result.credential.extras[Credential.CHATGPT_ACCOUNT_ID])
        assertTrue(http.sent.last().body!!.contains("redirect_uri=https%3A%2F%2Fauth.openai.com%2Fdeviceauth%2Fcallback"))
    }

    @Test
    fun refreshKeepsTheOldRefreshTokenWhenTheProviderSendsNone() {
        val http = FakeHttp().on(ProviderLogin.GOOGLE_TOKEN, body = """{"access_token":"new"}""")
        val login = ProviderLogin(ProviderApi(http)) { 0L }
        val refreshed = login.refresh(Provider.ANTIGRAVITY, Credential("old", "keep", 0L, mapOf("k" to "v")))
        assertEquals("new", refreshed.accessToken)
        assertEquals("keep", refreshed.refreshToken)
        assertEquals(3_600_000L, refreshed.expiresAtMillis)
        assertEquals("v", refreshed.extras["k"])
        assertTrue(http.sent.single().body!!.contains("client_secret="))
    }

    @Test
    fun needsRefreshFiveMinutesBeforeExpiry() {
        val login = ProviderLogin(ProviderApi(FakeHttp()))
        assertTrue(login.needsRefresh(Credential("a", "r", 1_000_000), now = 1_000_000 - 60_000))
        assertFalse(login.needsRefresh(Credential("a", "r", 10_000_000), now = 0))
        assertFalse(login.needsRefresh(Credential("a", null, 0), now = 10))
    }
}
