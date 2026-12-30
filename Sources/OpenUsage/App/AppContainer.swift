import Foundation
import Observation

@MainActor
@Observable
final class AppContainer {
    let accounts: AccountStore
    let layout: LayoutStore
    let dataStore: WidgetDataStore
    let renaming: AccountRenameStore
    let popover = PopoverState()
    let telemetry: TelemetryRecorder
    @ObservationIgnored private var providers: [AccountProviderRuntime]
    @ObservationIgnored private nonisolated(unsafe) var refreshTask: Task<Void, Never>?
    @ObservationIgnored private nonisolated(unsafe) var sleepTask: Task<Void, Never>?
    @ObservationIgnored private nonisolated(unsafe) var powerObservers: [NSObjectProtocol] = []

    @ObservationIgnored private let http: any HTTPClient
    @ObservationIgnored private let defaults: UserDefaults
    @ObservationIgnored private let claudeSessions: ClaudeSessions
    @ObservationIgnored private let quotaNotifications = QuotaNotificationEvaluator()

    init(
        accounts: AccountStore = AccountStore(),
        defaults: UserDefaults = .standard,
        http: any HTTPClient = URLSessionHTTPClient(),
        telemetry sink: any TelemetrySink,
        telemetryDefaults: UserDefaults
    ) {
        self.accounts = accounts
        self.http = http
        self.defaults = defaults
        let claudeSessions = ClaudeSessions(defaults: defaults)
        self.claudeSessions = claudeSessions
        let providers = ProviderCatalog.make(
            accounts: accounts.accounts, vault: accounts.credentialVault, http: http, claudeSessions: claudeSessions
        )
        let registry = WidgetRegistry.from(providers)
        let layout = LayoutStore(registry: registry, defaults: defaults)
        let dataStore = WidgetDataStore(
            registry: registry,
            providers: providers,
            cache: ProviderSnapshotCache(userDefaults: defaults),
            defaults: defaults
        )
        self.providers = providers
        self.layout = layout
        self.dataStore = dataStore
        self.renaming = AccountRenameStore(accounts: accounts)
        let telemetry = TelemetryRecorder(
            sink: sink,
            defaults: telemetryDefaults,
            snapshot: { [accounts, layout] in
                var kinds: [String] = []
                for kind in accounts.accounts.map(\.kind.rawValue) where !kinds.contains(kind) {
                    kinds.append(kind)
                }
                return TelemetryConfigSnapshot(
                    enabledProviders: kinds,
                    enabledMetricIDs: layout.visibleDescriptors.map(\.kindScopedKey),
                    pinnedMetricIDs: layout.pinnedMetricIDs.compactMap {
                        layout.registry.descriptor(id: $0)?.kindScopedKey
                    }.sorted()
                )
            }
        )
        dataStore.onRefreshOutcome = { [weak telemetry] kind, result, manual in
            telemetry?.record(providerID: kind.rawValue, result: result, manual: manual)
        }
        self.telemetry = telemetry
        dataStore.onRefreshScheduleChange = { [weak self] in
            self?.wakeRefreshLoop()
        }
        accounts.didChange = { [weak self] in self?.syncAccounts() }
        startPowerObservers()
    }

    deinit {
        refreshTask?.cancel()
        sleepTask?.cancel()
        for observer in powerObservers {
            NotificationCenter.default.removeObserver(observer)
        }
    }

    private var didRunHourlyForPass = false

    func recordUserInteraction(triggerRefreshIfStale: Bool = false) {
        let wokeForScheduleChange = dataStore.recordUserInteraction()
        if !wokeForScheduleChange,
            triggerRefreshIfStale,
            dataStore.refreshMode == .adaptive,
            dataStore.refreshingProviderIDs.isEmpty,
            dataStore.hasStaleProviderForActiveOpen()
        {
            wakeRefreshLoop()
        }
    }

    func refreshNow() async {
        dataStore.recordUserInteraction()
        await dataStore.refreshAll(force: true)
        await evaluateCredentialExpiryNotifications()
        didRunHourlyForPass = false
        wakeRefreshLoop()
    }

    func resetClaim(for providerID: String) -> ResetClaimService? {
        guard let runtime = providers.first(where: { $0.provider.id == providerID }) else { return nil }
        return runtime.resetClaimService { [dataStore] in
            await dataStore.refresh(providerID: providerID, force: true)
        }
    }

