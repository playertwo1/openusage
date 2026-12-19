import Foundation

@MainActor
final class AccountProviderRuntime: ProviderRuntime {
    private(set) var account: Account
    private(set) var provider: Provider
    let vault: any CredentialVault
    let http: any HTTPClient
    let now: () -> Date
    let antigravityHedgeDelay: Duration
    var planRead = SecondaryRead<String>()
    var planBodyRead = SecondaryRead<Data>()
    var cursorStripeRead = SecondaryRead<Data>()
    var cursorCreditsRead = SecondaryRead<Data>()
    var codexResetCreditsRead = SecondaryRead<HTTPResponse>()
    var claude: ClaudeAccountState
    var codexMatchedCreditIDs: [String: String] = [:]

    init(
        account: Account,
        vault: any CredentialVault,
        http: any HTTPClient = URLSessionHTTPClient(),
        now: @escaping () -> Date = Date.init,
        claudeSessions: ClaudeSessions = ClaudeSessions(),
        antigravityHedgeDelay: Duration = AntigravityUsageClient.defaultHedgeDelay
    ) {
        self.account = account
        claude = ClaudeAccountState(sessions: claudeSessions)
        self.vault = vault
        self.http = http
        self.now = now
        self.antigravityHedgeDelay = antigravityHedgeDelay
        provider = Self.provider(for: account)
    }

    func update(_ account: Account) {
        self.account = account
        provider = Self.provider(for: account)
    }

    func forgetHourlyReads() {
        planRead.forget()
        planBodyRead.forget()
        cursorStripeRead.forget()
        cursorCreditsRead.forget()
        codexResetCreditsRead.forget()
        claude.forcedReadsPending = true
    }

    static func provider(for account: Account) -> Provider {
        Provider(id: account.cardID, kind: account.kind, accountLabel: account.label)
    }

    func resetClaimService(
        refreshAccount: @escaping @MainActor () async -> WidgetDataStore.RefreshOutcome
    ) -> ResetClaimService? {
        switch account.kind {
        case .claude:
            let status = claude.session?.resetGrants.check?.status
            return ResetClaimService(
                accountID: account.cardID,
                isClaimable: status?.claimableGrantID != nil,
                confirmDetail: status?.confirmDetail,
                claimReset: { [self] _, redeemRequestID in await claimClaudeResetGrant(redeemRequestID: redeemRequestID) },
                refreshAccount: refreshAccount,
                refreshDelay: .seconds(30)
            )
        case .codex:
            return ResetClaimService(
                accountID: account.cardID,
                isClaimable: true,
                confirmDetail: nil,
                claimReset: { [self] expiry, redeemRequestID in
                    await claimCodexResetCredit(expiringAt: expiry, redeemRequestID: redeemRequestID)
                },
                refreshAccount: refreshAccount,
                refreshDelay: .seconds(5)
            )
        case .cursor, .antigravity, .copilot, .grok, .ollama, .opencodeGo, .openrouter, .zai:
            return nil
        }
    }

    func refresh() async -> Result<ProviderSnapshot, RefreshFailure> {
        do {
            let usage = try await refresh(try await loadCredential())
            return .success(ProviderSnapshot(provider: provider, plan: usage.plan, lines: usage.lines))
        } catch {
            return .failure(RefreshFailure(error: error))
        }
    }

    func loadCredential() async throws -> AccountCredential {
        guard let credential = try await loadOffMainActor({ [vault, account] in try vault.load(account.id) }) else {
            throw ProviderError.signInExpired(account.kind)
        }
        return credential
    }

    private func refresh(_ credential: AccountCredential) async throws -> ProviderUsage {
        switch account.kind {
        case .claude: try await refreshClaude(credential)
        case .codex: try await refreshCodex(credential)
        case .cursor: try await refreshCursor(credential)
        case .antigravity: try await refreshAntigravity(credential)
        case .copilot: try await refreshCopilot(credential)
        case .grok: try await refreshGrok(credential)
        case .ollama: try await refreshOllama(credential)
        case .opencodeGo: try await refreshOpenCode(credential)
        case .openrouter: try await refreshOpenRouter(credential)
        case .zai: try await refreshZAI(credential)
        }
    }

    func freshTokens(
        _ credential: AccountCredential,
        grant: (String, any HTTPClient, Date) async throws -> OAuthGrant
    ) async throws -> OAuthTokens {
        guard case .oauth(let tokens) = credential else { throw ProviderError.invalidResponse }
        guard tokens.needsRefresh(at: now()) else { return tokens }
        return try await renewedTokens(tokens, grant: grant)
    }

