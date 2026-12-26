import Foundation

extension AccountProviderRuntime {
    func cursorUsage(_ usage: [String: Any], client: CursorUsageClient, accessToken: String) async throws
        -> ProviderUsage
    {
        async let grokBotBody = Self.optionalBody { try await client.fetchGrokBotUsage(accessToken: accessToken) }

        if planRead.isDue(at: now()) {
            let planBody = await Self.optionalBody { try await client.fetchPlan(accessToken: accessToken) }
            let fresh =
                planBody
                .flatMap(ProviderParse.jsonObject)
                .flatMap { ($0["planInfo"] as? [String: Any])?["planName"] as? String }
                .flatMap { $0.trimmingCharacters(in: .whitespacesAndNewlines).nilIfEmpty }
            planRead.record(fresh, at: now())
        }
        let planName = planRead.value
        let facts = CursorPlanUsageFacts(usage: usage)
        let fallback = CursorUsageMapper.shouldUseRequestBasedFallback(facts: facts, planName: planName)

        var mapped: ProviderUsage
        if fallback.shouldFallback {
            async let summaryBody = Self.optionalBody { try await client.fetchUsageSummary(accessToken: accessToken) }
            async let requestBody = Self.optionalBody {
                try await client.fetchRequestBasedUsage(accessToken: accessToken)
            }
            mapped = try CursorUsageSummaryMapper.map(
                summary: (await summaryBody).flatMap(ProviderParse.jsonObject),
                requestUsage: (await requestBody).flatMap(ProviderParse.jsonObject),
                planName: planName,
                unavailableMessage: fallback.message
            )
        } else if facts.shouldTryGenericRequestFallback,
            let requestUsage = await Self.optionalBody({
                try await client.fetchRequestBasedUsage(accessToken: accessToken)
            })
            .flatMap(ProviderParse.jsonObject),
            let requestBased = try? CursorUsageSummaryMapper.map(
                summary: nil, requestUsage: requestUsage, planName: planName, unavailableMessage: ""
            )
        {
            mapped = requestBased
        } else {
            let stripeDue = cursorStripeRead.isDue(at: now())
            let creditsDue = cursorCreditsRead.isDue(at: now())

            async let freshStripeBody = Self.optionalBody(when: stripeDue) {
                try await client.fetchStripeBalance(accessToken: accessToken)
            }
            async let freshCreditsBody = Self.optionalBody(when: creditsDue) {
                try await client.fetchCredits(accessToken: accessToken)
            }
            async let summaryBody = Self.optionalBody(when: facts.isTeamByShape) {
                try await client.fetchUsageSummary(accessToken: accessToken)
            }

            let (stripeResult, creditsResult, summaryResult) = await (freshStripeBody, freshCreditsBody, summaryBody)
            if stripeDue { cursorStripeRead.record(stripeResult, at: now()) }
            if creditsDue { cursorCreditsRead.record(creditsResult, at: now()) }

            let stripe = cursorStripeRead.value.flatMap(ProviderParse.jsonObject)
            let creditGrants = cursorCreditsRead.value.flatMap(ProviderParse.jsonObject)
            mapped = try CursorUsageMapper.mapUsage(
                usage: usage,
                planName: planName,
                creditGrants: creditGrants,
                stripeBalanceCents: CursorUsageMapper.stripeBalanceCents(from: stripe)
            )
            if let summary = summaryResult.flatMap(ProviderParse.jsonObject),
                CursorUsageSummaryMapper.hasUsableSummaryPayload(summary)
            {
                CursorUsageSummaryMapper.appendMissingOnDemand(from: summary, to: &mapped.lines)
                mapped.plan =
                    CursorUsageMapper.resolvedPlanLabel(
                        planInfoName: planName,
                        membershipType: summary["membershipType"] as? String
                    ) ?? mapped.plan
            }
        }

        if let grokBot = (await grokBotBody).flatMap(ProviderParse.jsonObject),
            let line = CursorUsageMapper.mapGrokBotUsage(grokBot)
        {
            mapped.lines.append(line)
        }
        return mapped
    }

    nonisolated private static func optionalBody(
        when shouldFetch: Bool,
        _ request: @Sendable () async throws -> HTTPResponse?
    ) async -> Data? {
        guard shouldFetch else { return nil }
        return await optionalBody(request)
    }

    nonisolated private static func optionalBody(_ request: @Sendable () async throws -> HTTPResponse?) async -> Data? {
        guard let response = try? await request(), (200..<300).contains(response.statusCode) else { return nil }
        return response.body
    }
}
