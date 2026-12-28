package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.BufferedReader
import java.io.IOException
import java.io.InputStream
import java.io.InputStreamReader
import java.io.OutputStream
import java.net.HttpURLConnection
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URI
import java.util.concurrent.atomic.AtomicInteger
import kotlin.concurrent.thread

class HttpClientTest {
    private class TrackingHttpURLConnection(
        private val delegate: HttpURLConnection,
        private val disconnects: AtomicInteger,
    ) : HttpURLConnection(delegate.url) {
        override fun disconnect() {
            disconnects.incrementAndGet()
            delegate.disconnect()
        }

        override fun usingProxy(): Boolean = delegate.usingProxy()

        override fun connect() = delegate.connect()

        override fun setInstanceFollowRedirects(followRedirects: Boolean) {
            delegate.instanceFollowRedirects = followRedirects
        }

        override fun getInstanceFollowRedirects(): Boolean = delegate.instanceFollowRedirects

        override fun setConnectTimeout(timeout: Int) {
            delegate.connectTimeout = timeout
        }

        override fun getConnectTimeout(): Int = delegate.connectTimeout

        override fun setReadTimeout(timeout: Int) {
            delegate.readTimeout = timeout
        }

        override fun getReadTimeout(): Int = delegate.readTimeout

        override fun setRequestMethod(method: String) {
            delegate.requestMethod = method
        }

        override fun getRequestMethod(): String = delegate.requestMethod

        override fun setRequestProperty(
            key: String,
            value: String?,
        ) = delegate.setRequestProperty(key, value)

        override fun setDoOutput(dooutput: Boolean) {
            delegate.doOutput = dooutput
        }

        override fun getDoOutput(): Boolean = delegate.doOutput

        override fun getOutputStream(): OutputStream = delegate.outputStream

        override fun getResponseCode(): Int = delegate.responseCode

        override fun getInputStream(): InputStream = delegate.inputStream

        override fun getErrorStream(): InputStream? = delegate.errorStream
    }

    private fun startLoopbackServer(handler: (Socket, BufferedReader, OutputStream) -> Unit): Pair<ServerSocket, AtomicInteger> {
        val accepted = AtomicInteger(0)
        val server = ServerSocket(0, 50, InetAddress.getByName("127.0.0.1"))
        thread(isDaemon = true) {
            while (!server.isClosed) {
                val socket =
                    try {
                        server.accept()
                    } catch (_: Exception) {
                        break
                    }
                accepted.incrementAndGet()
                thread(isDaemon = true) {
                    socket.use { s ->
                        val reader = BufferedReader(InputStreamReader(s.getInputStream()))
                        val out = s.getOutputStream()
                        try {
                            handler(s, reader, out)
                        } catch (_: IOException) {
                            // Connection closed by client or test teardown.
                        }
                    }
                }
            }
        }
        return server to accepted
    }

    private fun readRequestHeaders(reader: BufferedReader): Boolean {
        val requestLine = reader.readLine() ?: return false
        if (requestLine.isEmpty()) return false
        while (true) {
            val header = reader.readLine() ?: return false
            if (header.isEmpty()) break
        }
        return true
    }

    private fun loopbackClient(disconnects: AtomicInteger): JdkHttpClient =
        JdkHttpClient { uri ->
            val raw =
                URI("http", uri.userInfo, uri.host, uri.port, uri.path, uri.query, uri.fragment)
                    .toURL()
                    .openConnection() as HttpURLConnection
            TrackingHttpURLConnection(raw, disconnects)
        }

    @Test
    fun rejectsNonHttpsUrls() {
        val client = JdkHttpClient()
        assertThrows(IllegalArgumentException::class.java) {
            client.send(HttpRequest("GET", "http://127.0.0.1:8080/test"))
        }
    }