    /// The usage read with the sign-in renewed once when the provider refuses the access token (401):
    /// a token whose expiry the login never reported, or one the provider cut short, is renewed through
    /// the account's own refresh token and the read retried; a second 401 is the expired sign-in. No
    /// other answer renews.
    func authorizedRead(
        _ credential: AccountCredential,
        grant: (String, any HTTPClient, Date) async throws -> OAuthGrant,
        read: (OAuthTokens) async throws -> HTTPResponse
    ) async throws -> (tokens: OAuthTokens, response: HTTPResponse) {
        var tokens = try await freshTokens(credential, grant: grant)
        var response = try await read(tokens)
        guard response.statusCode == 401, tokens.refreshToken != nil else { return (tokens, response) }
        AppLog.debug(.auth, "\(account.cardID) usage read unauthorized; renewing the sign-in once")
        tokens = try await renewedTokens(tokens, grant: grant)
        response = try await read(tokens)
        return (tokens, response)
    }

    private func renewedTokens(
        _ tokens: OAuthTokens,
        grant: (String, any HTTPClient, Date) async throws -> OAuthGrant
    ) async throws -> OAuthTokens {
        guard let refreshToken = tokens.refreshToken else { return tokens }
        var tokens = tokens
        let granted = try await grant(refreshToken, http, now())
        tokens.accessToken = granted.accessToken
        if let refresh = granted.refreshToken { tokens.refreshToken = refresh }
        tokens.expiresAt = granted.expiresAt
        try await replaceCredential(.oauth(tokens))
        return tokens
    }

    private func refreshCodex(_ credential: AccountCredential) async throws -> ProviderUsage {
        let (tokens, response) = try await authorizedRead(credential, grant: CodexLogin.refresh) { tokens in
            try await CodexUsageClient(http: http).fetchUsage(accessToken: tokens.accessToken, accountID: tokens.extras["chatgpt_account_id"])
        }
        let accountID = tokens.extras["chatgpt_account_id"]
        let resetCredits = await codexResetCredits(after: response, accessToken: tokens.accessToken, accountID: accountID)
        return try CodexUsageMapper.mapUsageResponse(response, resetCredits: resetCredits, now: now())
    }

    private func refreshCopilot(_ credential: AccountCredential) async throws -> ProviderUsage {
        guard case .oauth(let tokens) = credential else { throw ProviderError.invalidResponse }
        let response = try await CopilotUsageClient(http: http).fetchUsage(token: tokens.accessToken)
        try ProviderError.requireSuccess(response, kind: .copilot)
        return try CopilotUsageMapper.map(response)
    }

    private func refreshGrok(_ credential: AccountCredential) async throws -> ProviderUsage {
        let client = GrokUsageClient(httpClient: http)
        var tokens = try await freshTokens(credential, grant: GrokLogin.refresh)
        let initialToken = tokens.accessToken
        let planDue = planRead.isDue(at: now())
        async let initialUsage = client.fetchCreditsConfig(accessToken: initialToken)
        async let initialSettings = Self.optionalResponse(when: planDue) {
            try await client.fetchSettings(accessToken: initialToken)
        }

        var usage = try await initialUsage
        var refreshed = false
        if usage.statusCode == 401, tokens.refreshToken != nil {
            AppLog.debug(.auth, "\(account.cardID) usage read unauthorized; renewing the sign-in once")
            tokens = try await renewedTokens(tokens, grant: GrokLogin.refresh)
            refreshed = true
            usage = try await client.fetchCreditsConfig(accessToken: tokens.accessToken)
        }
        let mapped = try GrokUsageMapper.mapCreditsConfig(usage)
        if planDue {
            let settings: HTTPResponse?
            if refreshed {
                _ = await initialSettings
                settings = try? await client.fetchSettings(accessToken: tokens.accessToken)
            } else {
                settings = await initialSettings
            }
            planRead.record(settings.flatMap(GrokUsageMapper.planName(from:)), at: now())
        }
        return ProviderUsage(plan: planRead.value, lines: mapped.lines)
    }

