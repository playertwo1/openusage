import Foundation
import Observation

@MainActor
@Observable
final class WidgetDataStore {
    @ObservationIgnored private var registry: WidgetRegistry
    @ObservationIgnored private var providersByID: [String: ProviderRuntime]
    private let cache: ProviderSnapshotCache
    private let defaults: UserDefaults
    private let now: () -> Date
    private let powerStateProvider: () -> AdaptiveRefreshPolicy.PowerState
    private let providerRefreshTimeout: TimeInterval

    private static let meterStyleKey = "meterStyle"
    private static let resetDisplayModeKey = "resetDisplayMode"
    private static let slowProviderRefreshThreshold: TimeInterval = 10
    static let defaultProviderRefreshTimeout: TimeInterval = 120

    var snapshots: [String: ProviderSnapshot] = [:]
    private var inFlight: [String: Task<Result<ProviderSnapshot, RefreshFailure>, Never>] = [:]
    var refreshingProviderIDs: Set<String> { Set(inFlight.keys) }
    var lastRefreshAt: Date?
    var nextRefreshAt: Date?
    private(set) var lastInteractionAt: Date?
    private(set) var powerState: AdaptiveRefreshPolicy.PowerState

    private(set) var backoffs: [String: RefreshBackoff] = [:]
    private(set) var authExpiredProviderIDs: Set<String> = []

    var refreshMode: RefreshMode {
        didSet {
            defaults.set(refreshMode.rawValue, forKey: RefreshSetting.modeKey)
            if refreshMode != oldValue {
                onRefreshScheduleChange?()
            }
        }
    }

    var meterStyle: WidgetDisplayMode {
        didSet { defaults.set(meterStyle.rawValue, forKey: Self.meterStyleKey) }
    }

    @ObservationIgnored var onRefreshOutcome: (@MainActor (ProviderKind, RefreshOutcome, Bool) -> Void)?
    @ObservationIgnored var onRefreshScheduleChange: (@MainActor () -> Void)?

    var resetDisplayMode: ResetDisplayMode {
        didSet { defaults.set(resetDisplayMode.rawValue, forKey: Self.resetDisplayModeKey) }
    }

    init(
        registry: WidgetRegistry,
        providers: [ProviderRuntime],
        cache: ProviderSnapshotCache = ProviderSnapshotCache(),
        defaults: UserDefaults = .standard,
        now: @escaping () -> Date = Date.init,
        powerStateProvider: @escaping () -> AdaptiveRefreshPolicy.PowerState = { .current },
        providerRefreshTimeout: TimeInterval = WidgetDataStore.defaultProviderRefreshTimeout
    ) {
        precondition(providerRefreshTimeout > 0)
        self.registry = registry
        self.providersByID = Dictionary(uniqueKeysWithValues: providers.map { ($0.provider.id, $0) })
        self.cache = cache
        self.defaults = defaults
        self.now = now
        self.powerStateProvider = powerStateProvider
        self.providerRefreshTimeout = providerRefreshTimeout
        self.refreshMode = RefreshSetting.loadMode(from: defaults)
        self.lastInteractionAt = RefreshSetting.loadLastInteractionAt(from: defaults)
        self.powerState = powerStateProvider()
        self.meterStyle = defaults.enumValue(forKey: Self.meterStyleKey, default: .remaining)
        self.resetDisplayMode = defaults.enumValue(forKey: Self.resetDisplayModeKey, default: .relative)
        let ids = Set(registry.providers.map(\.id))
        self.snapshots = cache.load().filter { ids.contains($0.key) }
        for (id, snapshot) in snapshots { providersByID[id]?.restore(snapshot) }
    }

    var effectiveRefreshInterval: TimeInterval? {
        RefreshSetting.effectiveInterval(
            mode: refreshMode,
            lastInteractionAt: lastInteractionAt,
            now: now(),
            powerState: powerState
        )
    }

    var activeStalenessThreshold: TimeInterval? {
        effectiveRefreshInterval.map { $0 * 2 }
    }