    @Test
    fun reusesTcpConnectionAcrossRepeatedRequestsWithoutDisconnecting() {
        val body = """{"ok":true}"""
        val responseBytes =
            (
                "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/json\r\n" +
                    "Content-Length: ${body.length}\r\n" +
                    "Connection: keep-alive\r\n\r\n" +
                    body
            ).toByteArray(Charsets.UTF_8)

        val (server, accepted) =
            startLoopbackServer { _, reader, out ->
                while (readRequestHeaders(reader)) {
                    out.write(responseBytes)
                    out.flush()
                }
            }
        val disconnects = AtomicInteger(0)
        try {
            val client = loopbackClient(disconnects)
            val url = "https://127.0.0.1:${server.localPort}/ping"
            repeat(5) {
                val res = client.send(HttpRequest("GET", url))
                assertEquals(200, res.status)
                assertEquals(body, res.body)
            }
            assertEquals("Expected 5 back-to-back requests to reuse 1 TCP connection", 1, accepted.get())
            assertEquals("connection.disconnect() must not be called on normal completion", 0, disconnects.get())
        } finally {
            server.close()
        }
    }

    @Test
    fun disconnectsWhenResponseExceedsMaxBytes() {
        val oversizedSize = (1 shl 20) + 1024
        val chunk = ByteArray(8192) { 'a'.code.toByte() }
        val (server, _) =
            startLoopbackServer { _, reader, out ->
                if (readRequestHeaders(reader)) {
                    val header = "HTTP/1.1 200 OK\r\nContent-Length: $oversizedSize\r\nConnection: keep-alive\r\n\r\n"
                    out.write(header.toByteArray(Charsets.UTF_8))
                    var remaining = oversizedSize
                    while (remaining > 0) {
                        val toWrite = minOf(remaining, chunk.size)
                        out.write(chunk, 0, toWrite)
                        remaining -= toWrite
                    }
                    out.flush()
                }
            }
        val disconnects = AtomicInteger(0)
        try {
            val client = loopbackClient(disconnects)
            val error =
                assertThrows(IOException::class.java) {
                    client.send(HttpRequest("GET", "https://127.0.0.1:${server.localPort}/large"))
                }
            assertTrue(error.message?.contains("grande") == true)
            assertEquals("connection.disconnect() must be called on MAX_BYTES overflow", 1, disconnects.get())
        } finally {
            server.close()
        }
    }

    @Test
    fun disconnectsOnReadIoException() {
        val (server, _) =
            startLoopbackServer { socket, reader, out ->
                if (readRequestHeaders(reader)) {
                    // Advertise 1000 bytes but send only 5 and reset the socket.
                    val header = "HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nConnection: keep-alive\r\n\r\nhello"
                    out.write(header.toByteArray(Charsets.UTF_8))
                    out.flush()
                    socket.setSoLinger(true, 0)
                    socket.close()
                }
            }
        val disconnects = AtomicInteger(0)
        try {
            val client = loopbackClient(disconnects)
            assertThrows(IOException::class.java) {
                client.send(HttpRequest("GET", "https://127.0.0.1:${server.localPort}/broken"))
            }
            assertEquals("connection.disconnect() must be called on IOException", 1, disconnects.get())
        } finally {
            server.close()
        }
    }

    @Test
    fun cancelDisconnectsInFlightLoopbackSocketPromptly() {
        val requestReceived = java.util.concurrent.CountDownLatch(1)
        val releaseServer = java.util.concurrent.CountDownLatch(1)
        val (server, _) =
            startLoopbackServer { _, reader, _ ->
                if (readRequestHeaders(reader)) {
                    requestReceived.countDown()
                    releaseServer.await(10, java.util.concurrent.TimeUnit.SECONDS)
                }
            }
        val disconnects = AtomicInteger(0)
        val cancellation = HttpCancellation()
        try {
            val client = loopbackClient(disconnects)
            val canceller =
                thread(isDaemon = true) {
                    if (requestReceived.await(5, java.util.concurrent.TimeUnit.SECONDS)) {
                        cancellation.cancel()
                    }
                }
            val start = System.currentTimeMillis()
            assertThrows(IOException::class.java) {
                client.send(HttpRequest("GET", "https://127.0.0.1:${server.localPort}/hung"), cancellation)
            }
            val elapsed = System.currentTimeMillis() - start
            canceller.join(2_000)
            assertTrue("Expected cancellation to unblock promptly (< 2000ms), took ${elapsed}ms", elapsed < 2_000L)
            assertEquals("connection.disconnect() must be called once on cancel", 1, disconnects.get())
        } finally {
            releaseServer.countDown()
            server.close()
        }
    }
}
