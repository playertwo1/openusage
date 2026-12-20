import Foundation
import os
import XCTest
@testable import OpenUsage

private struct OAuthProvider {
    let kind: ProviderKind
    let tokenURL: URL
    let usageURL: URL
    let usage: String
}

/// A usage read the provider answers with 401 renews the sign-in once through the account's own refresh
/// token and is retried with the new access token; a second 401 is the expired sign-in, and no other
/// answer renews.
@MainActor
final class UnauthorizedUsageReadTests: XCTestCase {
    private static let providers = [
        OAuthProvider(
            kind: .claude, tokenURL: ClaudeLogin.tokenURL, usageURL: ClaudeUsageClient.usageURL,
            usage: #"{"five_hour":{"utilization":42,"resets_at":"2099-01-01T00:00:00.000Z"}}"#
        ),
        OAuthProvider(kind: .codex, tokenURL: CodexLogin.tokenURL, usageURL: CodexUsageClient.usageURL, usage: #"{"rate_limit":{}}"#),
        OAuthProvider(
            kind: .grok, tokenURL: GrokLogin.tokenURL, usageURL: GrokUsageClient.creditsConfigURL,
            usage: #"{"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-06-30T21:36:52+00:00","end":"2026-07-07T21:36:52+00:00"},"creditUsagePercent":40}}"#
        ),
    ]

    func testA401RenewsTheSignInOnceAndRetriesTheReadWithTheNewToken() async throws {
        for provider in Self.providers {
            for expiresAt in [nil, Date().addingTimeInterval(3600)] {
                let name = "\(provider.kind) expiring \(expiresAt == nil ? "at an unknown time" : "in an hour")"
                let (result, http, saved) = try await Self.refresh(provider, expiresAt: expiresAt) { attempt in
                    attempt == 1 ? HTTPResponse(statusCode: 401, headers: [:], body: Data()) : Self.ok(provider.usage)
                }
                XCTAssertNil(result.failure?.message, name)
                XCTAssertEqual(http.requests.count { $0.url == provider.tokenURL }, 1, name)
                XCTAssertEqual(
                    http.requests.filter { $0.url == provider.usageURL }.map { $0.headers["Authorization"] },
                    ["Bearer old-access", "Bearer new-access"], name
                )
                XCTAssertEqual(saved?.accessToken, "new-access", name)
                XCTAssertEqual(saved?.refreshToken, "rotated-refresh", name)
            }
        }
    }

    func testASecondUnauthorizedAnswerIsTheExpiredSignIn() async throws {
        for provider in Self.providers {
            let (result, http, saved) = try await Self.refresh(provider, expiresAt: nil) { _ in
                HTTPResponse(statusCode: 401, headers: [:], body: Data())
            }
            XCTAssertEqual(result.failure?.message, ProviderError.signInExpired(provider.kind).localizedDescription, "\(provider.kind)")
            XCTAssertEqual(http.requests.count { $0.url == provider.tokenURL }, 1, "\(provider.kind): renewed once, never in a loop")
            XCTAssertEqual(http.requests.count { $0.url == provider.usageURL }, 2, "\(provider.kind)")
            XCTAssertEqual(saved?.accessToken, "new-access", "\(provider.kind): the grant the provider gave is kept")
        }
    }

    func testOnlyA401RenewsTheSignIn() async throws {
        for provider in Self.providers {
            for status in [403, 429, 500] {
                let name = "\(provider.kind) \(status)"
                let (result, http, saved) = try await Self.refresh(provider, expiresAt: nil) { _ in
                    HTTPResponse(statusCode: status, headers: [:], body: Data())
                }
                XCTAssertNotNil(result.failure, name)
                XCTAssertEqual(http.requests.count { $0.url == provider.tokenURL }, 0, name)
                XCTAssertEqual(http.requests.count { $0.url == provider.usageURL }, 1, name)
                XCTAssertEqual(saved?.accessToken, "old-access", name)
            }
        }
    }

    func testAntigravity401OnLoadCodeAssistRenewsOnceAndRetriesBeforeQuotaSummary() async throws {
        for expiresAt in [nil, Date().addingTimeInterval(3600)] {
            let name = "antigravity loadCodeAssist expiring \(expiresAt == nil ? "at an unknown time" : "in an hour")"
            let loadAttempts = OSAllocatedUnfairLock(initialState: 0)
            let clock = TestClock(Date(timeIntervalSince1970: 1_800_000_000))
            let (result, http, saved, runtime) = try await Self.refreshAntigravity(expiresAt: expiresAt, clock: clock) { request in
                switch request.url.path {
                case AntigravityUsageClient.loadCodeAssistPath:
                    let attempt = loadAttempts.withLock { $0 += 1; return $0 }
                    return attempt == 1
                        ? HTTPResponse(statusCode: 401, headers: [:], body: Data())
                        : Self.ok(Self.antigravityLoadCodeAssist)
                case AntigravityUsageClient.quotaSummaryPath:
                    let project = request.body.flatMap(ProviderParse.jsonObject)?["project"] as? String
                    guard project == "fake-project-123" else {
                        return HTTPResponse(statusCode: 403, headers: [:], body: Data())
                    }
                    return Self.ok(Self.antigravityQuotaSummary)
                default:
                    return HTTPResponse(statusCode: 404, headers: [:], body: Data())
                }
            }
            let snapshot = try result.get()
            XCTAssertEqual(snapshot.plan, "Antigravity Starter Quota", name)
            XCTAssertEqual(http.requests.count { $0.url == AntigravityLogin.tokenURL }, 1, name)
            XCTAssertEqual(
                http.requests.filter { $0.url.path == AntigravityUsageClient.loadCodeAssistPath }.map { $0.headers["Authorization"] },
                ["Bearer old-access", "Bearer new-access"], name
            )
            let quotaRequests = http.requests.filter { $0.url.path == AntigravityUsageClient.quotaSummaryPath }
            XCTAssertFalse(quotaRequests.isEmpty, name)
            XCTAssertTrue(quotaRequests.allSatisfy { $0.headers["Authorization"] == "Bearer new-access" }, name)
            XCTAssertEqual(saved?.accessToken, "new-access", name)
            XCTAssertFalse(runtime.planBodyRead.isDue(at: clock.now), name)
        }
    }

    func testAntigravity401OnQuotaSummaryRenewsOnceAndRetries() async throws {
        for expiresAt in [nil, Date().addingTimeInterval(3600)] {
            let name = "antigravity quotaSummary expiring \(expiresAt == nil ? "at an unknown time" : "in an hour")"
            let quotaAttempts = OSAllocatedUnfairLock(initialState: 0)
            let (result, http, saved, _) = try await Self.refreshAntigravity(expiresAt: expiresAt) { request in
                switch request.url.path {
                case AntigravityUsageClient.loadCodeAssistPath:
                    return Self.ok(Self.antigravityLoadCodeAssist)
                case AntigravityUsageClient.quotaSummaryPath:
                    let attempt = quotaAttempts.withLock { $0 += 1; return $0 }
                    return attempt == 1
                        ? HTTPResponse(statusCode: 401, headers: [:], body: Data())
                        : Self.ok(Self.antigravityQuotaSummary)
                default:
                    return HTTPResponse(statusCode: 404, headers: [:], body: Data())
                }
            }
            XCTAssertNil(result.failure?.message, name)
            XCTAssertEqual(http.requests.count { $0.url == AntigravityLogin.tokenURL }, 1, name)
            XCTAssertEqual(
                http.requests.filter { $0.url.path == AntigravityUsageClient.quotaSummaryPath }.map { $0.headers["Authorization"] },
                ["Bearer old-access", "Bearer new-access"], name
            )
            XCTAssertEqual(saved?.accessToken, "new-access", name)
        }
    }

    func testAntigravitySecond401ExpiresSignInAndPreservesPlanBodyRead() async throws {
        let clock = TestClock(Date(timeIntervalSince1970: 1_800_000_000))
        let (result, http, saved, runtime) = try await Self.refreshAntigravity(expiresAt: nil, clock: clock) { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath, AntigravityUsageClient.quotaSummaryPath:
                HTTPResponse(statusCode: 401, headers: [:], body: Data())
            default:
                HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        XCTAssertEqual(result.failure?.message, ProviderError.signInExpired(.antigravity).localizedDescription)
        XCTAssertEqual(http.requests.count { $0.url == AntigravityLogin.tokenURL }, 1, "antigravity: renewed once, never in a loop")
        XCTAssertEqual(
            http.requests.filter { $0.url.path == AntigravityUsageClient.loadCodeAssistPath }.map { $0.headers["Authorization"] },
            ["Bearer old-access", "Bearer new-access"]
        )
        XCTAssertEqual(http.requests.count { $0.url.path == AntigravityUsageClient.quotaSummaryPath }, 0)
        XCTAssertEqual(saved?.accessToken, "new-access")
        XCTAssertTrue(runtime.planBodyRead.isDue(at: clock.now), "401 must not block loadCodeAssist for an hour")

        let loadAttempts = OSAllocatedUnfairLock(initialState: 0)
        let (sharedResult, sharedHTTP, _, _) = try await Self.refreshAntigravity(expiresAt: nil) { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                let attempt = loadAttempts.withLock { $0 += 1; return $0 }
                return attempt == 1
                    ? HTTPResponse(statusCode: 401, headers: [:], body: Data())
                    : Self.ok(Self.antigravityLoadCodeAssist)
            case AntigravityUsageClient.quotaSummaryPath:
                return HTTPResponse(statusCode: 401, headers: [:], body: Data())
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        XCTAssertEqual(sharedResult.failure?.message, ProviderError.signInExpired(.antigravity).localizedDescription)
        XCTAssertEqual(sharedHTTP.requests.count { $0.url == AntigravityLogin.tokenURL }, 1, "renewal budget is shared across loadCodeAssist and quotaSummary")
        XCTAssertEqual(sharedHTTP.requests.count { $0.url.path == AntigravityUsageClient.quotaSummaryPath }, 1)

        let noRefreshClock = TestClock(Date(timeIntervalSince1970: 1_800_000_000))
        let (noRefreshResult, noRefreshHTTP, _, noRefreshRuntime) = try await Self.refreshAntigravity(
            refreshToken: nil, expiresAt: nil, clock: noRefreshClock
        ) { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath, AntigravityUsageClient.quotaSummaryPath:
                HTTPResponse(statusCode: 401, headers: [:], body: Data())
            default:
                HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        XCTAssertEqual(noRefreshResult.failure?.message, ProviderError.signInExpired(.antigravity).localizedDescription)
        XCTAssertEqual(noRefreshHTTP.requests.count { $0.url == AntigravityLogin.tokenURL }, 0)
        XCTAssertTrue(noRefreshRuntime.planBodyRead.isDue(at: noRefreshClock.now))
    }

    func testAntigravityOnlyA401RenewsTheSignIn() async throws {
        for status in [403, 429, 500] {
            let bothName = "antigravity both endpoints \(status)"
            let (bothResult, bothHTTP, bothSaved, _) = try await Self.refreshAntigravity(expiresAt: nil) { request in
                switch request.url.path {
                case AntigravityUsageClient.loadCodeAssistPath, AntigravityUsageClient.quotaSummaryPath:
                    HTTPResponse(statusCode: status, headers: [:], body: Data())
                default:
                    HTTPResponse(statusCode: 404, headers: [:], body: Data())
                }
            }
            XCTAssertNotNil(bothResult.failure, bothName)
            if status == 403 {
                XCTAssertEqual(bothResult.failure?.message, ProviderError.signInExpired(.antigravity).localizedDescription, bothName)
            }
            XCTAssertEqual(bothHTTP.requests.count { $0.url == AntigravityLogin.tokenURL }, 0, bothName)
            XCTAssertEqual(bothSaved?.accessToken, "old-access", bothName)

            let quotaName = "antigravity quotaSummary \(status)"
            let (quotaResult, quotaHTTP, quotaSaved, _) = try await Self.refreshAntigravity(expiresAt: nil) { request in
                switch request.url.path {
                case AntigravityUsageClient.loadCodeAssistPath:
                    Self.ok(Self.antigravityLoadCodeAssist)
                case AntigravityUsageClient.quotaSummaryPath:
                    HTTPResponse(statusCode: status, headers: [:], body: Data())
                default:
                    HTTPResponse(statusCode: 404, headers: [:], body: Data())
                }
            }
            XCTAssertNotNil(quotaResult.failure, quotaName)
            if status == 403 {
                XCTAssertEqual(quotaResult.failure?.message, ProviderError.signInExpired(.antigravity).localizedDescription, quotaName)
            }
            XCTAssertEqual(quotaHTTP.requests.count { $0.url == AntigravityLogin.tokenURL }, 0, quotaName)
            XCTAssertEqual(quotaSaved?.accessToken, "old-access", quotaName)
        }
    }

    private nonisolated static let antigravityLoadCodeAssist = #"""
    {"cloudaicompanionProject":"fake-project-123","paidTier":{"id":"free-tier","name":"Antigravity Starter Quota"}}
    """#

    private nonisolated static let antigravityQuotaSummary = #"""
    {"groups":[{"displayName":"Gemini","buckets":[
      {"bucketId":"gemini-5h","remainingFraction":0.8,"resetTime":"2099-01-01T00:00:00Z"},
      {"bucketId":"gemini-weekly","remainingFraction":0.75,"resetTime":"2099-01-01T00:00:00Z"}]},
      {"displayName":"Claude","buckets":[
      {"bucketId":"3p-5h","remainingFraction":0.6,"resetTime":"2099-01-01T00:00:00Z"},
      {"bucketId":"3p-weekly","remainingFraction":0.5,"resetTime":"2099-01-01T00:00:00Z"}]}]}
    """#

    private static func refreshAntigravity(
        refreshToken: String? = "old-refresh",
        expiresAt: Date?,
        clock: TestClock = TestClock(Date(timeIntervalSince1970: 1_800_000_000)),
        cloudCode: @escaping @Sendable (HTTPRequest) -> HTTPResponse
    ) async throws -> (
        result: Result<ProviderSnapshot, RefreshFailure>,
        http: RoutingHTTPClient,
        saved: OAuthTokens?,
        runtime: AccountProviderRuntime
    ) {
        let account = Account(kind: .antigravity, label: "Personal")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(accessToken: "old-access", refreshToken: refreshToken, expiresAt: expiresAt)), for: account.id)
        let http = RoutingHTTPClient { request in
            if request.url == AntigravityLogin.tokenURL {
                return ok(#"{"access_token":"new-access","expires_in":3600}"#)
            }
            return cloudCode(request)
        }
        let runtime = AccountProviderRuntime(account: account, vault: vault, http: http, now: { clock.now })
        let result = await runtime.refresh()
        guard case .oauth(let saved)? = try vault.load(account.id) else { return (result, http, nil, runtime) }
        return (result, http, saved, runtime)
    }

    private static func refresh(
        _ provider: OAuthProvider, expiresAt: Date?, usage: @escaping @Sendable (Int) -> HTTPResponse
    ) async throws -> (result: Result<ProviderSnapshot, RefreshFailure>, http: RoutingHTTPClient, saved: OAuthTokens?) {
        let account = Account(kind: provider.kind, label: "Personal")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(accessToken: "old-access", refreshToken: "old-refresh", expiresAt: expiresAt)), for: account.id)
        let attempts = OSAllocatedUnfairLock(initialState: 0)
        let http = RoutingHTTPClient { request in
            switch request.url {
            case provider.tokenURL: ok(#"{"access_token":"new-access","refresh_token":"rotated-refresh","expires_in":3600}"#)
            case provider.usageURL: usage(attempts.withLock { $0 += 1; return $0 })
            default: HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let result = await AccountProviderRuntime(account: account, vault: vault, http: http).refresh()
        guard case .oauth(let saved)? = try vault.load(account.id) else { return (result, http, nil) }
        return (result, http, saved)
    }

    private nonisolated static func ok(_ body: String) -> HTTPResponse {
        HTTPResponse(statusCode: 200, headers: [:], body: Data(body.utf8))
    }
}