    @discardableResult
    func recordUserInteraction() -> Bool {
        let previousInterval = effectiveRefreshInterval
        let timestamp = now()
        lastInteractionAt = timestamp
        RefreshSetting.saveLastInteractionAt(timestamp, to: defaults)
        if effectiveRefreshInterval != previousInterval {
            onRefreshScheduleChange?()
            return true
        }
        return false
    }

    func nextRefreshAnchorDate(for interval: TimeInterval) -> Date {
        let current = now()
        var earliest: Date?
        for provider in registry.providers {
            if let backoff = backoffs[provider.id], backoff.holds(at: current, forced: false) {
                continue
            }
            guard let snapshot = snapshots[provider.id] else { continue }
            let age = current.timeIntervalSince(snapshot.refreshedAt)
            guard age >= 0, age < interval else { continue }
            if earliest == nil || snapshot.refreshedAt < earliest! {
                earliest = snapshot.refreshedAt
            }
        }
        return earliest ?? lastRefreshAt ?? current
    }

    func refreshPowerState() {
        let updated = powerStateProvider()
        guard updated != powerState else { return }
        powerState = updated
        onRefreshScheduleChange?()
    }

    func hasStaleProviderForActiveOpen() -> Bool {
        guard let interval = effectiveRefreshInterval else { return false }
        let current = now()
        for provider in registry.providers {
            if let backoff = backoffs[provider.id], backoff.holds(at: current, forced: false) {
                continue
            }
            guard let snapshot = snapshots[provider.id] else {
                return true
            }
            let age = current.timeIntervalSince(snapshot.refreshedAt)
            if age < 0 || age >= interval {
                return true
            }
        }
        return false
    }

    func apply(providers: [ProviderRuntime], registry: WidgetRegistry) {
        self.registry = registry
        providersByID = Dictionary(uniqueKeysWithValues: providers.map { ($0.provider.id, $0) })
        let ids = Set(providersByID.keys)
        for (id, task) in inFlight where !ids.contains(id) { task.cancel() }
        inFlight = inFlight.filter { ids.contains($0.key) }
        let next = snapshots.filter { ids.contains($0.key) }
        let removed = next.count < snapshots.count
        snapshots = next
        if removed { cache.save(next) }
        backoffs = backoffs.filter { ids.contains($0.key) }
        authExpiredProviderIDs.formIntersection(ids)
    }

    func refreshAll(force: Bool = false) async {
        await refreshPass(registry.providers.map(\.id), force: force)
    }

    private func refreshPass(_ providerIDs: [String], force: Bool) async {
        let start = ProcessInfo.processInfo.systemUptime
        AppLog.notice(.refresh, "batch start (\(providerIDs.count) providers, force=\(force))")
        let outcomes = await refresh(providerIDs: providerIDs, force: force)
        let didAttemptRefresh = outcomes.contains { $0 == .refreshed || $0 == .failed || $0 == .backedOff }
        if didAttemptRefresh || outcomes.isEmpty {
            lastRefreshAt = now()
        } else if let interval = effectiveRefreshInterval {
            lastRefreshAt = nextRefreshAnchorDate(for: interval)
        } else {
            lastRefreshAt = now()
        }
        let durationMs = durationMilliseconds(since: start)
        let refreshed = outcomes.count { $0 == .refreshed }
        let failed = outcomes.count { $0 == .failed }
        let cached = outcomes.count { $0 == .cacheHit }
        let backedOff = outcomes.count { $0 == .backedOff }
        AppLog.notice(
            .refresh,
            "batch end (\(durationMs)ms, \(refreshed) ok / \(failed) failed / \(cached) cached / \(backedOff) backed off)"
        )
    }

    @discardableResult
    func refresh(providerIDs: [String], force: Bool) async -> [RefreshOutcome] {
        let tasks = providerIDs.map { providerID in
            Task { await self.refresh(providerID: providerID, force: force, rereadHourly: force) }
        }
        var outcomes: [RefreshOutcome] = []
        outcomes.reserveCapacity(tasks.count)
        for task in tasks {
            outcomes.append(await task.value)
        }
        return outcomes
    }

