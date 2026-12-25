package com.openusage.companion

import android.bluetooth.BluetoothDevice
import android.bluetooth.BluetoothGatt
import android.bluetooth.BluetoothGattCallback
import android.bluetooth.BluetoothGattCharacteristic
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothProfile
import android.bluetooth.le.ScanCallback
import android.bluetooth.le.ScanResult
import android.bluetooth.le.ScanSettings
import android.content.Context
import androidx.test.core.app.ApplicationProvider
import com.openusage.companion.data.ActiveChannel
import com.openusage.companion.data.CompanionSqliteStore
import com.openusage.companion.data.FavoriteMetricRef
import com.openusage.companion.data.LiveCompanionRepository
import com.openusage.companion.data.TransportMode
import com.openusage.companion.network.AndroidBleGattTransport
import com.openusage.companion.network.BleSnapshotManifest
import com.openusage.companion.network.BleSnapshotReassembler
import com.openusage.companion.network.BluetoothCompanionClient
import com.openusage.companion.network.BluetoothCompanionProtocol
import com.openusage.companion.network.BluetoothControlExchange
import com.openusage.companion.network.BluetoothGattTransport
import com.openusage.companion.network.BluetoothPairResult
import com.openusage.companion.network.BluetoothSnapshotResult
import com.openusage.companion.network.CompanionApiClient
import com.openusage.companion.network.CompanionTransport
import com.openusage.companion.network.DiscoveredBluetoothHost
import com.openusage.companion.network.HttpResponseData
import com.openusage.companion.network.ReassemblyResult
import com.openusage.companion.security.SecretVault
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.TimeoutCancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.supervisorScope
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows
import org.robolectric.annotation.Config
import org.robolectric.annotation.Implementation
import org.robolectric.annotation.Implements
import org.robolectric.shadows.ShadowBluetoothGatt
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.MessageDigest
import java.time.Instant
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference

@RunWith(RobolectricTestRunner::class)
@Config(sdk = [34])
class BluetoothCompanionTest {
    private val context: Context
        get() = ApplicationProvider.getApplicationContext()

    private fun buildFrames(
        version: Long,
        payload: ByteArray,
        chunkSize: Int,
    ): List<ByteArray> {
        val totalChunks = maxOf(1, (payload.size + chunkSize - 1) / chunkSize)
        return (0 until totalChunks).map { index ->
            val offset = index * chunkSize
            val len = minOf(chunkSize, maxOf(0, payload.size - offset))
            val buf =
                ByteBuffer
                    .allocate(BluetoothCompanionProtocol.CHUNK_HEADER_BYTES + len)
                    .order(ByteOrder.LITTLE_ENDIAN)
            buf.putInt(version.toInt())
            buf.putShort(index.toShort())
            buf.putShort(totalChunks.toShort())
            buf.putInt(payload.size)
            if (len > 0) buf.put(payload, offset, len)
            buf.array()
        }
    }

