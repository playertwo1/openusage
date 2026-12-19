import Foundation

extension AccountProviderRuntime {
    func recordCursorPlan(_ planBody: Data?) {
        let fresh = planBody
            .flatMap(ProviderParse.jsonObject)
            .flatMap { ($0["planInfo"] as? [String: Any])?["planName"] as? String }
            .flatMap { $0.trimmingCharacters(in: .whitespacesAndNewlines).nilIfEmpty }
        planRead.record(fresh, at: now())
    }

    func cursorUsage(_ usage: [String: Any], client: CursorUsageClient, accessToken: String) async throws -> ProviderUsage {
        let planName = planRead.value
        let facts = CursorPlanUsageFacts(usage: usage)
        let fallback = CursorUsageMapper.shouldUseRequestBasedFallback(facts: facts, planName: planName)

        var mapped: ProviderUsage
        if fallback.shouldFallback {
            async let summaryBody = Self.optionalSuccessBody { try await client.fetchUsageSummary(accessToken: accessToken) }
            async let requestBody = Self.optionalSuccessBody { try await client.fetchRequestBasedUsage(accessToken: accessToken) }
            mapped = try CursorUsageSummaryMapper.map(
                summary: (await summaryBody).flatMap(ProviderParse.jsonObject),
                requestUsage: (await requestBody).flatMap(ProviderParse.jsonObject),
                planName: planName,
                unavailableMessage: fallback.message
            )
        } else if facts.shouldTryGenericRequestFallback,
                  let requestUsage = await Self.optionalSuccessBody({ try await client.fetchRequestBasedUsage(accessToken: accessToken) })
                      .flatMap(ProviderParse.jsonObject),
                  let requestBased = try? CursorUsageSummaryMapper.map(
                      summary: nil, requestUsage: requestUsage, planName: planName, unavailableMessage: ""
                  ) {
            mapped = requestBased
        } else {
            let stripeDue = cursorStripeRead.isDue(at: now())
            let creditsDue = cursorCreditsRead.isDue(at: now())

            async let freshStripeBody = Self.optionalSuccessBody(when: stripeDue) {
                try await client.fetchStripeBalance(accessToken: accessToken)
            }
            async let freshCreditsBody = Self.optionalSuccessBody(when: creditsDue) {
                try await client.fetchCredits(accessToken: accessToken)
            }
            async let summaryBody = Self.optionalSuccessBody(when: facts.isTeamByShape) {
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
               CursorUsageSummaryMapper.hasUsableSummaryPayload(summary) {
                CursorUsageSummaryMapper.appendMissingOnDemand(from: summary, to: &mapped.lines)
                mapped.plan = CursorUsageMapper.resolvedPlanLabel(
                    planInfoName: planName,
                    membershipType: summary["membershipType"] as? String
                ) ?? mapped.plan
            }
        }

        return mapped
    }
}