    enum RefreshOutcome: Sendable { case refreshed, failed, cacheHit, skipped, backedOff }

    @discardableResult
    func refresh(providerID: String, force: Bool = false, rereadHourly: Bool = false) async -> RefreshOutcome {
        if !force, let shown = snapshots[providerID] {
            guard let interval = effectiveRefreshInterval else {
                AppLog.debug(.refresh, "cache hit \(providerID) (manual)")
                return .cacheHit
            }
            if (0..<interval).contains(now().timeIntervalSince(shown.refreshedAt)) {
                AppLog.debug(.refresh, "cache hit \(providerID)")
                return .cacheHit
            }
        }
        if !force { AppLog.debug(.refresh, "cache miss \(providerID)") }

        if let backoff = backoffs[providerID], backoff.holds(at: now(), forced: force) {
            AppLog.debug(
                .refresh, "backoff skip \(providerID) (\(Int(backoff.retryAt.timeIntervalSince(now())))s left)")
            return .backedOff
        }

        guard let provider = providersByID[providerID] else { return .skipped }
        guard inFlight[providerID] == nil else {
            AppLog.debug(.refresh, "cache skip \(providerID) (already in flight)")
            return .skipped
        }
        if rereadHourly { provider.forgetHourlyReads() }
        let start = ProcessInfo.processInfo.systemUptime
        let work = Task { [providerRefreshTimeout] in
            await ProviderRefreshDeadline.refresh(provider, timeout: providerRefreshTimeout)
        }
        inFlight[providerID] = work
        defer { if inFlight[providerID] == work { inFlight[providerID] = nil } }
        let result = await work.value
        guard providersByID[providerID] === provider else {
            AppLog.debug(.refresh, "dropped \(providerID) refresh; the account was removed")
            return .skipped
        }
        guard !Task.isCancelled else {
            AppLog.debug(.refresh, "cancelled \(providerID) refresh; keeping last-good snapshot")
            return .skipped
        }
        let durationMs = durationMilliseconds(since: start)
        if TimeInterval(durationMs) >= Self.slowProviderRefreshThreshold * 1000 {
            AppLog.warn(
                .refresh,
                "\(providerID) slow refresh (\(durationMs)ms, threshold=\(Int(Self.slowProviderRefreshThreshold * 1000))ms)"
            )
        }
        let snapshot: ProviderSnapshot
        switch result {
        case .failure(let failure):
            return recordFailure(failure, providerID: providerID, kind: provider.provider.kind, force: force)
        case .success(let refreshed): snapshot = refreshed
        }
        if backoffs[providerID] != nil { backoffs[providerID] = nil }
        authExpiredProviderIDs.remove(providerID)
        snapshots[providerID] = snapshot
        cache.save(snapshots)
        AppLog.info(.refresh, "\(providerID) ok (\(durationMs)ms)")
        onRefreshOutcome?(provider.provider.kind, .refreshed, force)
        return .refreshed
    }

    func refreshHourlyReads() async {
        let eligible: [(id: String, provider: ProviderRuntime, snapshot: ProviderSnapshot)] = registry.providers
            .compactMap { entry in
                let id = entry.id
                guard let provider = providersByID[id], inFlight[id] == nil, let snapshot = snapshots[id],
                    backoffs[id]?.holds(at: now(), forced: false) != true
                else { return nil }
                return (id, provider, snapshot)
            }
        guard !eligible.isEmpty else { return }

        var didChange = false
        await withTaskGroup(of: (Int, ProviderSnapshot)?.self) { group in
            for (index, entry) in eligible.enumerated() {
                let provider = entry.provider
                let snapshot = entry.snapshot
                group.addTask { [provider, snapshot] in
                    guard let updated = await provider.refreshHourlyReads(of: snapshot) else { return nil }
                    return (index, updated)
                }
            }
            for await result in group {
                guard let (index, updated) = result else { continue }
                let entry = eligible[index]
                guard providersByID[entry.id] === entry.provider,
                    snapshots[entry.id] == entry.snapshot
                else { continue }
                snapshots[entry.id] = updated
                didChange = true
            }
        }
        if didChange {
            cache.save(snapshots)
        }
    }

