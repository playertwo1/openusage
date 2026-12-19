import Foundation

extension AntigravityLogin {
    static func refresh(_ refreshToken: String, http: any HTTPClient, now: Date) async throws -> OAuthGrant {
        let unavailable = ProviderError.unavailable(AntigravityUsageClient.unavailableMessage)
        let form = [
            "client_id=\(clientID.urlFormEncoded)",
            "client_secret=\(clientSecret.urlFormEncoded)",
            "refresh_token=\(refreshToken.urlFormEncoded)",
            "grant_type=refresh_token"
        ].joined(separator: "&")
        let request = HTTPRequest(
            method: "POST",
            url: tokenURL,
            headers: ["Content-Type": "application/x-www-form-urlencoded"],
            body: Data(form.utf8),
            timeout: 15
        )
        guard let response = try? await http.send(request) else { throw unavailable }
        switch response.statusCode {
        case 200..<300:
            guard let token = try? JSONDecoder().decode(OAuthTokenResponse.self, from: response.body),
                  !token.accessToken.isEmpty
            else {
                throw unavailable
            }
            return OAuthGrant(accessToken: token.accessToken, expiresAt: now.addingTimeInterval(token.expiresIn ?? 3600))
        case 408, 429:
            throw unavailable
        case 400..<500:
            throw ProviderError.signInExpired(.antigravity)
        default:
            throw unavailable
        }
    }
}

struct AntigravityUsageClient: Sendable {
    static let unavailableMessage = "Antigravity usage is temporarily unavailable. Try again shortly."
    static let defaultHedgeDelay: Duration = .seconds(2)
    // The daily endpoint can omit Gemini quotas from a successful response; prefer production.
    static let cloudCodeURLs = [
        "https://cloudcode-pa.googleapis.com",
        "https://daily-cloudcode-pa.googleapis.com"
    ]
    static let loadCodeAssistPath = "/v1internal:loadCodeAssist"
    static let quotaSummaryPath = "/v1internal:retrieveUserQuotaSummary"

    var http: any HTTPClient
    var hedgeDelay: Duration

    init(http: any HTTPClient = URLSessionHTTPClient(), hedgeDelay: Duration = Self.defaultHedgeDelay) {
        self.http = http
        self.hedgeDelay = hedgeDelay
    }

    private enum HedgeEvent: Sendable {
        case response(hostIndex: Int, response: HTTPResponse?)
        case hedgeTimerFired
        case hedgeTimerCancelled
    }

    /// `loadCodeAssist` with Antigravity's client metadata. Without it the response carries only
    /// `allowedTiers` — no `currentTier`/`paidTier` — so the plan can't be read. Production is tried
    /// first; daily is hedged after `hedgeDelay` or launched immediately on primary non-auth failure.
    /// A 401/403 is an expired sign-in (the same token would fail on the other base).
    func loadCodeAssist(token: String) async throws -> Data {
        let urls = Self.cloudCodeURLs.compactMap { URL(string: $0 + Self.loadCodeAssistPath) }
        guard let primaryURL = urls.first else { throw ProviderError.unavailable(Self.unavailableMessage) }
        let backupURL = urls.count > 1 ? urls[1] : nil
        let totalHosts = urls.count
        let client = self

        let outcome = await withTaskGroup(of: HedgeEvent.self, returning: Result<Data, ProviderError>.self) { group in
            group.addTask {
                .response(hostIndex: 0, response: await client.sendCloudCode(url: primaryURL, token: token, payload: Self.loadCodeAssistPayload))
            }
            if backupURL != nil {
                group.addTask {
                    do {
                        try await Task.sleep(for: client.hedgeDelay)
                        return .hedgeTimerFired
                    } catch {
                        return .hedgeTimerCancelled
                    }
                }
            }

            var backupStarted = false
            var completedHosts = 0

            while let event = await group.next() {
                switch event {
                case .hedgeTimerCancelled:
                    continue
                case .hedgeTimerFired:
                    if !backupStarted, let backupURL {
                        backupStarted = true
                        group.addTask {
                            .response(hostIndex: 1, response: await client.sendCloudCode(url: backupURL, token: token, payload: Self.loadCodeAssistPayload))
                        }
                    }
                case .response(let hostIndex, let response):
                    if let response, ProviderError.isAuthFailure(response) {
                        group.cancelAll()
                        return .failure(.signInExpired(.antigravity))
                    }
                    if let response, (200..<300).contains(response.statusCode) {
                        group.cancelAll()
                        return .success(response.body)
                    }
                    completedHosts += 1
                    if hostIndex == 0, !backupStarted, let backupURL {
                        backupStarted = true
                        group.addTask {
                            .response(hostIndex: 1, response: await client.sendCloudCode(url: backupURL, token: token, payload: Self.loadCodeAssistPayload))
                        }
                    }
                    if completedHosts >= totalHosts {
                        group.cancelAll()
                        return .failure(.unavailable(Self.unavailableMessage))
                    }
                }
            }
            return .failure(.unavailable(Self.unavailableMessage))
        }
        return try outcome.get()
    }

