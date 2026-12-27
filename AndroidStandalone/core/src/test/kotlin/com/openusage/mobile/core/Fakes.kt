package com.openusage.mobile.core

import java.util.concurrent.CopyOnWriteArrayList

/** Answers requests by URL prefix and records what was sent. */
class FakeHttp(
    private val routes: MutableList<Pair<String, (HttpRequest) -> HttpResponse>> = mutableListOf(),
) : HttpClient {
    val sent: MutableList<HttpRequest> = CopyOnWriteArrayList()

    fun on(
        prefix: String,
        status: Int = 200,
        body: String,
    ) = apply {
        routes +=
            prefix to { _ -> HttpResponse(status, body) }
    }

    fun on(
        prefix: String,
        handler: (HttpRequest) -> HttpResponse,
    ) = apply { routes += prefix to handler }

    override fun send(request: HttpRequest): HttpResponse {
        sent += request
        val route =
            routes.firstOrNull { request.url.startsWith(it.first) } ?: error("Unexpected request ${request.url}")
        return route.second(request)
    }
}

fun jwt(payload: String): String {
    val encoder =
        java.util.Base64
            .getUrlEncoder()
            .withoutPadding()
    return encoder.encodeToString("{}".toByteArray()) + "." + encoder.encodeToString(payload.toByteArray()) + ".sig"
}