    private func recordFailure(_ failure: RefreshFailure, providerID: String, kind: ProviderKind, force: Bool)
        -> RefreshOutcome
    {
        if failure.kind == .authExpired {
            authExpiredProviderIDs.insert(providerID)
        } else {
            authExpiredProviderIDs.remove(providerID)
        }
        let backoff = RefreshBackoff.after(failure, previous: backoffs[providerID], now: now())
        backoffs[providerID] = backoff
        let wait = Int(backoff.retryAt.timeIntervalSince(now()))
        AppLog.warn(.refresh, "\(providerID) failed: \(failure.message) Next try in \(wait)s.")
        onRefreshOutcome?(kind, .failed, force)
        return .failed
    }

    private func durationMilliseconds(since start: TimeInterval) -> Int {
        max(0, Int((ProcessInfo.processInfo.systemUptime - start) * 1000))
    }

    func errorMessage(for providerID: String) -> String? {
        backoffs[providerID].flatMap { $0.providerAsked ? nil : $0.message }
    }

    func data(for descriptor: WidgetDescriptor) -> WidgetData {
        var result: WidgetData
        if let snapshot = snapshots[descriptor.providerID],
            let line = snapshot.line(label: descriptor.metricLabel),
            let data = resolve(line, descriptor: descriptor)
        {
            result = data
        } else {
            result = descriptor.sample
            result.hasData = false
        }

        result.displayMode = meterStyle
        result.resetDisplayMode = resetDisplayMode
        return result
    }

    func plan(for providerID: String) -> String? {
        snapshots[providerID]?.plan
    }

    static let stalenessThreshold = RefreshSetting.defaultInterval * 2

    func stalenessHint(for providerID: String) -> String? {
        if let backoff = backoffs[providerID], backoff.providerAsked, now() < backoff.retryAt {
            let name = providersByID[providerID]?.provider.displayName ?? "The provider"
            return
                "\(name) asked OpenUsage to wait. Retrying at \(Formatters.compactClock(backoff.retryAt, now: now()))."
        }
        guard let threshold = activeStalenessThreshold,
            let refreshedAt = snapshots[providerID]?.refreshedAt
        else { return nil }
        let age = now().timeIntervalSince(refreshedAt)
        guard age >= threshold, let duration = Formatters.compactDuration(age) else {
            return nil
        }
        return "Last updated \(duration) ago"
    }

    var hasStaleAccount: Bool {
        guard let lastRefreshAt, let interval = effectiveRefreshInterval else { return false }
        return snapshots.contains { id, snapshot in
            backoffs[id] != nil && lastRefreshAt.timeIntervalSince(snapshot.refreshedAt) >= interval
        }
    }

    private func resolve(_ line: MetricLine, descriptor: WidgetDescriptor) -> WidgetData? {
        switch line {
        case .progress(_, let used, let limit, let format, let resetsAt, let periodDurationMs):
            let normalizedUsed = format == .percent ? ProviderParse.clampPercent(used) : used
            var result = WidgetData(
                title: descriptor.sample.title,
                kind: format.metricKind,
                used: normalizedUsed,
                limit: limit,
                resetsAt: resetsAt,
                periodDurationMs: periodDurationMs
            )
            result.sessionStartSignal = descriptor.sample.sessionStartSignal
            return result
        case .values(_, let values, let expiriesAt):
            var data = descriptor.sample
            data.values = values
            data.limit = nil
            data.expiriesAt = expiriesAt
            data.hasData = !data.values.isEmpty
            return data
        case .badge(_, let text):
            var data = descriptor.sample
            data.valueTextOverride = text
            return data
        }
    }

}
