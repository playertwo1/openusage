package com.openusage.mobile.core

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runInterruptible
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.net.URI

/**
 * Receives the browser's OAuth redirect on 127.0.0.1. Only a GET to [path] carrying the expected state is
 * accepted; anything else gets an error page and the server keeps waiting.
 */
class LoopbackServer(
    private val state: String,
    port: Int = 0,
    private val path: String = "/callback",
    private val returnLink: String? = null,
) : AutoCloseable {
    private val socket = ServerSocket(port, 4, InetAddress.getByName("127.0.0.1")).apply { soTimeout = 500 }
    val port: Int get() = socket.localPort
    val redirectUri: String = "http://localhost:${socket.localPort}$path"

    suspend fun awaitCode(): String = runInterruptible(Dispatchers.IO) { acceptLoop() }

    private fun acceptLoop(): String {
        while (true) {
            if (Thread.currentThread().isInterrupted) throw InterruptedException()
            val connection =
                try {
                    socket.accept()
                } catch (_: SocketTimeoutException) {
                    continue
                } catch (error: IOException) {
                    if (socket.isClosed) throw InterruptedException()
                    throw error
                }
            connection.use { client ->
                val result = handle(client)
                if (result != null) return result
            }
        }
    }

    /** Returns the code once a valid callback arrives, or null to keep waiting. */
    private fun handle(client: Socket): String? {
        client.soTimeout = 10_000
        val request =
            try {
                readHead(client)
            } catch (_: IOException) {
                return null
            } ?: run {
                reply(client, 400, "Pedido de login inválido.")
                return null
            }
        val parts = request.substringBefore("\r\n").split(' ')
        if (parts.size != 3 || parts[0] != "GET") {
            reply(client, 400, "Pedido de login inválido.")
            return null
        }
        val target = parts[1]
        val uri = runCatching { URI("http://localhost$target") }.getOrNull()
        if (!target.startsWith("/") || target.startsWith("//") || uri == null || uri.path != path) {
            reply(client, 404, "Endereço não encontrado.")
            return null
        }
        val values =
            try {
                parseQuery(uri.rawQuery)
            } catch (_: ProviderException) {
                reply(client, 400, "Resposta de login inválida.")
                return null
            }
        if (values["state"] != state) {
            reply(client, 400, "O login não corresponde a este pedido.")
            return null
        }
        if (values.containsKey("error")) {
            reply(client, 400, "A autorização foi negada.")
            throw ProviderException("A autorização foi negada no navegador.")
        }
        val code =
            values["code"]?.takeIf { it.isNotBlank() } ?: run {
                reply(client, 400, "O código de autorização não veio.")
                return null
            }
        reply(client, 200, "Resposta recebida. Volte ao OpenUsage Mobile para conferir o login.")
        return code
    }

    private fun readHead(client: Socket): String? {
        val input = client.getInputStream()
        val buffer = ByteArray(16_384)
        var length = 0
        while (length < buffer.size) {
            val read = input.read(buffer, length, buffer.size - length)
            if (read < 0) break
            length += read
            val text = String(buffer, 0, length, Charsets.US_ASCII)
            if (text.contains("\r\n\r\n")) return text
        }
        return null
    }

    private fun reply(
        client: Socket,
        status: Int,
        message: String,
    ) {
        val link =
            returnLink?.let {
                "<p><a href=\"$it\" style=\"font-size:1.2em\">Voltar ao OpenUsage Mobile</a></p><p>Se o botão não abrir o app, use Voltar no Android.</p>"
            }
                ?: ""
        val body =
            (
                "<!doctype html><meta charset=utf-8><meta name=viewport content=\"width=device-width\">" +
                    "<title>OpenUsage</title><body style=\"font-family:sans-serif;padding:2em\"><p>$message</p>$link</body>"
            ).toByteArray(Charsets.UTF_8)
        val head =
            "HTTP/1.1 $status ${if (status == 200) "OK" else "Error"}\r\n" +
                "Content-Type: text/html; charset=utf-8\r\nContent-Length: ${body.size}\r\n" +
                "Referrer-Policy: no-referrer\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"
        try {
            client.getOutputStream().apply {
                write(head.toByteArray(Charsets.US_ASCII))
                write(body)
                flush()
            }
        } catch (_: IOException) {
            // A closed browser tab does not discard an accepted code.
        }
    }

    override fun close() {
        runCatching { socket.close() }
    }
}