    private fun sha256Hex(bytes: ByteArray): String = MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }

    private fun fixtureTwoClaudeThreeAntigravity(observedAt: String = "2026-12-01T12:40:00Z"): String =
        """
        {
          "schemaVersion": 1,
          "generatedAt": "2026-12-01T12:41:00Z",
          "accounts": [
            {
              "accountId": "cl-1",
              "provider": "claude",
              "label": "Conta 1",
              "limits": [
                {"metricId":"session","kind":"session","label":"Session","usedPercent":84,"observedAt":"$observedAt","resetsAt":"2026-12-01T15:00:00Z","windowId":"session:20261201T1500Z","status":"current"}
              ]
            },
            {
              "accountId": "cl-2",
              "provider": "claude",
              "label": "Conta 2",
              "limits": [
                {"metricId":"session","kind":"session","label":"Session","usedPercent":31,"observedAt":"$observedAt","resetsAt":"2026-12-01T16:00:00Z","windowId":"session:20261201T1600Z","status":"current"}
              ]
            },
            {
              "accountId": "ag-1",
              "provider": "antigravity",
              "label": "Conta 1",
              "limits": [
                {"metricId":"gemini-5h","kind":"group","label":"Gemini 5h","usedPercent":42,"observedAt":"$observedAt","resetsAt":"2026-12-01T15:00:00Z","windowId":"gemini-5h:20261201T1500Z","status":"current"}
              ]
            },
            {
              "accountId": "ag-2",
              "provider": "antigravity",
              "label": "Conta 2",
              "limits": [
                {"metricId":"gemini-5h","kind":"group","label":"Gemini 5h","usedPercent":63,"observedAt":"$observedAt","resetsAt":"2026-12-01T15:00:00Z","windowId":"gemini-5h:20261201T1500Z","status":"current"},
                {"metricId":"3p-5h","kind":"group","label":"Claude 5h","usedPercent":77,"observedAt":"$observedAt","resetsAt":"2026-12-01T15:00:00Z","windowId":"3p-5h:20261201T1500Z","status":"current"}
              ]
            },
            {
              "accountId": "ag-3",
              "provider": "antigravity",
              "label": "Conta 3",
              "limits": [
                {"metricId":"gemini-5h","kind":"group","label":"Gemini 5h","usedPercent":19,"observedAt":"$observedAt","resetsAt":"2026-12-01T15:00:00Z","windowId":"gemini-5h:20261201T1500Z","status":"current"}
              ]
            }
          ]
        }
        """.trimIndent()

    @Test
    fun reassemblerValidatesOrderVersionSizeAndIntegrity() {
        val json = fixtureTwoClaudeThreeAntigravity()
        val bytes = json.toByteArray(Charsets.UTF_8)
        val frames = buildFrames(version = 7L, payload = bytes, chunkSize = 96)
        val manifest =
            BleSnapshotManifest(
                hostId = "host-galaxybook",
                version = 7L,
                totalBytes = bytes.size,
                totalChunks = frames.size,
                sha256 = sha256Hex(bytes),
            )

        // Valid multi-chunk reassembly
        val ok = BleSnapshotReassembler.reassembleAll(manifest, frames)
        assertTrue(ok is ReassemblyResult.Complete)
        assertEquals(json, (ok as ReassemblyResult.Complete).json)

        // Out-of-order chunk rejected
        val outOfOrder =
            frames.toMutableList().also {
                val tmp = it[0]
                it[0] = it[1]
                it[1] = tmp
            }
        assertTrue(BleSnapshotReassembler.reassembleAll(manifest, outOfOrder) is ReassemblyResult.Failed)

        // Lost / missing chunk rejected
        val missing = frames.dropLast(1)
        assertTrue(BleSnapshotReassembler.reassembleAll(manifest, missing) is ReassemblyResult.Failed)

        // Truncated / split packet rejected
        val truncated = frames.toMutableList().also { it[0] = it[0].copyOf(8) }
        assertTrue(BleSnapshotReassembler.reassembleAll(manifest, truncated) is ReassemblyResult.Failed)

        // Frozen version changed mid-transfer rejected
        val mixedVersion =
            frames.toMutableList().also {
                val bad = it[1].copyOf()
                ByteBuffer.wrap(bad, 0, 4).order(ByteOrder.LITTLE_ENDIAN).putInt(8)
                it[1] = bad
            }
        assertTrue(BleSnapshotReassembler.reassembleAll(manifest, mixedVersion) is ReassemblyResult.Failed)

        // Oversized (>256 KiB) manifest rejected
        val oversizedManifest = manifest.copy(totalBytes = BluetoothCompanionProtocol.MAX_PAYLOAD_BYTES + 1)
        assertTrue(BleSnapshotReassembler.reassembleAll(oversizedManifest, frames) is ReassemblyResult.Failed)

        // Corrupt payload (SHA-256 mismatch) rejected
        val corrupt =
            frames.toMutableList().also {
                val bad = it[0].copyOf()
                bad[bad.lastIndex] = (bad[bad.lastIndex].toInt() xor 0xFF).toByte()
                it[0] = bad
            }
        assertTrue(BleSnapshotReassembler.reassembleAll(manifest, corrupt) is ReassemblyResult.Failed)
    }

    @Test
    fun bluetoothClientEnforcesEncryptionTimeoutCancellationAndRevocation() =
        runBlocking {
            // Unencrypted link rejected
            val unencryptedClient =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ) = BluetoothControlExchange(
                            controlPayload = """{"ok":true,"op":"pair","hostId":"host-1","deviceId":"dev-1","token":"0123456789abcdef0123456789abcdef"}""".toByteArray(),
                            isEncryptedAndAuthenticated = false,
                        )
                    },
                )
            assertTrue(unencryptedClient.pair("AA:BB:CC:DD:EE:FF", "123456") is BluetoothPairResult.Failed)

            // Revoked / unknown client returns Unauthorized
            val revokedClient =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ) = BluetoothControlExchange("""{"ok":false,"op":"snapshot","error":"unauthorized"}""".toByteArray())
                    },
                )
            assertEquals(
                BluetoothSnapshotResult.Unauthorized,
                revokedClient.fetchSnapshot("AA:BB:CC:DD:EE:FF", "revoked-token", "host-1"),
            )

            // Timeout returns clean Error
            val slowClient =
                BluetoothCompanionClient(
                    transport =
                        object : BluetoothGattTransport {
                            override suspend fun scanForHosts(timeoutMs: Long) = emptyList<DiscoveredBluetoothHost>()

                            override suspend fun exchange(
                                deviceAddress: String,
                                controlWrite: ByteArray,
                                timeoutMs: Long,
                            ): BluetoothControlExchange {
                                delay(5_000L)
                                return BluetoothControlExchange(ByteArray(0))
                            }
                        },
                    defaultTimeoutMs = 50L,
                )
            assertTrue(slowClient.fetchSnapshot("AA:BB:CC:DD:EE:FF", "tok", "host-1", timeoutMs = 50L) is BluetoothSnapshotResult.Error)

            // Cancellation propagates cleanly
            val job =
                async {
                    slowClient.fetchSnapshot("AA:BB:CC:DD:EE:FF", "tok", "host-1", timeoutMs = 10_000L)
                }
            delay(20L)
            job.cancel()
            var cancelled = false
            try {
                job.await()
            } catch (_: CancellationException) {
                cancelled = true
            }
            assertTrue(cancelled)
        }

    @Test
    fun scanHostsReservesHeadroomAndCompletesDelayedTransportWithinTimeout() =
        runBlocking {
            val observedWindows = mutableListOf<Long>()
            val expectedHost = DiscoveredBluetoothHost("11:22:33:44:55:66", "Galaxy Book")
            val client =
                BluetoothCompanionClient(
                    transport =
                        object : BluetoothGattTransport {
                            override suspend fun scanForHosts(timeoutMs: Long): List<DiscoveredBluetoothHost> {
                                observedWindows.add(timeoutMs)
                                delay(timeoutMs)
                                return listOf(expectedHost)
                            }

                            override suspend fun exchange(
                                deviceAddress: String,
                                controlWrite: ByteArray,
                                timeoutMs: Long,
                            ): BluetoothControlExchange = BluetoothControlExchange(ByteArray(0))
                        },
                )

            val defaultWindow = client.computeScanWindowMs(BluetoothCompanionProtocol.DEFAULT_TIMEOUT_MS)
            assertTrue(
                "Default scan window should be positive and below 5000ms, got $defaultWindow",
                defaultWindow in 1L until BluetoothCompanionProtocol.DEFAULT_TIMEOUT_MS,
            )

            val smallWindow = client.computeScanWindowMs(50L)
            assertTrue("Small scan window should be positive and below 50ms, got $smallWindow", smallWindow in 1L until 50L)

            val delayedResult = client.scanHosts(timeoutMs = 200L)
            assertTrue("Expected delayed scan to succeed within outer timeout, got $delayedResult", delayedResult.isSuccess)
            assertEquals(listOf(expectedHost), delayedResult.getOrThrow())
            assertTrue("Expected transport window in 1..199ms, got ${observedWindows[0]}", observedWindows[0] in 1L until 200L)

            val smallTimeoutResult = client.scanHosts(timeoutMs = 50L)
            assertTrue("Expected small-timeout scan to succeed, got $smallTimeoutResult", smallTimeoutResult.isSuccess)
            assertEquals(listOf(expectedHost), smallTimeoutResult.getOrThrow())
            assertTrue("Expected small transport window in 1..49ms, got ${observedWindows[1]}", observedWindows[1] in 1L until 50L)
        }

    @Test
    fun scanHostsTimesOutWhenTransportHangsBeyondOuterGuard() =
        runBlocking {
            val hungClient =
                BluetoothCompanionClient(
                    transport =
                        object : BluetoothGattTransport {
                            override suspend fun scanForHosts(timeoutMs: Long): List<DiscoveredBluetoothHost> {
                                delay(5_000L)
                                return emptyList()
                            }

                            override suspend fun exchange(
                                deviceAddress: String,
                                controlWrite: ByteArray,
                                timeoutMs: Long,
                            ): BluetoothControlExchange = BluetoothControlExchange(ByteArray(0))
                        },
                )

            val startedAtMs = System.currentTimeMillis()
            val result = hungClient.scanHosts(timeoutMs = 60L)
            val elapsedMs = System.currentTimeMillis() - startedAtMs

            assertTrue("Expected hung transport scan to fail", result.isFailure)
            val error = result.exceptionOrNull()
            assertTrue("Expected IllegalStateException, got $error", error is IllegalStateException)
            assertTrue("Expected TimeoutCancellationException cause, got ${error?.cause}", error?.cause is TimeoutCancellationException)
            assertTrue("Expected hung scan to abort promptly, took ${elapsedMs}ms", elapsedMs < 2_000L)
        }

    @Test
    fun androidBleGattTransportScanHonorsSmallWindowDeductsSetupTimeAndStopsScanner() =
        runBlocking {
            val transport = AndroidBleGattTransport(context)
            val adapter = (context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
            val device = adapter.getRemoteDevice("AA:BB:CC:DD:EE:10")
            Shadows.shadowOf(device).setName("Book4 Ultra")
            @Suppress("DEPRECATION")
            val scanResult = ScanResult(device, null, -45, 1_000L)

            val stopCount = AtomicInteger(0)
            val startedAtMs = System.currentTimeMillis()
            val hosts =
                transport.executeBleScan(
                    scanWindowMs = 80L,
                    startScan = { _, _, callback ->
                        callback.onScanResult(ScanSettings.CALLBACK_TYPE_ALL_MATCHES, scanResult)
                    },
                    stopScan = { stopCount.incrementAndGet() },
                )
            val elapsedMs = System.currentTimeMillis() - startedAtMs

            assertEquals(listOf(DiscoveredBluetoothHost("AA:BB:CC:DD:EE:10", "Book4 Ultra")), hosts)
            assertEquals(1, stopCount.get())
            assertTrue("Expected small scan window without 1500ms clamp, took ${elapsedMs}ms", elapsedMs < 1_000L)

            // Setup time already consumed -> returns immediately without waiting full window
            val deductedStopCount = AtomicInteger(0)
            val deductedStartMs = System.currentTimeMillis()
            transport.executeBleScan(
                scanWindowMs = 300L,
                startedAtNanos = System.nanoTime() - TimeUnit.MILLISECONDS.toNanos(350L),
                startScan = { _, _, _ -> },
                stopScan = { deductedStopCount.incrementAndGet() },
            )
            val deductedElapsedMs = System.currentTimeMillis() - deductedStartMs
            assertEquals(1, deductedStopCount.get())
            assertTrue("Expected deducted setup time to skip delay, took ${deductedElapsedMs}ms", deductedElapsedMs < 150L)

            // Coroutine cancellation stops the BLE scanner in finally
            val cancelStopCount = AtomicInteger(0)
            val scanStarted = CompletableDeferred<Unit>()
            val job =
                async(Dispatchers.Default) {
                    transport.executeBleScan(
                        scanWindowMs = 5_000L,
                        startScan = { _, _, _ -> scanStarted.complete(Unit) },
                        stopScan = { cancelStopCount.incrementAndGet() },
                    )
                }
            scanStarted.await()
            job.cancel()
            var cancelled = false
            try {
                job.await()
            } catch (_: CancellationException) {
                cancelled = true
            }
            assertTrue(cancelled)
            assertEquals(1, cancelStopCount.get())
        }

    @Test
    fun androidBleGattTransportScanFailsFastOnScanFailedCallback() =
        runBlocking {
            val transport = AndroidBleGattTransport(context)

            // Asynchronous onScanFailed aborts before the 5000ms window
            val asyncStopCount = AtomicInteger(0)
            val callbackDeferred = CompletableDeferred<ScanCallback>()
            val asyncStartedAtMs = System.currentTimeMillis()
            val asyncFailure =
                supervisorScope {
                    val asyncJob =
                        async(Dispatchers.Default) {
                            transport.executeBleScan(
                                scanWindowMs = 5_000L,
                                startScan = { _, _, callback -> callbackDeferred.complete(callback) },
                                stopScan = { asyncStopCount.incrementAndGet() },
                            )
                        }
                    val callback = callbackDeferred.await()
                    callback.onScanFailed(ScanCallback.SCAN_FAILED_APPLICATION_REGISTRATION_FAILED)
                    runCatching { asyncJob.await() }.exceptionOrNull()
                }
            val asyncElapsedMs = System.currentTimeMillis() - asyncStartedAtMs
            assertTrue("Expected IllegalStateException, got $asyncFailure", asyncFailure is IllegalStateException)
            assertTrue(
                "Expected error code in message, got ${asyncFailure?.message}",
                asyncFailure?.message?.contains(ScanCallback.SCAN_FAILED_APPLICATION_REGISTRATION_FAILED.toString()) == true,
            )
            assertTrue("Expected fast failure without waiting full scan delay, took ${asyncElapsedMs}ms", asyncElapsedMs < 2_000L)
            assertEquals(1, asyncStopCount.get())

            // Synchronous onScanFailed during startScan also fails fast and stops scanner
            val syncStopCount = AtomicInteger(0)
            val syncFailure =
                runCatching {
                    transport.executeBleScan(
                        scanWindowMs = 5_000L,
                        startScan = { _, _, cb -> cb.onScanFailed(ScanCallback.SCAN_FAILED_INTERNAL_ERROR) },
                        stopScan = { syncStopCount.incrementAndGet() },
                    )
                }.exceptionOrNull()
            assertTrue("Expected IllegalStateException, got $syncFailure", syncFailure is IllegalStateException)
            assertTrue(
                "Expected error code in message, got ${syncFailure?.message}",
                syncFailure?.message?.contains(ScanCallback.SCAN_FAILED_INTERNAL_ERROR.toString()) == true,
            )
            assertEquals(1, syncStopCount.get())
        }

    @Test
    fun androidBleGattTransportScanSynchronizesConcurrentOnScanResultWrites() =
        runBlocking {
            val transport = AndroidBleGattTransport(context)
            val adapter = (context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
            val sampleResults =
                (0 until 16).map { idx ->
                    val address = "AA:BB:CC:DD:EE:%02X".format(idx)
                    val device = adapter.getRemoteDevice(address)
                    Shadows.shadowOf(device).setName("Notebook-$idx")
                    @Suppress("DEPRECATION")
                    ScanResult(device, null, -50 - idx, 1_000L + idx)
                }
            val pool = Executors.newFixedThreadPool(4)

            try {
                repeat(10) { round ->
                    val stopCount = AtomicInteger(0)
                    val callbackDeferred = CompletableDeferred<ScanCallback>()
                    val startLatch = CountDownLatch(1)
                    val doneLatch = CountDownLatch(4)
                    val threadError = AtomicReference<Throwable?>(null)

                    val scanJob =
                        async(Dispatchers.Default) {
                            transport.executeBleScan(
                                scanWindowMs = 40L,
                                startScan = { _, _, cb -> callbackDeferred.complete(cb) },
                                stopScan = { stopCount.incrementAndGet() },
                            )
                        }

                    val callback = callbackDeferred.await()
                    repeat(4) { worker ->
                        pool.execute {
                            try {
                                startLatch.await()
                                repeat(50) { step ->
                                    val result = sampleResults[(worker * 4 + step) % sampleResults.size]
                                    callback.onScanResult(ScanSettings.CALLBACK_TYPE_ALL_MATCHES, result)
                                }
                            } catch (t: Throwable) {
                                threadError.compareAndSet(null, t)
                            } finally {
                                doneLatch.countDown()
                            }
                        }
                    }

                    startLatch.countDown()
                    val discovered = scanJob.await()
                    assertTrue("Timed out waiting for callback workers in round $round", doneLatch.await(5, TimeUnit.SECONDS))
                    assertEquals("Unexpected callback thread error in round $round: ${threadError.get()}", null, threadError.get())
                    assertEquals(1, stopCount.get())
                    assertTrue("Expected unique addresses in round $round", discovered.map { it.address }.distinct().size == discovered.size)
                }
            } finally {
                pool.shutdownNow()
            }
        }

    @Test
    fun nearFarSwitchingPreservesHostIdentityAccountsFavoritesDataAgeAndAlertDedup() =
        runBlocking {
            val store = CompanionSqliteStore(context).apply { wipeAll() }
            val vault =
                object : SecretVault {
                    private var token: String? = null
                    private var bleToken: String? = null

                    override fun saveToken(token: String) {
                        this.token = token
                    }

                    override fun readToken(): String? = token

                    override fun saveBluetoothToken(token: String) {
                        this.bleToken = token
                    }

                    override fun readBluetoothToken(): String? = bleToken

                    override fun clearBluetoothToken() {
                        bleToken = null
                    }

                    override fun clear() {
                        token = null
                        bleToken = null
                    }
                }
            val hostId = "host-galaxybook-01"
            val json = fixtureTwoClaudeThreeAntigravity("2026-12-01T12:40:00Z")
            val jsonBytes = json.toByteArray(Charsets.UTF_8)
            var bleInRange = true
            var blePermissionMissing = false
            var bleReturnCorrupt = false
            var tailscaleOnline = true
            var now = Instant.parse("2026-12-01T12:41:00Z")

            val fakeHttp =
                CompanionApiClient(
                    object : CompanionTransport {
                        override fun execute(
                            method: String,
                            url: String,
                            bearerToken: String?,
                            jsonBody: String?,
                        ): HttpResponseData {
                            if (url.endsWith("/pair")) {
                                return HttpResponseData(200, """{"token":"https-token-0123456789abcdef","deviceId":"dev-http","hostId":"$hostId"}""")
                            }
                            if (!tailscaleOnline) error("offline")
                            return HttpResponseData(200, json)
                        }
                    },
                )

            val fakeBle =
                BluetoothCompanionClient(
                    object : BluetoothGattTransport {
                        override suspend fun scanForHosts(timeoutMs: Long) = listOf(DiscoveredBluetoothHost("11:22:33:44:55:66", "Galaxy Book"))

                        override suspend fun exchange(
                            deviceAddress: String,
                            controlWrite: ByteArray,
                            timeoutMs: Long,
                        ): BluetoothControlExchange {
                            if (blePermissionMissing) throw SecurityException("denied")
                            if (!bleInRange) error("out of range")
                            val req = JSONObject(String(controlWrite, Charsets.UTF_8))
                            return when (req.optString("op")) {
                                "pair" ->
                                    BluetoothControlExchange(
                                        """{"ok":true,"op":"pair","hostId":"$hostId","deviceId":"dev-ble","token":"ble-token-0123456789abcdef"}""".toByteArray(),
                                    )
                                else -> {
                                    val frames = buildFrames(version = 1L, payload = jsonBytes, chunkSize = 128)
                                    val manifest =
                                        JSONObject()
                                            .put("ok", true)
                                            .put("op", "snapshot")
                                            .put("hostId", hostId)
                                            .put("version", 1)
                                            .put("totalBytes", jsonBytes.size)
                                            .put("chunkSize", 128)
                                            .put("totalChunks", frames.size)
                                            .put("sha256", sha256Hex(jsonBytes))
                                            .toString()
                                            .toByteArray()
                                    BluetoothControlExchange(
                                        controlPayload = manifest,
                                        dataFrames = if (bleReturnCorrupt) frames.dropLast(1) else frames,
                                    )
                                }
                            }
                        }
                    },
                )

            val notified = mutableListOf<String>()
            val repo =
                LiveCompanionRepository(
                    appContext = context,
                    sqliteStore = store,
                    vault = vault,
                    api = fakeHttp,
                    fixtureReader = { "" },
                    bluetoothClient = fakeBle,
                    clock = { now },
                    ioDispatcher = Dispatchers.Unconfined,
                    mainDispatcher = Dispatchers.Unconfined,
                    scheduleWork = {},
                    cancelWork = {},
                    notifyAlerts = { list -> notified.addAll(list.map { it.id }) },
                    updateWidgets = {},
                )
            repo.updateNotificationPermission(true)

            // 1. Pair Tailscale first -> 5 accounts (2 Claude + 3 Antigravity), 3 remaining-quota alerts
            repo.pairWithHost("https://bookfael.tailnet.ts.net:8444", "123456")
            assertEquals(hostId, repo.state.value.hostId)
            assertEquals(ActiveChannel.TAILSCALE, repo.state.value.activeChannel)
            assertEquals(
                5,
                repo.state.value.snapshot
                    ?.accounts
                    ?.size,
            )
            assertEquals(3, notified.size)

            // Add favorites
            repo.addOrReplaceFavorite(FavoriteMetricRef("cl-1", "session"))
            repo.addOrReplaceFavorite(FavoriteMetricRef("ag-2", "3p-5h"))
            assertEquals(2, repo.state.value.favorites.size)

            // 2. Pair Bluetooth with SAME notebook -> switches to Bluetooth, zero duplicate accounts/favorites/alerts
            repo.pairWithBluetooth("11:22:33:44:55:66", "Galaxy Book", "654321")
            assertEquals(ActiveChannel.BLUETOOTH, repo.state.value.activeChannel)
            assertEquals(
                5,
                repo.state.value.snapshot
                    ?.accounts
                    ?.size,
            )
            assertEquals(2, repo.state.value.favorites.size)
            assertEquals(3, notified.size)
            val observedBeforeSwitch =
                repo.state.value.snapshot
                    ?.latestObservedAt()
            assertNotNull(observedBeforeSwitch)

            // 3. Corrupt/incomplete BLE packet must NOT overwrite last good snapshot
            bleReturnCorrupt = true
            tailscaleOnline = false
            repo.refreshNowForTest()
            assertEquals(ActiveChannel.LAST_READING, repo.state.value.activeChannel)
            assertFalse(repo.state.value.connectionOnline)
            assertEquals(
                5,
                repo.state.value.snapshot
                    ?.accounts
                    ?.size,
            )
            bleReturnCorrupt = false

            // 4. Move far (BLE out of range, Tailscale online) -> falls back to Tailscale, keeps real data age, zero duplicate alerts
            bleInRange = false
            tailscaleOnline = true
            now = Instant.parse("2026-12-01T12:45:00Z")
            repo.refreshNowForTest()
            assertEquals(ActiveChannel.TAILSCALE, repo.state.value.activeChannel)
            assertTrue(repo.state.value.connectionOnline)
            assertEquals(
                observedBeforeSwitch,
                repo.state.value.snapshot
                    ?.latestObservedAt(),
            )
            assertEquals(3, notified.size)

            // 5. BLE permission failure never breaks Tailscale
            bleInRange = true
            blePermissionMissing = true
            repo.refreshNowForTest()
            assertEquals(ActiveChannel.TAILSCALE, repo.state.value.activeChannel)
            assertTrue(repo.state.value.connectionOnline)
            blePermissionMissing = false

            // 6. Manual Bluetooth preference works without Tailscale
            tailscaleOnline = false
            repo.setTransportMode(TransportMode.BLUETOOTH)
            assertEquals(ActiveChannel.BLUETOOTH, repo.state.value.activeChannel)
            assertTrue(repo.state.value.connectionOnline)
            assertEquals(
                2,
                repo.state.value.snapshot
                    ?.accounts
                    ?.count { it.provider == "claude" },
            )
            assertEquals(
                3,
                repo.state.value.snapshot
                    ?.accounts
                    ?.count { it.provider == "antigravity" },
            )
        }

    @Implements(BluetoothGatt::class)
    class CountingShadowBluetoothGatt : ShadowBluetoothGatt() {
        @Implementation
        override fun close() {
            closeCount.incrementAndGet()
            super.close()
        }

        companion object {
            val closeCount = AtomicInteger(0)
        }
    }

    @Test
    fun androidBleGattTransportFailsFastWhenConnectGattReturnsNull() =
        runBlocking {
            val transport = AndroidBleGattTransport(context)
            val adapter = (context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
            val device = adapter.getRemoteDevice("AA:BB:CC:DD:EE:FF")
            val startedAtMs = System.currentTimeMillis()
            var failure: Throwable? = null
            try {
                withTimeout(10_000L) {
                    transport.executeGattExchange(device, """{"op":"pair"}""".toByteArray()) { _, _ -> null }
                }
            } catch (t: Throwable) {
                failure = t
            }
            val elapsedMs = System.currentTimeMillis() - startedAtMs
            assertTrue("Expected IllegalStateException, got $failure", failure is IllegalStateException)
            assertTrue("Expected fast failure without waiting for timeout, took ${elapsedMs}ms", elapsedMs < 2_000L)
        }

    @Test
    @Config(sdk = [34], shadows = [CountingShadowBluetoothGatt::class])
    fun androidBleGattTransportClosesGattImmediatelyWhenCancelledBeforeConnectReturns() =
        runBlocking {
            CountingShadowBluetoothGatt.closeCount.set(0)
            val transport = AndroidBleGattTransport(context)
            val adapter = (context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
            val device = adapter.getRemoteDevice("AA:BB:CC:DD:EE:01")
            val gatt = ShadowBluetoothGatt.newInstance(device)
            val enteredConnect = CountDownLatch(1)
            val allowConnectReturn = CountDownLatch(1)

            val job =
                async(Dispatchers.Default) {
                    transport.executeGattExchange(device, """{"op":"pair"}""".toByteArray()) { _, _ ->
                        enteredConnect.countDown()
                        assertTrue(allowConnectReturn.await(5, TimeUnit.SECONDS))
                        gatt
                    }
                }

            assertTrue(enteredConnect.await(5, TimeUnit.SECONDS))
            job.cancel()
            allowConnectReturn.countDown()

            var cancelled = false
            try {
                job.await()
            } catch (_: CancellationException) {
                cancelled = true
            }
            assertTrue(cancelled)
            assertTrue((Shadows.shadowOf(gatt) as ShadowBluetoothGatt).isClosed)
            assertEquals(1, CountingShadowBluetoothGatt.closeCount.get())
        }

    @Test
    @Config(sdk = [34], shadows = [CountingShadowBluetoothGatt::class])
    fun androidBleGattTransportSynchronizesConcurrentCallbacksAndClosesGattAtMostOnce() =
        runBlocking {
            val transport = AndroidBleGattTransport(context)
            val adapter = (context.getSystemService(Context.BLUETOOTH_SERVICE) as BluetoothManager).adapter
            val device = adapter.getRemoteDevice("AA:BB:CC:DD:EE:02")
            Shadows.shadowOf(device).setBondState(BluetoothDevice.BOND_BONDED)

            val controlChar =
                BluetoothGattCharacteristic(
                    BluetoothCompanionProtocol.CONTROL_CHAR_UUID,
                    BluetoothGattCharacteristic.PROPERTY_WRITE or BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                    BluetoothGattCharacteristic.PERMISSION_WRITE,
                )
            val dataChar =
                BluetoothGattCharacteristic(
                    BluetoothCompanionProtocol.DATA_CHAR_UUID,
                    BluetoothGattCharacteristic.PROPERTY_READ or BluetoothGattCharacteristic.PROPERTY_NOTIFY,
                    BluetoothGattCharacteristic.PERMISSION_READ,
                )
            val manifestBytes = """{"ok":true,"op":"snapshot","totalChunks":4}""".toByteArray(Charsets.UTF_8)
            val pool = Executors.newFixedThreadPool(4)

            try {
                repeat(25) { round ->
                    supervisorScope {
                        CountingShadowBluetoothGatt.closeCount.set(0)
                        val gatt = ShadowBluetoothGatt.newInstance(device)
                        val callbackDeferred = CompletableDeferred<BluetoothGattCallback>()

                        val job =
                            async(Dispatchers.Default) {
                                transport.executeGattExchange(device, """{"op":"snapshot"}""".toByteArray()) { _, cb ->
                                    callbackDeferred.complete(cb)
                                    gatt
                                }
                            }

                        val callback = callbackDeferred.await()
                        val startLatch = CountDownLatch(1)
                        val doneLatch = CountDownLatch(4)
                        val threadError = AtomicReference<Throwable?>(null)

                        pool.execute {
                            try {
                                startLatch.await()
                                repeat(4) { idx ->
                                    callback.onCharacteristicChanged(gatt, dataChar, byteArrayOf(idx.toByte()))
                                }
                            } catch (t: Throwable) {
                                threadError.compareAndSet(null, t)
                            } finally {
                                doneLatch.countDown()
                            }
                        }
                        pool.execute {
                            try {
                                startLatch.await()
                                callback.onCharacteristicChanged(gatt, controlChar, manifestBytes)
                            } catch (t: Throwable) {
                                threadError.compareAndSet(null, t)
                            } finally {
                                doneLatch.countDown()
                            }
                        }
                        pool.execute {
                            try {
                                startLatch.await()
                                callback.onConnectionStateChange(
                                    gatt,
                                    BluetoothGatt.GATT_SUCCESS,
                                    BluetoothProfile.STATE_DISCONNECTED,
                                )
                            } catch (t: Throwable) {
                                threadError.compareAndSet(null, t)
                            } finally {
                                doneLatch.countDown()
                            }
                        }
                        pool.execute {
                            try {
                                startLatch.await()
                                if (round % 2 == 0) {
                                    job.cancel()
                                } else {
                                    callback.onCharacteristicChanged(gatt, dataChar, byteArrayOf(99))
                                }
                            } catch (t: Throwable) {
                                threadError.compareAndSet(null, t)
                            } finally {
                                doneLatch.countDown()
                            }
                        }

                        startLatch.countDown()
                        assertTrue(doneLatch.await(5, TimeUnit.SECONDS))
                        val outcome = runCatching { job.await() }
                        if (outcome.isSuccess) {
                            val exchange = outcome.getOrThrow()
                            assertTrue(exchange.isEncryptedAndAuthenticated)
                        } else {
                            val err = outcome.exceptionOrNull()
                            assertTrue(
                                "Unexpected error in round $round: $err",
                                err is CancellationException || err is IllegalStateException,
                            )
                        }

                        assertEquals("Unexpected callback thread error: ${threadError.get()}", null, threadError.get())
                        assertEquals("BluetoothGatt must be closed exactly once in round $round", 1, CountingShadowBluetoothGatt.closeCount.get())
                    }
                }
            } finally {
                pool.shutdownNow()
            }
        }
}