    private func refreshCursor(_ credential: AccountCredential) async throws -> ProviderUsage {
        var tokens = try await cursorTokens(credential)
        let client = CursorUsageClient(http: http)
        let initialToken = tokens.accessToken
        let planDue = planRead.isDue(at: now())

        async let initialUsage = client.fetchUsage(accessToken: initialToken)
        async let initialPlanBody = Self.optionalSuccessBody(when: planDue) {
            try await client.fetchPlan(accessToken: initialToken)
        }
        async let initialGrokBotBody = Self.optionalSuccessBody {
            try await client.fetchGrokBotUsage(accessToken: initialToken)
        }

        var usageResponse = try await initialUsage
        var refreshed = false
        if ProviderError.isAuthFailure(usageResponse) {
            tokens = try await refreshCursorTokens(tokens)
            refreshed = true
            usageResponse = try await client.fetchUsage(accessToken: tokens.accessToken)
        }
        try ProviderError.requireSuccess(usageResponse, kind: .cursor)
        guard let usage = ProviderParse.jsonObject(usageResponse.body) else {
            throw ProviderError.invalidResponse
        }

        if refreshed {
            let renewedToken = tokens.accessToken
            async let retriedPlanBody = Self.optionalSuccessBody(when: planDue) {
                try await client.fetchPlan(accessToken: renewedToken)
            }
            async let retriedGrokBotBody = Self.optionalSuccessBody {
                try await client.fetchGrokBotUsage(accessToken: renewedToken)
            }
            if planDue {
                recordCursorPlan(await retriedPlanBody)
            }
            var mapped = try await cursorUsage(usage, client: client, accessToken: renewedToken)
            if let grokBot = (await retriedGrokBotBody).flatMap(ProviderParse.jsonObject),
               let line = CursorUsageMapper.mapGrokBotUsage(grokBot) {
                mapped.lines.append(line)
            }
            _ = await (initialPlanBody, initialGrokBotBody)
            return mapped
        }

        if planDue {
            recordCursorPlan(await initialPlanBody)
        }
        var mapped = try await cursorUsage(usage, client: client, accessToken: initialToken)
        if let grokBot = (await initialGrokBotBody).flatMap(ProviderParse.jsonObject),
           let line = CursorUsageMapper.mapGrokBotUsage(grokBot) {
            mapped.lines.append(line)
        }
        return mapped
    }

    private func refreshAntigravity(_ credential: AccountCredential) async throws -> ProviderUsage {
        let tokens = try await freshTokens(credential, grant: AntigravityLogin.refresh)
        let client = AntigravityUsageClient(http: http, hedgeDelay: antigravityHedgeDelay)
        let accessToken = tokens.accessToken
        let planDue = planBodyRead.isDue(at: now())
        let cachedProject = planBodyRead.value.flatMap(AntigravityUsageMapper.parseProject)

        let bodies: [Data]
        var loadedCodeAssist: Data?
        if planDue, let cachedProject {
            async let freshCodeAssist = Self.captureResult {
                try await client.loadCodeAssist(token: accessToken)
            }
            async let speculativeBodies = Self.captureResult {
                try await client.quotaSummary(token: accessToken, project: cachedProject)
            }
            let codeAssistResult = await freshCodeAssist
            loadedCodeAssist = try? codeAssistResult.get()
            let freshProject = loadedCodeAssist.flatMap(AntigravityUsageMapper.parseProject)
            if let freshProject, freshProject != cachedProject {
                _ = await speculativeBodies
                bodies = try await client.quotaSummary(token: accessToken, project: freshProject)
            } else {
                let speculativeResult = await speculativeBodies
                bodies = try speculativeResult.get()
            }
        } else if planDue {
            loadedCodeAssist = try? await client.loadCodeAssist(token: accessToken)
            let project = (loadedCodeAssist ?? planBodyRead.value).flatMap(AntigravityUsageMapper.parseProject)
            bodies = try await client.quotaSummary(token: accessToken, project: project)
        } else {
            bodies = try await client.quotaSummary(token: accessToken, project: cachedProject)
        }

        guard let lines = AntigravityUsageMapper.parseQuotaSummaries(bodies) else { throw ProviderError.invalidResponse }
        if planDue {
            planBodyRead.record(loadedCodeAssist, at: now())
        }
        return ProviderUsage(
            plan: planBodyRead.value.flatMap(AntigravityUsageMapper.parseLoadCodeAssistPlan),
            lines: lines
        )
    }

    private func refreshOllama(_ credential: AccountCredential) async throws -> ProviderUsage {
        guard case .apiKey(let key) = credential else { throw ProviderError.invalidResponse }
        let client = OllamaUsageClient(http: http)
        let planDue = planBodyRead.isDue(at: now())
        async let balanceResponse = client.fetchBalance(apiKey: key)
        async let accountBody = Self.optionalSuccessBody(when: planDue) {
            try await client.fetchAccount(apiKey: key)
        }
        let balance = try await balanceResponse
        try ProviderError.requireSuccess(balance, kind: .ollama)
        if planDue {
            planBodyRead.record(await accountBody, at: now())
        }
        return try OllamaUsageMapper.map(balanceBody: balance.body, accountBody: planBodyRead.value)
    }

