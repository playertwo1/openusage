package com.openusage.companion

import com.openusage.companion.network.LanCompanionClient
import com.openusage.companion.network.LanCompanionProtocol
import com.openusage.companion.network.LanSnapshotResult
import com.openusage.companion.network.LanTransport
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import java.security.SecureRandom
import java.time.Instant

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class LanCompanionClientTest {
    // Shared vector with Windows LanCompanionChecks, computed independently in Python.
    private val token = "lan-test-token-0123456789"
    private val hostId = "host-lan-test"
    private val ts = 1796128860L
    private val nonce = "AAAAAAAAAAAAAAAAAAAAAA=="
    private val sealedEmptyIv = "7cQhD1wndrsKrLdOQ/amCephiYgG+RPYVOWGPEVNCUCIiAA="

    /** Deterministic "random" so the nonce is 16 zero bytes. */
    private val zeroRandom = object : SecureRandom() {
        override fun nextBytes(bytes: ByteArray) = bytes.fill(0)
    }

    private class FakeLan(
        val discovered: String?,
        val reply: (JSONObject) -> JSONObject,
    ) : LanTransport {
        val requests = mutableListOf<Pair<String, JSONObject>>()
        var discoveries = 0
        override fun discover(hostId: String, timeoutMs: Int): String? { discoveries++; return discovered }
        override fun exchange(address: String, request: ByteArray, timeoutMs: Int): ByteArray {
            val json = JSONObject(String(request, Charsets.UTF_8))
            requests += address to json
            return reply(json).toString().toByteArray(Charsets.UTF_8)
        }
    }

    @Test
    fun macAndDecryptionMatchCrossPlatformVector() {
        val key = LanCompanionProtocol.key(token)
        assertEquals("dr4HxRRyhAMU7zzMHRuwjbg4KFTQ8oxqv2VWZ+hIwEA=", LanCompanionProtocol.mac(key, hostId, ts, nonce))
        assertEquals("""{"schemaVersion":1}""", LanCompanionProtocol.open(key, nonce, "AAAAAAAAAAAAAAAA", sealedEmptyIv))
    }

    @Test
    fun discoversSignsAndDecryptsWithoutSendingToken() {
        val lan = FakeLan("192.168.18.165") {
            JSONObject().put("ok", true).put("iv", "AAAAAAAAAAAAAAAA").put("data", sealedEmptyIv)
        }
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
        val result = client.fetchSnapshot(hostId, listOf(token))
        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.165"), result)
        val sent = lan.requests.single().second
        assertEquals("dr4HxRRyhAMU7zzMHRuwjbg4KFTQ8oxqv2VWZ+hIwEA=", sent.getString("mac"))
        assertFalse(sent.toString().contains(token))

        // Second refresh reuses the known address without a new broadcast.
        client.fetchSnapshot(hostId, listOf(token))
        assertEquals(1, lan.discoveries)
    }

    @Test
    fun forgedReplyIsRejectedAndOtherTokenIsTried() {
        val lan = FakeLan("10.0.0.2") { req ->
            if (req.getString("mac") == LanCompanionProtocol.mac(LanCompanionProtocol.key(token), hostId, ts, nonce)) {
                JSONObject().put("ok", true).put("iv", "AAAAAAAAAAAAAAAA").put("data", sealedEmptyIv)
            } else {
                JSONObject().put("ok", false).put("error", "unauthorized")
            }
        }
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
        val result = client.fetchSnapshot(hostId, listOf("old-token-000000000000", token))
        assertTrue(result is LanSnapshotResult.Success)
        assertEquals(2, lan.requests.size)

        val forger = FakeLan("10.0.0.3") { JSONObject().put("ok", true).put("iv", "AAAAAAAAAAAAAAAA").put("data", sealedEmptyIv) }
        val forged = LanCompanionClient(forger, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
            .fetchSnapshot(hostId, listOf("attacker-does-not-know-k"))
        assertTrue(forged is LanSnapshotResult.Error)
    }

    @Test
    fun noPcOnTheWifiIsNotFound() {
        val client = LanCompanionClient(FakeLan(null) { error("unreachable") })
        assertEquals(LanSnapshotResult.NotFound, client.fetchSnapshot(hostId, listOf(token)))
    }
}