    func startRefreshing() {
        guard refreshTask == nil else { return }
        refreshTask = Task {
            await runRefreshPass()
            didRunHourlyForPass = false
            while !Task.isCancelled {
                guard let interval = dataStore.effectiveRefreshInterval else {
                    dataStore.nextRefreshAt = nil
                    _ = await sleepIndefinitelyUntilWoken()
                    continue
                }
                let base = dataStore.nextRefreshAnchorDate(for: interval)
                let nextRefreshDate = base.addingTimeInterval(interval)
                dataStore.nextRefreshAt = nextRefreshDate
                let remaining = nextRefreshDate.timeIntervalSinceNow
                if remaining <= 0 {
                    await runRefreshPass()
                    didRunHourlyForPass = false
                    continue
                }
                if !didRunHourlyForPass {
                    let midpoint = base.addingTimeInterval(interval / 2)
                    let untilMidpoint = midpoint.timeIntervalSinceNow
                    if untilMidpoint > 0 {
                        let woken = await sleepInterruptibly(for: untilMidpoint)
                        guard !Task.isCancelled else { return }
                        if woken { continue }
                    }
                    await dataStore.refreshHourlyReads()
                    didRunHourlyForPass = true
                    guard !Task.isCancelled else { return }
                    continue
                }
                let woken = await sleepInterruptibly(for: remaining)
                guard !Task.isCancelled else { return }
                if !woken {
                    await runRefreshPass()
                    didRunHourlyForPass = false
                }
            }
        }
    }

    private func runRefreshPass() async {
        await dataStore.refreshAll()
        await quotaNotifications.evaluate(
            layout.visibleDescriptors,
            data: dataStore.data(for:),
            isOn: { [defaults] in defaults.bool(forKey: $0.settingKey) },
            now: Date(),
            providerName: { [layout] id in layout.provider(id: id)?.fullName ?? id }
        )
        await evaluateCredentialExpiryNotifications()
        telemetry.tick()
    }

    private func evaluateCredentialExpiryNotifications() async {
        await quotaNotifications.evaluateCredentialExpiry(
            providers: providers.map(\.provider),
            authExpiredIDs: dataStore.authExpiredProviderIDs,
            isEnabled: defaults.bool(forKey: CredentialExpiryNotification.settingKey)
        )
    }

    private func wakeRefreshLoop() {
        sleepTask?.cancel()
        sleepTask = nil
    }

    private func sleepInterruptibly(for seconds: TimeInterval) async -> Bool {
        guard seconds > 0 else { return false }
        let target = ContinuousClock.now + .seconds(seconds)
        let task = Task {
            try? await Task.sleep(until: target, clock: .continuous)
        }
        sleepTask = task
        await task.value
        let wasWoken = task.isCancelled
        if sleepTask == task { sleepTask = nil }
        return wasWoken
    }

    private func sleepIndefinitelyUntilWoken() async -> Bool {
        let task = Task {
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(3600))
            }
        }
        sleepTask = task
        await task.value
        let wasWoken = task.isCancelled
        if sleepTask == task { sleepTask = nil }
        return wasWoken
    }

    private func startPowerObservers() {
        let center = NotificationCenter.default
        let names: [Notification.Name] = [
            .NSProcessInfoPowerStateDidChange,
            ProcessInfo.thermalStateDidChangeNotification,
        ]
        powerObservers = names.map { name in
            center.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                Task { @MainActor in self?.dataStore.refreshPowerState() }
            }
        }
    }

    private func syncAccounts() {
        let previousIDs = Set(providers.map(\.provider.id))
        providers = ProviderCatalog.make(
            accounts: accounts.accounts,
            vault: accounts.credentialVault,
            http: http,
            claudeSessions: claudeSessions,
            reusing: providers
        )
        let registry = WidgetRegistry.from(providers)
        layout.apply(registry: registry)
        if let id = popover.customizeProviderID, registry.provider(id: id) == nil {
            popover.customizeProviderID = nil
        }
        dataStore.apply(providers: providers, registry: registry)
        quotaNotifications.pruneCredentialExpiry(activeProviderIDs: Set(providers.map(\.provider.id)))
        for id in providers.map(\.provider.id) where !previousIDs.contains(id) {
            Task { await dataStore.refresh(providerID: id, force: true) }
        }
    }
}