    private func refreshOpenCode(_ credential: AccountCredential) async throws -> ProviderUsage {
        guard case .apiKey(let key) = credential else { throw ProviderError.invalidResponse }
        let response = try await OpenCodeUsageClient(http: http).fetchUsage(apiKey: key)
        if response.statusCode == 403, OpenCodeUsageMapper.errorType(in: response) == "EntitlementError" {
            throw ProviderError.unavailable("No OpenCode Go subscription on this account.")
        }
        try ProviderError.requireSuccess(response, kind: .opencodeGo)
        return ProviderUsage(plan: OpenCodeUsageMapper.plan, lines: try OpenCodeUsageMapper.meterLines(response))
    }

    private enum OpenRouterEndpoint {
        case data([String: Any])
        case keyRejected
        case failed(Error)
    }

    nonisolated static func captureResult<Value: Sendable>(
        _ call: @Sendable () async throws -> Value
    ) async -> Result<Value, any Error> {
        do {
            return .success(try await call())
        } catch {
            return .failure(error)
        }
    }

    nonisolated static func optionalResponse(
        when shouldFetch: Bool = true,
        _ request: @Sendable () async throws -> HTTPResponse
    ) async -> HTTPResponse? {
        guard shouldFetch else { return nil }
        return try? await request()
    }

    nonisolated static func optionalSuccessBody(
        when shouldFetch: Bool = true,
        _ request: @Sendable () async throws -> HTTPResponse?
    ) async -> Data? {
        guard shouldFetch else { return nil }
        guard let response = try? await request(), (200..<300).contains(response.statusCode) else { return nil }
        return response.body
    }

    private func openRouterEndpoint(_ result: Result<HTTPResponse, any Error>) -> OpenRouterEndpoint {
        do {
            let response = try result.get()
            if ProviderError.isAuthFailure(response) { return .keyRejected }
            try ProviderError.requireSuccess(response, kind: .openrouter)
            guard let data = OpenRouterUsageMapper.dataObject(response.body) else {
                return .failed(ProviderError.invalidResponse)
            }
            return .data(data)
        } catch {
            return .failed(error)
        }
    }

    private func refreshOpenRouter(_ credential: AccountCredential) async throws -> ProviderUsage {
        guard case .apiKey(let key) = credential else { throw ProviderError.invalidResponse }
        let client = OpenRouterUsageClient(http: http)
        async let creditsResult = Self.captureResult { try await client.fetchCredits(apiKey: key) }
        async let keyInfoResult = Self.captureResult { try await client.fetchKey(apiKey: key) }
        let credits = openRouterEndpoint(await creditsResult)
        let keyInfo = openRouterEndpoint(await keyInfoResult)
        var lines: [MetricLine] = []
        var plan: String?
        if case .data(let data) = credits {
            lines += OpenRouterUsageMapper.creditsLines(from: data)
        }
        if case .data(let data) = keyInfo {
            let mapped = OpenRouterUsageMapper.keyMetrics(from: data)
            plan = mapped.plan
            lines += mapped.lines
        }
        if !lines.isEmpty { return ProviderUsage(plan: plan, lines: lines) }
        // The key is only invalid when both endpoints reject it: OpenRouter gates some endpoints to
        // specific key types, so a lone 403 is a valid key that cannot read that endpoint.
        if case .keyRejected = credits, case .keyRejected = keyInfo {
            throw ProviderError.signInExpired(.openrouter)
        }
        let failures = [credits, keyInfo].compactMap { outcome -> Error? in
            if case .failed(let error) = outcome { return error }
            return nil
        }
        throw failures.first ?? ProviderError.invalidResponse
    }

    private func refreshZAI(_ credential: AccountCredential) async throws -> ProviderUsage {
        guard case .apiKey(let key) = credential else { throw ProviderError.invalidResponse }
        let client = ZAIUsageClient(http: http)
        let planDue = planBodyRead.isDue(at: now())
        async let quotaResponse = client.fetchQuota(apiKey: key)
        async let subscriptionBody = Self.optionalSuccessBody(when: planDue) {
            try await client.fetchSubscription(apiKey: key)
        }
        let quota = try await quotaResponse
        try ProviderError.requireSuccess(quota, kind: .zai)
        if planDue {
            planBodyRead.record(await subscriptionBody, at: now())
        }
        return try ZAIUsageMapper.map(quotaBody: quota.body, subscriptionBody: planBodyRead.value)
    }

    func replaceCredential(_ credential: AccountCredential) async throws {
        try await loadOffMainActor { [vault, account] in try vault.update(credential, for: account.id) }
    }
}
