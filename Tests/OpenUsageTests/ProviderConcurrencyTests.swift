import Foundation
import XCTest
@testable import OpenUsage

@MainActor
final class ProviderConcurrencyTests: XCTestCase {
    nonisolated private static let cursorToken = "e30." + Data(#"{"sub":"auth0|user_fake"}"#.utf8).base64EncodedString()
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
        XCTAssertEqual(arrived, [
            CursorUsageClient.stripeURL.path,
            CursorUsageClient.creditsURL.path,
            CursorUsageClient.usageSummaryURL.path,
            CursorUsageClient.grokBotUsageURL.path
        ])
        XCTAssertEqual(snapshot.plan, "Team")
        XCTAssertNotNil(snapshot.line(label: "Credits"))
        XCTAssertNotNil(snapshot.line(label: "Grok Bot usage"))
    }

    func testOpenRouterCreditsAndKeyCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            await barrier.arrive(request.url.absoluteString)
            let body = request.url.absoluteString == OpenRouterUsageClient.creditsURL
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

        XCTAssertLessThan(elapsed, .milliseconds(300), "4x100ms secondary calls should overlap rather than sum to >=400ms")
    }

    func testOpenRouterRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            try await Task.sleep(for: .milliseconds(150))
            let body = request.url.absoluteString == OpenRouterUsageClient.creditsURL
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

    // MARK: - Grok, Ollama, Z.AI Barrier & Timing Tests

    func testGrokUsageAndPlanCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            switch request.url {
            case GrokUsageClient.creditsConfigURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.grokCreditsJSON)
            case GrokUsageClient.settingsURL:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"subscription_tier_display":"SuperGrok"}"#)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeGrokRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [GrokUsageClient.creditsConfigURL.path, GrokUsageClient.settingsURL.path])
        XCTAssertEqual(snapshot.plan, "SuperGrok")
        XCTAssertNotNil(snapshot.line(label: "Weekly limit"))
    }

    func testGrokRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            try await Task.sleep(for: .milliseconds(120))
            return request.url == GrokUsageClient.settingsURL
                ? Self.ok(#"{"subscription_tier_display":"SuperGrok"}"#)
                : Self.ok(Self.grokCreditsJSON)
        }
        let runtime = try makeGrokRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(220), "2x120ms Grok calls should overlap rather than sum to >=240ms")
    }

    func testOllamaBalanceAndAccountCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case OllamaUsageClient.balancePath:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.ollamaBalanceJSON)
            case OllamaUsageClient.accountPath:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"Plan":"pro"}"#)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeOllamaRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [OllamaUsageClient.balancePath, OllamaUsageClient.accountPath])
        XCTAssertEqual(snapshot.plan, "Pro")
        XCTAssertNotNil(snapshot.line(label: "Session"))
    }

    func testOllamaRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            try await Task.sleep(for: .milliseconds(120))
            return request.url.path == OllamaUsageClient.accountPath
                ? Self.ok(#"{"Plan":"pro"}"#)
                : Self.ok(Self.ollamaBalanceJSON)
        }
        let runtime = try makeOllamaRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(220), "2x120ms Ollama calls should overlap rather than sum to >=240ms")
    }

    func testZAIQuotaAndSubscriptionCallsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            switch request.url {
            case ZAIUsageClient.quotaURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.zaiQuotaJSON)
            case ZAIUsageClient.subscriptionURL:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"data":[{"productName":"GLM Coding Pro"}]}"#)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeZAIRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [ZAIUsageClient.quotaURL.path, ZAIUsageClient.subscriptionURL.path])
        XCTAssertEqual(snapshot.plan, "GLM Coding Pro")
        XCTAssertNotNil(snapshot.line(label: "Session"))
    }

    func testZAIRefreshTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            try await Task.sleep(for: .milliseconds(120))
            return request.url == ZAIUsageClient.subscriptionURL
                ? Self.ok(#"{"data":[{"productName":"GLM Coding Pro"}]}"#)
                : Self.ok(Self.zaiQuotaJSON)
        }
        let runtime = try makeZAIRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(220), "2x120ms Z.AI calls should overlap rather than sum to >=240ms")
    }

    // MARK: - Cursor Stage 1 Barrier & Timing Tests

    func testCursorStage1UsagePlanAndGrokBotAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 3)
        let http = RoutingHTTPClient { request in
            switch request.url {
            case CursorUsageClient.usageURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.personalUsageJSON)
            case CursorUsageClient.planURL:
                await barrier.arrive(request.url.path)
                return Self.ok(#"{"planInfo":{"planName":"Pro"}}"#)
            case CursorUsageClient.grokBotUsageURL:
                await barrier.arrive(request.url.path)
                return Self.ok(Self.grokBotJSON)
            case CursorUsageClient.stripeURL:
                return Self.ok(#"{"customerBalance":-1500}"#)
            case CursorUsageClient.creditsURL:
                return Self.ok(#"{"hasCreditGrants":true,"totalCents":5000,"usedCents":1000}"#)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeCursorRuntime(http: http)

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [
            CursorUsageClient.usageURL.path,
            CursorUsageClient.planURL.path,
            CursorUsageClient.grokBotUsageURL.path
        ])
        XCTAssertEqual(snapshot.plan, "Pro")
        XCTAssertNotNil(snapshot.line(label: "Grok Bot usage"))
    }

    func testCursorStage1TimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            switch request.url {
            case CursorUsageClient.usageURL:
                try await Task.sleep(for: .milliseconds(120))
                return Self.ok(Self.personalUsageJSON)
            case CursorUsageClient.planURL:
                try await Task.sleep(for: .milliseconds(120))
                return Self.ok(#"{"planInfo":{"planName":"Pro"}}"#)
            case CursorUsageClient.grokBotUsageURL:
                try await Task.sleep(for: .milliseconds(120))
                return Self.ok(Self.grokBotJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeCursorRuntime(http: http)

        let start = ContinuousClock.now
        _ = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(260), "3x120ms Stage 1 Cursor calls should overlap rather than sum to >=360ms")
    }

    // MARK: - Token Renewal Secondary Retry Tests

    func testGrokRetriesSettingsWithRenewedTokenAfter401() async throws {
        let http = RoutingHTTPClient { request in
            let auth = request.headers["Authorization"]
            switch request.url {
            case GrokLogin.tokenURL:
                return Self.ok(#"{"access_token":"new-access","refresh_token":"new-refresh","expires_in":3600}"#)
            case GrokUsageClient.creditsConfigURL:
                return auth == "Bearer new-access"
                    ? Self.ok(Self.grokCreditsJSON)
                    : HTTPResponse(statusCode: 401, headers: [:], body: Data())
            case GrokUsageClient.settingsURL:
                return auth == "Bearer new-access"
                    ? Self.ok(#"{"subscription_tier_display":"SuperGrok"}"#)
                    : HTTPResponse(statusCode: 401, headers: [:], body: Data())
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeGrokRuntime(http: http, accessToken: "old-access", refreshToken: "old-refresh")

        let snapshot = try await runtime.refresh().get()

        let settingsAuths = http.requests
            .filter { $0.url == GrokUsageClient.settingsURL }
            .map { $0.headers["Authorization"] }
        XCTAssertEqual(settingsAuths, ["Bearer old-access", "Bearer new-access"])
        XCTAssertEqual(snapshot.plan, "SuperGrok")
    }

    func testCursorRetriesPlanAndGrokBotWithRenewedTokenAfter401() async throws {
        let oldToken = Self.cursorToken
        let newToken = Self.cursorRenewedToken
        let http = RoutingHTTPClient { request in
            let auth = request.headers["Authorization"]
            switch request.url {
            case CursorUsageClient.refreshURL:
                return Self.ok(#"{"access_token":"\#(newToken)","id_token":"fake","shouldLogout":false}"#)
            case CursorUsageClient.usageURL:
                return auth == "Bearer \(newToken)"
                    ? Self.ok(Self.personalUsageJSON)
                    : HTTPResponse(statusCode: 401, headers: [:], body: Data())
            case CursorUsageClient.planURL:
                return auth == "Bearer \(newToken)"
                    ? Self.ok(#"{"planInfo":{"planName":"Pro"}}"#)
                    : HTTPResponse(statusCode: 401, headers: [:], body: Data())
            case CursorUsageClient.grokBotUsageURL:
                return auth == "Bearer \(newToken)"
                    ? Self.ok(Self.grokBotJSON)
                    : HTTPResponse(statusCode: 401, headers: [:], body: Data())
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeCursorRuntime(http: http, accessToken: oldToken)

        let snapshot = try await runtime.refresh().get()

        let planAuths = http.requests
            .filter { $0.url == CursorUsageClient.planURL }
            .map { $0.headers["Authorization"] }
        let grokBotAuths = http.requests
            .filter { $0.url == CursorUsageClient.grokBotUsageURL }
            .map { $0.headers["Authorization"] }
        XCTAssertEqual(planAuths, ["Bearer \(oldToken)", "Bearer \(newToken)"])
        XCTAssertEqual(grokBotAuths, ["Bearer \(oldToken)", "Bearer \(newToken)"])
        XCTAssertEqual(snapshot.plan, "Pro")
        XCTAssertNotNil(snapshot.line(label: "Grok Bot usage"))
    }

    // MARK: - Claude Barrier, Timing & Rate-Limit Guard Tests

    func testClaudeHourlyProfileAndResetGrantsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case "/api/oauth/usage":
                if request.isClaudeResetGrantsCheck {
                    await barrier.arrive("grants")
                    return Self.ok(Self.claudeGrantsJSON)
                }
                return Self.ok(Self.claudeUsageJSON)
            case "/api/oauth/profile":
                await barrier.arrive("profile")
                return Self.ok(Self.claudeProfileJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeClaudeRuntime(http: http)

        let initial = try await runtime.refresh().get()
        let updated = try XCTUnwrap(await runtime.refreshHourlyReads(of: initial))

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, ["profile", "grants"])
        XCTAssertEqual(updated.plan, "Max")
        XCTAssertNotNil(updated.line(label: ClaudeResetGrantStatus.lineLabel))
    }

    func testClaudeForcedRefreshProfileAndResetGrantsAreInFlightSimultaneously() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case "/api/oauth/usage":
                if request.isClaudeResetGrantsCheck {
                    await barrier.arrive("grants")
                    return Self.ok(Self.claudeGrantsJSON)
                }
                return Self.ok(Self.claudeUsageJSON)
            case "/api/oauth/profile":
                await barrier.arrive("profile")
                return Self.ok(Self.claudeProfileJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeClaudeRuntime(http: http)
        runtime.forgetHourlyReads()

        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, ["profile", "grants"])
        XCTAssertEqual(snapshot.plan, "Max")
        XCTAssertNotNil(snapshot.line(label: ClaudeResetGrantStatus.lineLabel))
    }

    func testClaudeHourlySecondaryTimeScalesWithSlowestConcurrentRequest() async throws {
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case "/api/oauth/usage":
                if request.isClaudeResetGrantsCheck {
                    try await Task.sleep(for: .milliseconds(120))
                    return Self.ok(Self.claudeGrantsJSON)
                }
                return Self.ok(Self.claudeUsageJSON)
            case "/api/oauth/profile":
                try await Task.sleep(for: .milliseconds(120))
                return Self.ok(Self.claudeProfileJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeClaudeRuntime(http: http)
        let initial = try await runtime.refresh().get()

        let start = ContinuousClock.now
        _ = await runtime.refreshHourlyReads(of: initial)
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .milliseconds(220), "2x120ms Claude secondary calls should overlap rather than sum to >=240ms")
    }

    func testClaudeConcurrent2xxCannotClearNewer429RateLimitWindow() async throws {
        let clock = TestClock(Date(timeIntervalSince1970: 1_800_000_000))
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case "/api/oauth/usage":
                if request.isClaudeResetGrantsCheck {
                    return HTTPResponse(statusCode: 429, headers: ["retry-after": "3000"], body: Data())
                }
                return Self.ok(Self.claudeUsageJSON)
            case "/api/oauth/profile":
                // Finish after reset-grants records the 429 window.
                try await Task.sleep(for: .milliseconds(80))
                return Self.ok(Self.claudeProfileJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeClaudeRuntime(http: http, clock: clock)
        let initial = try await runtime.refresh().get()

        _ = await runtime.refreshHourlyReads(of: initial)

        clock.set(clock.now.addingTimeInterval(RefreshSetting.interval))
        let gated = await runtime.refresh()
        XCTAssertEqual(gated.failure?.kind, .rateLimited(retryAfter: 3000 - RefreshSetting.interval))
    }

    // MARK: - Antigravity Hedged Failover & Concurrent Refresh Tests

    func testAntigravityHealthyPrimaryDoesNotContactDailyHost() async throws {
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                return Self.ok(Self.antigravityCodeAssistJSON(project: "proj-1"))
            case AntigravityUsageClient.quotaSummaryPath:
                return Self.ok(Self.antigravityCompleteSummaryJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .milliseconds(200))

        let snapshot = try await runtime.refresh().get()

        XCTAssertEqual(snapshot.plan, "Google AI Pro")
        XCTAssertEqual(snapshot.lines.count, 4)
        XCTAssertTrue(
            http.requests.allSatisfy { $0.url.host == "cloudcode-pa.googleapis.com" },
            "Healthy complete primary responses must not send traffic to daily-cloudcode-pa.googleapis.com"
        )
    }

    func testAntigravityStalledPrimaryTriggersHedgedFailoverBeforeTimeout() async throws {
        let http = RoutingHTTPClient { request in
            if request.url.host == "cloudcode-pa.googleapis.com" {
                try await Task.sleep(for: .seconds(15))
            }
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                return Self.ok(Self.antigravityCodeAssistJSON(project: "proj-1"))
            case AntigravityUsageClient.quotaSummaryPath:
                return Self.ok(Self.antigravityCompleteSummaryJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .milliseconds(80))

        let start = ContinuousClock.now
        let snapshot = try await runtime.refresh().get()
        let elapsed = ContinuousClock.now - start

        XCTAssertLessThan(elapsed, .seconds(2), "Hedged failover should complete well before the 15s request timeout")
        XCTAssertEqual(snapshot.plan, "Google AI Pro")
        XCTAssertTrue(http.requests.contains { $0.url.host == "daily-cloudcode-pa.googleapis.com" })
    }

    func testAntigravityProductionBucketsWinOverDailyOnIncompleteMerge() async throws {
        let primaryPartial = #"""
        {"groups":[{"buckets":[{"bucketId":"gemini-5h","remainingFraction":0.8},{"bucketId":"gemini-weekly","remainingFraction":0.6}]}]}
        """#
        let dailyFull = #"""
        {"groups":[{"buckets":[
          {"bucketId":"gemini-5h","remainingFraction":0.1},
          {"bucketId":"gemini-weekly","remainingFraction":0.2},
          {"bucketId":"3p-5h","remainingFraction":0.5},
          {"bucketId":"3p-weekly","remainingFraction":0.4}
        ]}]}
        """#
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                return Self.ok(Self.antigravityCodeAssistJSON(project: "proj-1"))
            case AntigravityUsageClient.quotaSummaryPath:
                return request.url.host == "cloudcode-pa.googleapis.com"
                    ? Self.ok(primaryPartial)
                    : Self.ok(dailyFull)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .seconds(5))

        let snapshot = try await runtime.refresh().get()

        XCTAssertEqual(used(snapshot.line(label: AntigravityMetric.sessionLabel)), 20)
        XCTAssertEqual(used(snapshot.line(label: AntigravityMetric.weeklyLabel)), 40)
        XCTAssertEqual(used(snapshot.line(label: AntigravityMetric.claudeLabel)), 50)
        XCTAssertEqual(used(snapshot.line(label: AntigravityMetric.claudeWeeklyLabel)), 60)
    }

    func testAntigravityColdStartWaitsForLoadCodeAssistProject() async throws {
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                try await Task.sleep(for: .milliseconds(60))
                return Self.ok(Self.antigravityCodeAssistJSON(project: "cold-proj"))
            case AntigravityUsageClient.quotaSummaryPath:
                let project = request.body.flatMap(ProviderParse.jsonObject)?["project"] as? String
                guard project == "cold-proj" else {
                    return HTTPResponse(statusCode: 403, headers: [:], body: Data())
                }
                return Self.ok(Self.antigravityCompleteSummaryJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .milliseconds(200))

        let snapshot = try await runtime.refresh().get()

        let summaryRequests = http.requests.filter { $0.url.path == AntigravityUsageClient.quotaSummaryPath }
        XCTAssertEqual(summaryRequests.count, 1)
        XCTAssertEqual(
            summaryRequests.first?.body.flatMap(ProviderParse.jsonObject)?["project"] as? String,
            "cold-proj"
        )
        XCTAssertEqual(snapshot.lines.count, 4)
    }

    func testAntigravityWarmDueRefreshRunsCodeAssistAndQuotaSummaryConcurrently() async throws {
        let barrier = AsyncBarrier(expected: 2)
        let concurrentPass = TestSwitch(false)
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                if concurrentPass.value { await barrier.arrive(request.url.path) }
                return Self.ok(Self.antigravityCodeAssistJSON(project: "proj-1"))
            case AntigravityUsageClient.quotaSummaryPath:
                if concurrentPass.value { await barrier.arrive(request.url.path) }
                return Self.ok(Self.antigravityCompleteSummaryJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .milliseconds(200))

        // Cold start populates cached project.
        _ = try await runtime.refresh().get()

        // Manual refresh marks planBodyRead due while preserving cached project.
        runtime.forgetHourlyReads()
        concurrentPass.value = true
        let snapshot = try await runtime.refresh().get()

        let arrived = await barrier.arrivedKeys()
        XCTAssertEqual(arrived, [
            AntigravityUsageClient.loadCodeAssistPath,
            AntigravityUsageClient.quotaSummaryPath
        ])
        XCTAssertEqual(snapshot.lines.count, 4)
    }

    func testAntigravityWarmDueRefreshRetriesQuotaSummaryWhenProjectChanges() async throws {
        let currentProject = TestSwitch("proj-1")
        let http = RoutingHTTPClient { request in
            switch request.url.path {
            case AntigravityUsageClient.loadCodeAssistPath:
                return Self.ok(Self.antigravityCodeAssistJSON(project: currentProject.value))
            case AntigravityUsageClient.quotaSummaryPath:
                let project = request.body.flatMap(ProviderParse.jsonObject)?["project"] as? String
                guard project == currentProject.value else {
                    return HTTPResponse(statusCode: 403, headers: [:], body: Data())
                }
                return Self.ok(Self.antigravityCompleteSummaryJSON)
            default:
                return HTTPResponse(statusCode: 404, headers: [:], body: Data())
            }
        }
        let runtime = try makeAntigravityRuntime(http: http, hedgeDelay: .milliseconds(200))
        _ = try await runtime.refresh().get()

        currentProject.value = "proj-2"
        runtime.forgetHourlyReads()
        let snapshot = try await runtime.refresh().get()

        let projectsSent = http.requests
            .filter { $0.url.path == AntigravityUsageClient.quotaSummaryPath }
            .compactMap { $0.body.flatMap(ProviderParse.jsonObject)?["project"] as? String }
        XCTAssertTrue(projectsSent.contains("proj-2"))
        XCTAssertEqual(snapshot.lines.count, 4)
    }

    // MARK: - Helpers

    nonisolated private static let cursorRenewedToken = "e30." + Data(#"{"sub":"auth0|user_renewed"}"#.utf8).base64EncodedString()
        .replacingOccurrences(of: "=", with: "") + ".sig"

    private func used(_ line: MetricLine?) -> Double? {
        guard case .progress(_, let used, _, _, _, _)? = line else { return nil }
        return used
    }

    nonisolated private static let personalUsageJSON = #"""
    {"enabled":true,"planUsage":{"limit":2000,"remaining":1500,"totalPercentUsed":25}}
    """#

    nonisolated private static let grokCreditsJSON = #"""
    {"config":{"currentPeriod":{"type":"USAGE_PERIOD_TYPE_WEEKLY","start":"2026-06-30T21:36:52+00:00","end":"2026-07-07T21:36:52+00:00"},"creditUsagePercent":40}}
    """#

    nonisolated private static let ollamaBalanceJSON = #"""
    {"included":{"session":{"remaining_percent":75,"resets_at":"2099-01-01T00:00:00Z"}}}
    """#

    nonisolated private static let zaiQuotaJSON = #"""
    {"data":{"limits":[{"type":"TOKENS_LIMIT","unit":3,"number":5,"percentage":30,"nextResetTime":4070908800000}]}}
    """#

    nonisolated private static let claudeUsageJSON = #"""
    {"five_hour":{"utilization":42,"resets_at":"2099-01-01T00:00:00.000Z"}}
    """#

    nonisolated private static let claudeProfileJSON = #"""
    {"account":{"uuid":"acct"},"organization":{"uuid":"6a9f1c2e-1b4d-4c3a-9e8f-0123456789ab","organization_type":"claude_max"}}
    """#

    nonisolated private static let claudeGrantsJSON = #"""
    {"cedar_ember":{"eligible":true,"grants":[{"id":"g","resets_left":1,"ends_at":null}],"next_grant_id":"g"}}
    """#

    nonisolated private static let antigravityCompleteSummaryJSON = #"""
    {"groups":[{"buckets":[
      {"bucketId":"gemini-5h","remainingFraction":0.8},
      {"bucketId":"gemini-weekly","remainingFraction":0.6},
      {"bucketId":"3p-5h","remainingFraction":0.5},
      {"bucketId":"3p-weekly","remainingFraction":0.4}
    ]}]}
    """#

    nonisolated private static func antigravityCodeAssistJSON(project: String) -> String {
        #"{"cloudaicompanionProject":"\#(project)","paidTier":{"id":"g1-pro-tier","name":"Google AI Pro"}}"#
    }

    private func makeCursorRuntime(http: RoutingHTTPClient, accessToken: String = Self.cursorToken) throws -> AccountProviderRuntime {
        let account = Account(kind: .cursor, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(
            accessToken: accessToken,
            refreshToken: "refresh",
            expiresAt: Date().addingTimeInterval(30 * 86_400)
        )), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeGrokRuntime(
        http: RoutingHTTPClient,
        accessToken: String = "token",
        refreshToken: String? = "refresh"
    ) throws -> AccountProviderRuntime {
        let account = Account(kind: .grok, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(
            accessToken: accessToken,
            refreshToken: refreshToken,
            expiresAt: Date().addingTimeInterval(3600)
        )), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeOllamaRuntime(http: RoutingHTTPClient) throws -> AccountProviderRuntime {
        let account = Account(kind: .ollama, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.apiKey("key"), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeZAIRuntime(http: RoutingHTTPClient) throws -> AccountProviderRuntime {
        let account = Account(kind: .zai, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.apiKey("key"), for: account.id)
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeClaudeRuntime(http: RoutingHTTPClient, clock: TestClock? = nil) throws -> AccountProviderRuntime {
        let account = Account(kind: .claude, label: "Work")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(accessToken: "token-a", refreshToken: "refresh-a")), for: account.id)
        if let clock {
            return AccountProviderRuntime(account: account, vault: vault, http: http, now: { clock.now })
        }
        return AccountProviderRuntime(account: account, vault: vault, http: http)
    }

    private func makeAntigravityRuntime(
        http: RoutingHTTPClient,
        hedgeDelay: Duration = AntigravityUsageClient.defaultHedgeDelay
    ) throws -> AccountProviderRuntime {
        let account = Account(kind: .antigravity, label: "Google Account")
        let vault = InMemoryCredentialVault()
        try vault.save(.oauth(OAuthTokens(
            accessToken: "access",
            refreshToken: "refresh",
            expiresAt: .distantFuture
        )), for: account.id)
        return AccountProviderRuntime(
            account: account,
            vault: vault,
            http: http,
            antigravityHedgeDelay: hedgeDelay
        )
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