    /// The Antigravity client's own User-Agent shape (`%s/%s (aidev_client; os_type=…; arch=…)` in its
    /// language server). Google marks other callers `UNSUPPORTED_CLIENT` and drops `paidTier`.
    static let clientUserAgent: String = {
        #if arch(arm64)
        let arch = "arm64"
        #else
        let arch = "amd64"
        #endif
        return "antigravity/2.24.0 (aidev_client; os_type=darwin; arch=\(arch))"
    }()

    static let loadCodeAssistPayload = Data(
        #"{"metadata":{"ideType":"ANTIGRAVITY","platform":"PLATFORM_UNSPECIFIED","pluginType":"GEMINI"}}"#.utf8
    )

    func quotaSummary(token: String, project: String?) async throws -> [Data] {
        let body = project.map { ["project": $0] } ?? [:]
        let payload = (try? JSONSerialization.data(withJSONObject: body)) ?? Data("{}".utf8)
        let urls = Self.cloudCodeURLs.compactMap { URL(string: $0 + Self.quotaSummaryPath) }
        guard let primaryURL = urls.first else { throw ProviderError.unavailable(Self.unavailableMessage) }
        let backupURL = urls.count > 1 ? urls[1] : nil
        let totalHosts = urls.count
        let client = self

        let outcome = await withTaskGroup(of: HedgeEvent.self, returning: Result<[Data], ProviderError>.self) { group in
            group.addTask {
                .response(hostIndex: 0, response: await client.sendCloudCode(url: primaryURL, token: token, payload: payload))
            }
            if backupURL != nil {
                group.addTask {
                    do {
                        try await Task.sleep(for: client.hedgeDelay)
                        return .hedgeTimerFired
                    } catch {
                        return .hedgeTimerCancelled
                    }
                }
            }

            var backupStarted = false
            var completedHosts = 0
            var hostResponses: [Int: HTTPResponse] = [:]

            while let event = await group.next() {
                switch event {
                case .hedgeTimerCancelled:
                    continue
                case .hedgeTimerFired:
                    if !backupStarted, let backupURL {
                        backupStarted = true
                        group.addTask {
                            .response(hostIndex: 1, response: await client.sendCloudCode(url: backupURL, token: token, payload: payload))
                        }
                    }
                case .response(let hostIndex, let response):
                    completedHosts += 1
                    if let response {
                        hostResponses[hostIndex] = response
                    }
                    let isSuccess = response.map { (200..<300).contains($0.statusCode) } ?? false
                    if hostIndex == 0 {
                        if let response, isSuccess, AntigravityUsageMapper.isCompleteSummary(response.body) {
                            group.cancelAll()
                            return .success([response.body])
                        }
                        if !backupStarted, let backupURL {
                            backupStarted = true
                            group.addTask {
                                .response(hostIndex: 1, response: await client.sendCloudCode(url: backupURL, token: token, payload: payload))
                            }
                        }
                    } else if isSuccess {
                        group.cancelAll()
                        return Self.orderedSummaryResult(hostResponses: hostResponses, totalHosts: totalHosts)
                    }
                    if completedHosts >= totalHosts {
                        group.cancelAll()
                        return Self.orderedSummaryResult(hostResponses: hostResponses, totalHosts: totalHosts)
                    }
                }
            }
            return Self.orderedSummaryResult(hostResponses: hostResponses, totalHosts: totalHosts)
        }
        return try outcome.get()
    }

    private func sendCloudCode(url: URL, token: String, payload: Data) async -> HTTPResponse? {
        let request = Self.cloudCodeRequest(url: url, token: token, payload: payload)
        return try? await http.send(request)
    }

    private static func orderedSummaryResult(
        hostResponses: [Int: HTTPResponse],
        totalHosts: Int
    ) -> Result<[Data], ProviderError> {
        let ordered = (0..<totalHosts).compactMap { hostResponses[$0] }
        let bodies = ordered.filter { (200..<300).contains($0.statusCode) }.map(\.body)
        if !bodies.isEmpty { return .success(bodies) }
        if ordered.contains(where: ProviderError.isAuthFailure) { return .failure(.signInExpired(.antigravity)) }
        return .failure(.unavailable(Self.unavailableMessage))
    }

    private static func cloudCodeRequest(url: URL, token: String, payload: Data) -> HTTPRequest {
        HTTPRequest(
            method: "POST",
            url: url,
            headers: [
                "Accept": "application/json",
                "Content-Type": "application/json",
                "Authorization": "Bearer \(token)",
                "User-Agent": clientUserAgent
            ],
            body: payload,
            timeout: 15
        )
    }
}
