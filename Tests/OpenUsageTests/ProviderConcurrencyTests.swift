import Foundation
import XCTest

@testable import OpenUsage

@MainActor
final class ProviderConcurrencyTests: XCTestCase {
    private static let cursorToken =
        "e30."
        + Data(#"{"sub":"auth0|user_fake"}"#.utf8).base64EncodedString()
        .replacingOccurrences(of: "=", with: "") + ".sig"

    nonisolated private static let teamUsageJSON = #"""
        {"enabled":true,
         "planUsage":{"limit":2000,"remaining":1500,"totalPercentUsed":25},
         "spendLimitUsage":{"limitType":"team","pooledLimit":5000,"pooledRemaining":4000}}
        """#

    nonisolated private static let grokBotJSON = #"""
        {"hasNonZeroIncludedLimit":true,"usagePercent":12}
        """#

    nonisolated private static let summaryJSON = #"""
        {"membershipType":"team","billingCycleStart":"2026-10-01T00:00:00Z","billingCycleEnd":"2026-11-01T00:00:00Z"}
        """#

    func testCursorSecondaryCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 4)
        let http = RoutingHTTPClient { request in
            switch request.url {
            case CursorUsageClient.usageURL:
                return Self.ok(Self.teamUsageJSON)
            case CursorUsageClient.planURL:
                return Self.ok(#"{"planInfo":{"planName":"Team"}}"#)
            case CursorUsageClient.stripeURL:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"customerBalance":-1500}"#)
            case CursorUsageClient.creditsURL:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"hasCreditGrants":true,"totalCents":5000,"usedCents":1000}"#)
            case CursorUsageClient.usageSummaryURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.summaryJSON)
            case CursorUsageClient.grokBotUsageURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.grokBotJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeCursorRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(
            arrived,
            [
                CursorUsageClient.stripeURL.path,
                CursorUsageClient.creditsURL.path,
                CursorUsageClient.usageSummaryURL.path,
                CursorUsageClient.grokBotUsageURL.path,
            ])
        XCTAssertEqual(snapshot.plan, "Team")
        XCTAssertNotNil(snapshot.line(label: "Credits"))
        XCTAssertNotNil(snapshot.line(label: "Grok Bot usage"))
    }

    func testOpenRouterCreditsAndKeyCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            await barrier.arrive(request.url.absoluteString)
            let body =
                request.url.absoluteString == OpenRouterUsageClient.creditsURL
                ? #"{"data":{"total_credits":100,"total_usage":20}}"#
                : #"{"data":{"usage_daily":1,"usage_weekly":2,"usage_monthly":3,"is_free_tier":false}}"#
            return Self.ok(body)
        }
        let runtime = try makeOpenRouterRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [OpenRouterUsageClient.creditsURL, OpenRouterUsageClient.keyURL])
        XCTAssertEqual(snapshot.lines.map(\.label), ["Balance", "Today", "This Week", "This Month"])
    }

    func testOpenRouterPreservesDual403AndCreditsBeforeKeyErrorPrecedence() async throws {
        let dual403 = RoutingHTTPClient { _ in
            HTTPResponse(statusCode: 403, headers: [:], body: Data())
        }
        let expiredResult = try await makeOpenRouterRuntime(http: dual403).refresh()
        XCTAssertEqual(expiredResult.failure?.message, ProviderError.signInExpired(.openrouter).localizedDescription)

        let creditsSlowerError = RoutingHTTPClient { request in
            if request.url.absoluteString == OpenRouterUsageClient.creditsURL {
                try await Task.sleep(for: .milliseconds(30))
                return HTTPResponse(statusCode: 500, headers: [:], body: Data())
            }
            return HTTPResponse(statusCode: 502, headers: [:], body: Data())
        }
        let precedenceResult = try await makeOpenRouterRuntime(http: creditsSlowerError).refresh()
        XCTAssertEqual(precedenceResult.failure?.message, ProviderError.requestFailed(500).localizedDescription)

        let lone403 = RoutingHTTPClient { request in
            if request.url.absoluteString == OpenRouterUsageClient.creditsURL {
                return HTTPResponse(statusCode: 403, headers: [:], body: Data())
            }
            return Self.ok(#"{"data":{"usage_daily":1,"usage_weekly":2,"usage_monthly":3,"is_free_tier":false}}"#)
        }
        let partialSnapshot = try await makeOpenRouterRuntime(http: lone403).refresh().get()
        XCTAssertEqual(partialSnapshot.lines.map(\.label), ["Today", "This Week", "This Month"])
    }

    func testCursorRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            switch request.url {
            case CursorUsageClient.usageURL:
                return Self.ok(Self.teamUsageJSON)
            case CursorUsageClient.planURL:
                return Self.ok(#"{"planInfo":{"planName":"Team"}}"#)
            case CursorUsageClient.stripeURL:
                try await Task.sleep(for: .milliseconds(100))
                return Self.ok(#"{"customerBalance":-1500}"#)
            case CursorUsageClient.creditsURL:
                try await Task.sleep(for: .milliseconds(100))
                return Self.ok(#"{"hasCreditGrants":true,"totalCents":5000,"usedCents":1000}"#)
            case CursorUsageClient.usageSummaryURL:
                try await Task.sleep(for: .milliseconds(100))
                return Self.ok(Self.summaryJSON)
            case CursorUsageClient.grokBotUsageURL:
                try await Task.sleep(for: .milliseconds(100))
                return Self.ok(Self.grokBotJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeCursorRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(
            elapsed, .milliseconds(300), "4x100ms secondary calls should overlap rather than sum to >=400ms")
    }

    func testOpenRouterRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            try await Task.sleep(for: .milliseconds(150))
            let body =
                request.url.absoluteString == OpenRouterUsageClient.creditsURL
                ? #"{"data":{"total_credits":100,"total_usage":20}}"#
                : #"{"data":{"usage_daily":1,"usage_weekly":2,"usage_monthly":3,"is_free_tier":false}}"#
            return Self.ok(body)
        }
        let runtime = try makeOpenRouterRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(260), "2x150ms calls should overlap rather than sum to >=300ms")
    }

    private func makeCursorRuntime(http: RoutingHTTPClient) throws -> AccountProviderRuntime {
        let account = Account(kind: .cursor, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(
            .oauth(
                OAuthTokens(
                    accessToken: Self.cursorToken,
                    refreshToken: "refresh",
                    expiresAt: Date().addingTimeInterval(30 * 86_400)
                )), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeOpenRouterRuntime(http: RoutingHTTPClient) throws -> AccountProviderRuntime {
        let account = Account(kind: .openrouter, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.apiKey("key"), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    nonisolated private static func ok(_ body: String) -> HTTPResponse {
        HTTPResponse(statusCode: 200, headers: [:], body: Data(body.utf8))
    }
}

private actor AsyncBarrier {
    private let expected: Int
    private var arrived: Set<String> = []
    private var waiters: [CheckedContinuation<Void, Never>] = []
    private var released = false

    init(expected: Int) {
        self.expected = expected
    }

    func arrive(_ key: String) async {
        arrived.insert(key)
        if arrived.count >= expected {
            released = true
            let toResume = waiters
            waiters.removeAll()
            for waiter in toResume { waiter.resume() }
            return
        }
        if released { return }
        await withCheckedContinuation { continuation in
            if released {
                continuation.resume()
            } else {
                waiters.append(continuation)
            }
        }
    }

    func arrivedKeys() -> Set<String> { arrived }
}
