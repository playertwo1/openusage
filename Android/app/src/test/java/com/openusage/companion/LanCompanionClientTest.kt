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
    private val zeroRandom =
        object : SecureRandom() {
            override fun nextBytes(bytes: ByteArray) = bytes.fill(0)
        }

    private class FakeLan(
        val discovered: String?,
        val reply: (JSONObject) -> JSONObject,
    ) : LanTransport {
        val requests = mutableListOf<Pair<String, JSONObject>>()
        var discoveries = 0

        override fun discover(
            hostId: String,
            timeoutMs: Int,
        ): String? {
            discoveries++
            return discovered
        }

        override fun exchange(
            address: String,
            request: ByteArray,
            timeoutMs: Int,
        ): ByteArray {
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
        val lan =
            FakeLan("192.168.18.165") {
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
        val lan =
            FakeLan("10.0.0.2") { req ->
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
        val forged =
            LanCompanionClient(forger, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
                .fetchSnapshot(hostId, listOf("attacker-does-not-know-k"))
        assertTrue(forged is LanSnapshotResult.Error)
    }

    @Test
    fun noPcOnTheWifiIsNotFound() {
        val client = LanCompanionClient(FakeLan(null) { error("unreachable") })
        assertEquals(LanSnapshotResult.NotFound, client.fetchSnapshot(hostId, listOf(token)))
    }

    private fun okReply(): JSONObject = JSONObject().put("ok", true).put("iv", "AAAAAAAAAAAAAAAA").put("data", sealedEmptyIv)

    private class RoutingFakeLan(
        private val onDiscover: (String) -> String?,
        private val onExchange: (String, JSONObject) -> JSONObject,
    ) : LanTransport {
        val discoveredHostIds = mutableListOf<String>()
        val requests = mutableListOf<Pair<String, JSONObject>>()

        override fun discover(
            hostId: String,
            timeoutMs: Int,
        ): String? {
            discoveredHostIds += hostId
            return onDiscover(hostId)
        }

        override fun exchange(
            address: String,
            request: ByteArray,
            timeoutMs: Int,
        ): ByteArray {
            val json = JSONObject(String(request, Charsets.UTF_8))
            requests += address to json
            return onExchange(address, json).toString().toByteArray(Charsets.UTF_8)
        }
    }

    @Test
    fun switchingHostIdOnOneClientSkipsStaleCacheAndRediscovers() {
        val hostB = "host-lan-other"
        val lan =
            RoutingFakeLan(
                onDiscover = { id ->
                    when (id) {
                        hostId -> "192.168.18.10"
                        hostB -> "192.168.18.20"
                        else -> null
                    }
                },
                onExchange = { address, req ->
                    when (address) {
                        "192.168.18.10" -> if (req.getString("hostId") == hostId) okReply() else JSONObject().put("ok", false).put("error", "host_mismatch")
                        "192.168.18.20" -> if (req.getString("hostId") == hostB) okReply() else JSONObject().put("ok", false).put("error", "host_mismatch")
                        else -> error("unexpected address $address")
                    }
                },
            )
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)

        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.10"), client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.20"), client.fetchSnapshot(hostB, listOf(token)))

        assertEquals(listOf(hostId, hostB), lan.discoveredHostIds)
        assertEquals(listOf("192.168.18.10", "192.168.18.20"), lan.requests.map { it.first })

        // Subsequent refresh for hostB reuses its cached address without rediscovering.
        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.20"), client.fetchSnapshot(hostB, listOf(token)))
        assertEquals(listOf(hostId, hostB), lan.discoveredHostIds)
    }

    @Test
    fun cachedHostMismatchClearsCacheAndRecoversViaDiscovery() {
        var currentHostIp = "192.168.18.10"
        val lan =
            RoutingFakeLan(
                onDiscover = { currentHostIp },
                onExchange = { address, _ ->
                    if (address == currentHostIp) {
                        okReply()
                    } else {
                        JSONObject().put("ok", false).put("error", "host_mismatch")
                    }
                },
            )
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)

        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.10"), client.fetchSnapshot(hostId, listOf(token)))

        // DHCP swap: another PC now holds .10 and replies host_mismatch; our PC moved to .25.
        currentHostIp = "192.168.18.25"
        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.25"), client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(2, lan.discoveredHostIds.size)
        assertEquals(listOf("192.168.18.10", "192.168.18.10", "192.168.18.25"), lan.requests.map { it.first })

        // Next refresh uses the newly cached .25 without another discovery.
        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.25"), client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(2, lan.discoveredHostIds.size)
    }

    @Test
    fun cachedHostMismatchReturnsNotFoundAndClearsCacheWhenDiscoveryFindsNothing() {
        var discoveredIp: String? = "192.168.18.10"
        var oldIpMismatched = false
        val lan =
            RoutingFakeLan(
                onDiscover = { discoveredIp },
                onExchange = { _, _ ->
                    if (oldIpMismatched) {
                        JSONObject().put("ok", false).put("error", "host_mismatch")
                    } else {
                        okReply()
                    }
                },
            )
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)

        assertEquals(LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.10"), client.fetchSnapshot(hostId, listOf(token)))

        oldIpMismatched = true
        discoveredIp = null
        assertEquals(LanSnapshotResult.NotFound, client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(2, lan.discoveredHostIds.size)

        // Stale cache was cleared, so a subsequent refresh goes straight to discovery without re-probing .10.
        assertEquals(LanSnapshotResult.NotFound, client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(3, lan.discoveredHostIds.size)
        assertEquals(2, lan.requests.size)
    }

    @Test
    fun discoveredHostMismatchReturnsErrorWithoutCachingOrLooping() {
        val lan =
            RoutingFakeLan(
                onDiscover = { "192.168.18.99" },
                onExchange = { _, _ -> JSONObject().put("ok", false).put("error", "host_mismatch") },
            )
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)

        assertEquals(
            LanSnapshotResult.Error("PC recusou a leitura pelo Wi-Fi."),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals(1, lan.discoveredHostIds.size)
        assertEquals(1, lan.requests.size)

        // Address was not cached, so next call discovers again rather than skipping discovery.
        assertEquals(
            LanSnapshotResult.Error("PC recusou a leitura pelo Wi-Fi."),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals(2, lan.discoveredHostIds.size)
    }

    @Test
    fun forgedAndErrorRepliesDoNotPopulateCache() {
        val forgedLan = FakeLan("10.0.0.3") { okReply() }
        val forgedClient = LanCompanionClient(forgedLan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
        assertTrue(forgedClient.fetchSnapshot(hostId, listOf("attacker-does-not-know-k")) is LanSnapshotResult.Error)
        assertTrue(forgedClient.fetchSnapshot(hostId, listOf("attacker-does-not-know-k")) is LanSnapshotResult.Error)
        assertEquals(2, forgedLan.discoveries)

        for (errorCode in listOf("unauthorized", "initializing", "stale", "disabled")) {
            val errorLan = FakeLan("10.0.0.4") { JSONObject().put("ok", false).put("error", errorCode) }
            val errorClient = LanCompanionClient(errorLan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
            errorClient.fetchSnapshot(hostId, listOf(token))
            errorClient.fetchSnapshot(hostId, listOf(token))
            assertEquals("Expected $errorCode reply not to cache address", 2, errorLan.discoveries)
        }
    }

    @Test
    fun cachedHostErrorRepliesReturnImmediatelyWithoutDiscovery() {
        var replyMode = "ok"
        val lan =
            RoutingFakeLan(
                onDiscover = { "192.168.18.10" },
                onExchange = { _, _ ->
                    if (replyMode == "ok") okReply() else JSONObject().put("ok", false).put("error", replyMode)
                },
            )
        val client = LanCompanionClient(lan, clock = { Instant.ofEpochSecond(ts) }, random = zeroRandom)
        assertTrue(client.fetchSnapshot(hostId, listOf(token)) is LanSnapshotResult.Success)
        assertEquals(1, lan.discoveredHostIds.size)

        replyMode = "disabled"
        assertEquals(
            LanSnapshotResult.Error("Wi-Fi local desligado no OpenUsage Windows."),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        replyMode = "stale"
        assertEquals(
            LanSnapshotResult.Error("Relógio do celular e do PC divergem."),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        replyMode = "initializing"
        assertEquals(LanSnapshotResult.WarmingUp, client.fetchSnapshot(hostId, listOf(token)))
        replyMode = "unauthorized"
        assertEquals(LanSnapshotResult.Unauthorized, client.fetchSnapshot(hostId, listOf(token)))
        assertEquals(1, lan.discoveredHostIds.size)
    }

    @Test
    fun persistedAddressIsReusedAcrossFreshClientInstancesWithoutDiscovery() {
        val persisted = mutableMapOf<String, String>()
        val lan = FakeLan("192.168.18.42") { okReply() }

        val firstClient =
            LanCompanionClient(
                transport = lan,
                clock = { Instant.ofEpochSecond(ts) },
                random = zeroRandom,
                loadCachedAddress = { persisted[it] },
                saveCachedAddress = { id, addr ->
                    if (addr == null) persisted.remove(id) else persisted[id] = addr
                },
            )
        assertEquals(
            LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.42"),
            firstClient.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals(1, lan.discoveries)
        assertEquals("192.168.18.42", persisted[hostId])

        // Simulates a fresh 15-minute WorkManager run with a new LanCompanionClient instance.
        val secondClient =
            LanCompanionClient(
                transport = lan,
                clock = { Instant.ofEpochSecond(ts) },
                random = zeroRandom,
                loadCachedAddress = { persisted[it] },
                saveCachedAddress = { id, addr ->
                    if (addr == null) persisted.remove(id) else persisted[id] = addr
                },
            )
        assertEquals(
            LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.42"),
            secondClient.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals("Fresh client must reuse persisted IP without UDP discovery", 1, lan.discoveries)
        assertEquals(listOf("192.168.18.42", "192.168.18.42"), lan.requests.map { it.first })
    }

    @Test
    fun stalePersistedAddressIsEvictedOnConnectionFailureAndRediscovered() {
        val persisted = mutableMapOf(hostId to "192.168.18.10")
        val saveEvents = mutableListOf<Pair<String, String?>>()
        var discoveredIp: String? = "192.168.18.55"
        val lan =
            RoutingFakeLan(
                onDiscover = { discoveredIp },
                onExchange = { address, _ ->
                    if (address == "192.168.18.55") {
                        okReply()
                    } else {
                        throw java.net.ConnectException("Connection refused: $address")
                    }
                },
            )

        val client =
            LanCompanionClient(
                transport = lan,
                clock = { Instant.ofEpochSecond(ts) },
                random = zeroRandom,
                loadCachedAddress = { persisted[it] },
                saveCachedAddress = { id, addr ->
                    saveEvents += id to addr
                    if (addr == null) persisted.remove(id) else persisted[id] = addr
                },
            )
        assertEquals(
            LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.55"),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals(listOf(hostId to null, hostId to "192.168.18.55"), saveEvents)
        assertEquals("192.168.18.55", persisted[hostId])
        assertEquals(listOf(hostId), lan.discoveredHostIds)

        // When persisted IP fails and discovery finds nothing, persisted entry stays cleared.
        discoveredIp = null
        val offlineLan =
            RoutingFakeLan(
                onDiscover = { null },
                onExchange = { address, _ -> throw java.net.ConnectException("Unreachable: $address") },
            )
        val offlineClient =
            LanCompanionClient(
                transport = offlineLan,
                clock = { Instant.ofEpochSecond(ts) },
                random = zeroRandom,
                loadCachedAddress = { persisted[it] },
                saveCachedAddress = { id, addr ->
                    if (addr == null) persisted.remove(id) else persisted[id] = addr
                },
            )
        assertEquals(LanSnapshotResult.NotFound, offlineClient.fetchSnapshot(hostId, listOf(token)))
        assertFalse(persisted.containsKey(hostId))
    }

    @Test
    fun stalePersistedAddressIsEvictedOnHostMismatchAndReplacedAfterDiscovery() {
        val persisted = mutableMapOf(hostId to "192.168.18.10")
        val saveEvents = mutableListOf<Pair<String, String?>>()
        val lan =
            RoutingFakeLan(
                onDiscover = { "192.168.18.77" },
                onExchange = { address, _ ->
                    if (address == "192.168.18.77") {
                        okReply()
                    } else {
                        JSONObject().put("ok", false).put("error", "host_mismatch")
                    }
                },
            )

        val client =
            LanCompanionClient(
                transport = lan,
                clock = { Instant.ofEpochSecond(ts) },
                random = zeroRandom,
                loadCachedAddress = { persisted[it] },
                saveCachedAddress = { id, addr ->
                    saveEvents += id to addr
                    if (addr == null) persisted.remove(id) else persisted[id] = addr
                },
            )
        assertEquals(
            LanSnapshotResult.Success("""{"schemaVersion":1}""", "192.168.18.77"),
            client.fetchSnapshot(hostId, listOf(token)),
        )
        assertEquals(listOf(hostId to null, hostId to "192.168.18.77"), saveEvents)
        assertEquals("192.168.18.77", persisted[hostId])
    }
}
