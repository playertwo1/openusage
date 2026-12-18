import XCTest
@testable import OpenUsage

@MainActor
final class WidgetDataStoreTests: XCTestCase {
    func testRefreshAllPersistsAndPublishesAllProviderSnapshots() async {
        let fixtures = ["alpha", "beta", "gamma"].map { makeRuntime($0) }
        let ids = fixtures.map { $0.0.id }
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting(
            fixtures.map { $0.1 },
            defaults: defaults
        )

        await store.refreshAll()

        XCTAssertEqual(Set(store.snapshots.keys), Set(ids))
        let persisted = ProviderSnapshotCache(userDefaults: defaults, storageKey: "snapshots").load()
        XCTAssertEqual(Set(persisted.keys), Set(ids))
    }

    func testSingleProviderRefreshPersistsImmediately() async {
        let fixture = makeRuntime("single")
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting(
            [fixture.1],
            defaults: defaults
        )

        await store.refresh(providerID: fixture.0.id, force: true)

        let persisted = ProviderSnapshotCache(userDefaults: defaults, storageKey: "snapshots").load()
        XCTAssertNotNil(persisted[fixture.0.id])
    }

    func testAFinishedAccountShowsAndPersistsWithoutWaitingForThePass() async {
        let fast = makeRuntime("fast")
        let slowProvider = Provider(id: "slow", kind: .codex)
        let slowSnapshot = ProviderSnapshot(providerID: slowProvider.id, displayName: slowProvider.displayName, lines: [])
        let slow = SuspendedProviderRuntime(provider: slowProvider, snapshot: slowSnapshot)
        let countingDefaults = isolatedCountingDefaults()
        let cache = ProviderSnapshotCache(userDefaults: countingDefaults, storageKey: "snapshots")
        let store = WidgetDataStore.forTesting(
            [fast.1, slow],
            cache: cache,
            defaults: isolatedDefaults()
        )
        let refreshTask = Task { await store.refreshAll() }

        for _ in 0..<1_000 where !slow.didStart { await Task.yield() }
        for _ in 0..<1_000 where store.snapshots[fast.0.id] == nil { await Task.yield() }
        XCTAssertTrue(slow.didStart)
        XCTAssertNotNil(store.snapshots[fast.0.id], "a finished account shows without waiting for the pass")
        XCTAssertEqual(countingDefaults.setObjectCount, 0, "snapshot persistence is deferred until the batch pass finishes")
        XCTAssertNil(cache.load()[fast.0.id])

        slow.complete()
        await refreshTask.value

        XCTAssertEqual(countingDefaults.setObjectCount, 1, "batch pass persists all refreshed snapshots in one write")
        let persisted = cache.load()
        XCTAssertNotNil(persisted[fast.0.id])
        XCTAssertNotNil(persisted[slowProvider.id])
    }

    func testRefreshAllPersistsMultiProviderBatchInSingleSnapshotAndTelemetryWrite() async {
        let fixtures = ["alpha", "beta", "gamma"].map { makeRuntime($0) }
        let ids = fixtures.map { $0.0.id }
        let snapshotDefaults = isolatedCountingDefaults()
        let telemetryDefaults = isolatedCountingDefaults()
        let cache = ProviderSnapshotCache(userDefaults: snapshotDefaults, storageKey: "snapshots")
        let store = WidgetDataStore.forTesting(
            fixtures.map { $0.1 },
            cache: cache,
            defaults: isolatedDefaults()
        )
        let telemetry = TelemetryRecorder(
            sink: RecordingTelemetrySink(),
            defaults: telemetryDefaults,
            snapshot: { TelemetryConfigSnapshot(enabledProviders: [], enabledMetricIDs: [], pinnedMetricIDs: []) }
        )
        store.onRefreshOutcome = { [weak telemetry] kind, result, manual in
            telemetry?.record(providerID: kind.rawValue, result: result, manual: manual)
        }
        store.onRefreshBatchStart = { [weak telemetry] in
            telemetry?.beginBatch()
        }
        store.onRefreshBatchEnd = { [weak telemetry] in
            telemetry?.endBatch()
        }

        await store.refreshAll()

        XCTAssertEqual(snapshotDefaults.setObjectCount, 1, "multi-provider batch should persist snapshots in one write")
        XCTAssertEqual(Set(cache.load().keys), Set(ids))
        XCTAssertEqual(telemetryDefaults.setObjectCount, 1, "multi-provider batch should persist telemetry counters in one write")
        XCTAssertEqual(telemetry.providerCounters()["codex"]?.success, 3)

        let reloadedTelemetry = TelemetryRecorder(
            sink: RecordingTelemetrySink(),
            defaults: telemetryDefaults,
            snapshot: { TelemetryConfigSnapshot(enabledProviders: [], enabledMetricIDs: [], pinnedMetricIDs: []) }
        )
        XCTAssertEqual(reloadedTelemetry.providerCounters()["codex"]?.success, 3)
    }

    func testRefreshBatchSkipsSnapshotWriteWhenNoProviderRefreshes() async {
        let snapshotDefaults = isolatedCountingDefaults()
        let cache = ProviderSnapshotCache(userDefaults: snapshotDefaults, storageKey: "snapshots")
        let runtimes = ["alpha", "beta"].map { id in
            StubRuntime(
                provider: Provider(id: id, kind: .codex),
                descriptors: [],
                failure: RefreshFailure(message: "failed", kind: .refused)
            )
        }
        let store = WidgetDataStore.forTesting(runtimes, cache: cache, defaults: isolatedDefaults())

        await store.refreshAll()

        XCTAssertEqual(snapshotDefaults.setObjectCount, 0)
    }

    func testRefreshingSeveralAccountsStartsThemAllBeforeAnyFinishes() async {
        let providers = ["first", "second"].map { Provider(id: $0, kind: .codex) }
        let runtimes = providers.map {
            SuspendedProviderRuntime(provider: $0, snapshot: ProviderSnapshot(providerID: $0.id, displayName: $0.displayName, lines: []))
        }
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting(
            runtimes,
            defaults: defaults
        )

        let refreshTask = Task { await store.refresh(providerIDs: providers.map(\.id), force: true) }
        for _ in 0..<1_000 where runtimes.contains(where: { !$0.didStart }) { await Task.yield() }

        XCTAssertTrue(runtimes.allSatisfy(\.didStart), "both accounts are in flight before either completes")
        XCTAssertEqual(store.refreshingProviderIDs, ["first", "second"])

        for runtime in runtimes { runtime.complete() }
        let outcomes = await refreshTask.value
        XCTAssertEqual(outcomes, [.refreshed, .refreshed])
        XCTAssertTrue(store.refreshingProviderIDs.isEmpty)
    }

    func testResolvesProgressSnapshotIntoWidgetData() async {
        let provider = Provider(id: "test", kind: .codex)
        let descriptor = WidgetDescriptor(
            provider: provider,
            key: "session",
            metricLabel: "Session",
            sample: WidgetData(title: "Session", kind: .percent, used: 0, limit: 100, displayMode: .remaining)
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.progress(
                    label: "Session",
                    used: 42,
                    limit: 100,
                    format: .percent,
                    resetsAt: Date(timeIntervalSinceNow: 60 * 60),
                    periodDurationMs: 5 * 60 * 60 * 1000
                )]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)

        await store.refreshAll()
        let data = store.data(for: descriptor)

        XCTAssertEqual(data.used, 42)
        XCTAssertEqual(data.displayedValue, 58)
        XCTAssertEqual(data.valueText, "58%")
        guard case .bar(_, _, let value, let reset, _) = data.dashboardRow().mark else { return XCTFail("not a bar") }
        XCTAssertEqual(value, "58%")
        XCTAssertNotNil(reset, "a meter with a reset date shows its countdown")
    }

    func testBarFractionMatchesRoundedValue() {
        for (used, value, fraction) in [
            (0.3915, "0%", 0.0), (0.6, "1%", 0.01), (99.6, "100%", 1.0)
        ] {
            let data = WidgetData(
                title: "Total usage", kind: .percent,
                used: used, limit: 100
            )
            XCTAssertEqual(data.valueText, value)
            XCTAssertEqual(data.fraction, fraction, accuracy: 0.0001)
        }
    }

    func testCreditsRenderProviderReportedCountInvariantToMeterStyle() async {
        let provider = Provider(id: "codex", kind: .codex)
        let descriptor = WidgetDescriptor.values(
            key: "credits", provider: provider, title: "Extra Usage", metricLabel: "Credits"
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.values(label: "Credits", values: CodexUsageMapper.creditValues(remaining: 1000))]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        store.meterStyle = .remaining
        let remaining = store.data(for: descriptor)
        XCTAssertFalse(remaining.isBounded)
        XCTAssertEqual(remaining.unboundedDetail, "1K credits")
        XCTAssertEqual(remaining.menuBarValue, "1K credits")
        XCTAssertEqual(remaining.dashboardRow().mark, .value("1K credits"))

        store.meterStyle = .used
        let used = store.data(for: descriptor)
        XCTAssertEqual(used.unboundedDetail, remaining.unboundedDetail)
        XCTAssertEqual(used.dashboardRow(), remaining.dashboardRow())
    }

    func testRateLimitResetsTileShowsCountInTrayAndPopover() async {
        let provider = Provider(id: "codex", kind: .codex)
        let descriptor = WidgetDescriptor.values(
            key: "rateLimitResets",
            provider: provider,
            title: "Rate Limit Resets",
            metricLabel: "Rate Limit Resets",
            traySuffix: "resets"
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.values(label: "Rate Limit Resets",
                                values: [MetricValue(number: 1, kind: .count, label: "available")])]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        let data = store.data(for: descriptor)
        XCTAssertTrue(data.hasData)
        XCTAssertFalse(data.isBounded)
        XCTAssertEqual(data.unboundedDetail, "1 available")
        XCTAssertEqual(data.menuBarValue, "1 resets")
    }

    func testZeroRateLimitResetsStillFlagsResetPopoverForEmptyState() async {
        let provider = Provider(id: "codex", kind: .codex)
        let descriptor = WidgetDescriptor.values(
            key: "rateLimitResets",
            provider: provider,
            title: "Rate Limit Resets",
            metricLabel: "Rate Limit Resets",
            traySuffix: "resets",
            showsResetExpiries: true
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.values(label: "Rate Limit Resets",
                                values: [MetricValue(number: 0, kind: .count, label: "available")])]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        let data = store.data(for: descriptor)
        XCTAssertTrue(data.showsResetExpiries)
        XCTAssertTrue(data.hasData)
        XCTAssertTrue(data.expiriesAt.isEmpty)
        XCTAssertEqual(data.resetCreditCount, 0)
        XCTAssertEqual(data.unboundedDetail, "0 available")
    }

    func testBoundedDollarAndCountTrayValuesHonorMeterStyleWithoutPercentConversion() async {
        let provider = Provider(id: "example", kind: .cursor)
        let budget = WidgetDescriptor.boundedDollars(key: "budget", provider: provider, title: "Budget", limit: 100)
        let requests = WidgetDescriptor.boundedCount(
            key: "requests",
            provider: provider,
            title: "Requests",
            limit: 500,
            periodDurationMs: CursorUsageMapper.billingPeriodMs
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [budget, requests],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [
                    .progress(label: "Budget", used: 12.48, limit: 20, format: .dollars),
                    .progress(label: "Requests", used: 412, limit: 500, format: .count(suffix: "requests"))
                ]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        store.meterStyle = .used
        XCTAssertEqual(store.data(for: budget).menuBarValue, "$12")
        XCTAssertEqual(store.data(for: requests).menuBarValue, "412")

        store.meterStyle = .remaining
        XCTAssertEqual(store.data(for: budget).menuBarValue, "$8")
        XCTAssertEqual(store.data(for: requests).menuBarValue, "88")
    }

    func testCursorCreditsRenderAsUnboundedBalance() async {
        let provider = Provider(id: "cursor", kind: .cursor)
        let descriptor = WidgetDescriptor.dollarBalance(
            key: "credits",
            provider: provider,
            title: "Credits",
            valueWord: "left"
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.values(label: "Credits", values: [MetricValue(number: 7_909.64, kind: .dollars)])]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        store.meterStyle = .remaining
        let remaining = store.data(for: descriptor)
        XCTAssertFalse(remaining.isBounded)
        XCTAssertEqual(remaining.unboundedDetail, "$7.9K left")
        XCTAssertEqual(remaining.menuBarValue, "$7.9K")

        store.meterStyle = .used
        let used = store.data(for: descriptor)
        XCTAssertEqual(used.unboundedDetail, remaining.unboundedDetail)
        XCTAssertEqual(used.menuBarValue, remaining.menuBarValue)
    }

    func testUncappedExtraUsageRendersCompactAndUnbounded() async {
        let provider = Provider(id: "claude", kind: .claude)
        let descriptor = WidgetDescriptor.boundedDollars(
            key: "extra", provider: provider, title: "Extra Usage",
            metricLabel: "Extra usage spent", limit: 100, valueWord: "spent"
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.values(label: "Extra usage spent",
                                values: [MetricValue(number: 1234.56, kind: .dollars)])]
            )
        )
        let defaults = isolatedDefaults()
        let store = WidgetDataStore.forTesting([runtime], defaults: defaults)
        await store.refreshAll()

        let data = store.data(for: descriptor)
        XCTAssertTrue(data.hasData)
        XCTAssertFalse(data.isBounded)
        XCTAssertEqual(data.unboundedDetail, "$1.2K spent")
        XCTAssertEqual(data.menuBarValue, "$1.2K")
    }

    func testCreditValuesFloorAndClampBalance() {
        var data = WidgetData(title: "Extra Usage", kind: .dollars, used: 0, limit: nil)
        data.values = CodexUsageMapper.creditValues(remaining: 820.9)
        XCTAssertEqual(data.unboundedDetail, "820 credits")
        data.values = CodexUsageMapper.creditValues(remaining: -5)
        XCTAssertEqual(data.unboundedDetail, "0 credits")
    }

    func testUsesFreshCachedSnapshotInsteadOfRefreshingProvider() async {
        let provider = Provider(id: "test", kind: .codex)
        let descriptor = WidgetDescriptor(
            provider: provider,
            key: "session",
            metricLabel: "Session",
            sample: WidgetData(title: "Session", kind: .percent, used: 0, limit: 100, displayMode: .remaining)
        )
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        let cache = ProviderSnapshotCache(userDefaults: isolatedDefaults(), storageKey: "snapshots")
        cache.save([provider.id: ProviderSnapshot(
            providerID: provider.id,
            displayName: provider.displayName,
            lines: [.progress(label: "Session", used: 20, limit: 100, format: .percent)],
            refreshedAt: now.addingTimeInterval(-60)
        )])
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.progress(label: "Session", used: 80, limit: 100, format: .percent)],
                refreshedAt: now
            )
        )
        let store = WidgetDataStore.forTesting([runtime], cache: cache, defaults: isolatedDefaults(), now: { now })

        await store.refreshAll()

        XCTAssertEqual(runtime.refreshCount, 0)
        XCTAssertEqual(store.data(for: descriptor).valueText, "80%")
    }

    func testExpiredCacheRefreshesAndReplacesSnapshot() async {
        let provider = Provider(id: "test", kind: .codex)
        let descriptor = WidgetDescriptor(
            provider: provider,
            key: "session",
            metricLabel: "Session",
            sample: WidgetData(title: "Session", kind: .percent, used: 0, limit: 100, displayMode: .remaining)
        )
        let now = Date(timeIntervalSince1970: 1_800_000_000)
        let defaults = isolatedDefaults()
        let cache = ProviderSnapshotCache(userDefaults: defaults, storageKey: "snapshots")
        cache.save([provider.id: ProviderSnapshot(
            providerID: provider.id,
            displayName: provider.displayName,
            lines: [.progress(label: "Session", used: 20, limit: 100, format: .percent)],
            refreshedAt: now.addingTimeInterval(-601)
        )])
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            snapshot: ProviderSnapshot(
                providerID: provider.id,
                displayName: provider.displayName,
                lines: [.progress(label: "Session", used: 80, limit: 100, format: .percent)],
                refreshedAt: now
            )
        )
        let store = WidgetDataStore.forTesting([runtime], cache: cache, defaults: isolatedDefaults(), now: { now })

        await store.refreshAll()

        XCTAssertEqual(runtime.refreshCount, 1)
        XCTAssertEqual(store.data(for: descriptor).valueText, "20%")
    }


    func testRefreshHourlyReadsStartsProvidersConcurrentlyAndBatchesCacheSave() async {
        let suite = "\(type(of: self)).hourly.\(UUID().uuidString)"
        let countingDefaults = CountingUserDefaults(suiteName: suite)!
        countingDefaults.removePersistentDomain(forName: suite)
        addTeardownBlock { UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite) }

        let ids = ["first", "second", "third"]
        let runtimes = ids.map { id in
            let provider = Provider(id: id, kind: .claude)
            let initial = ProviderSnapshot(
                providerID: id,
                displayName: provider.displayName,
                lines: [.progress(label: "Session", used: 10, limit: 100, format: .percent)]
            )
            let updated = ProviderSnapshot(
                providerID: id,
                displayName: provider.displayName,
                plan: "Pro",
                lines: [.progress(label: "Session", used: 10, limit: 100, format: .percent)]
            )
            return SuspendedHourlyProviderRuntime(provider: provider, initialSnapshot: initial, hourlySnapshot: updated)
        }
        let cache = ProviderSnapshotCache(userDefaults: countingDefaults, storageKey: "snapshots")
        let store = WidgetDataStore.forTesting(runtimes, cache: cache, defaults: isolatedDefaults())
        await store.refreshAll()

        let writesBefore = countingDefaults.setObjectCount
        let hourlyTask = Task { await store.refreshHourlyReads() }
        for _ in 0..<1_000 where runtimes.contains(where: { !$0.didStartHourlyRead }) {
            await Task.yield()
        }

        XCTAssertTrue(runtimes.allSatisfy(\.didStartHourlyRead), "all eligible providers start hourly reads before any finishes")

        for runtime in runtimes { runtime.completeHourlyRead() }
        await hourlyTask.value

        XCTAssertEqual(countingDefaults.setObjectCount - writesBefore, 1, "hourly read pass persists all updates in one write")
        let persisted = cache.load()
        for id in ids {
            XCTAssertEqual(store.snapshots[id]?.plan, "Pro")
            XCTAssertEqual(persisted[id]?.plan, "Pro")
        }
    }

    func testRefreshHourlyReadsSkipsCacheSaveWhenNoProviderUpdates() async {
        let suite = "\(type(of: self)).hourlyNoop.\(UUID().uuidString)"
        let countingDefaults = CountingUserDefaults(suiteName: suite)!
        countingDefaults.removePersistentDomain(forName: suite)
        addTeardownBlock { UserDefaults(suiteName: suite)?.removePersistentDomain(forName: suite) }

        let runtimes = ["first", "second"].map { id in
            let provider = Provider(id: id, kind: .claude)
            let initial = ProviderSnapshot(providerID: id, displayName: provider.displayName, lines: [])
            return SuspendedHourlyProviderRuntime(provider: provider, initialSnapshot: initial, hourlySnapshot: nil)
        }
        let cache = ProviderSnapshotCache(userDefaults: countingDefaults, storageKey: "snapshots")
        let store = WidgetDataStore.forTesting(runtimes, cache: cache, defaults: isolatedDefaults())
        await store.refreshAll()

        let writesBefore = countingDefaults.setObjectCount
        let hourlyTask = Task { await store.refreshHourlyReads() }
        for _ in 0..<1_000 where runtimes.contains(where: { !$0.didStartHourlyRead }) {
            await Task.yield()
        }
        for runtime in runtimes { runtime.completeHourlyRead() }
        await hourlyTask.value

        XCTAssertEqual(countingDefaults.setObjectCount - writesBefore, 0)
    }

    private func makeRuntime(_ id: String) -> (Provider, StubRuntime) {
        let provider = Provider(id: id, kind: .codex)
        return (
            provider,
            StubRuntime(
                provider: provider,
                descriptors: [],
                snapshot: ProviderSnapshot(
                    providerID: provider.id,
                    displayName: provider.displayName,
                    lines: [.progress(label: "Session", used: 1, limit: 100, format: .percent)]
                )
            )
        )
    }
}

@MainActor
private final class SuspendedProviderRuntime: ProviderRuntime {
    let provider: Provider
    let widgetDescriptors: [WidgetDescriptor] = []
    private let snapshot: ProviderSnapshot
    private(set) var didStart = false
    private var continuation: CheckedContinuation<Result<ProviderSnapshot, RefreshFailure>, Never>?

    init(provider: Provider, snapshot: ProviderSnapshot) {
        self.provider = provider
        self.snapshot = snapshot
    }

    func refresh() async -> Result<ProviderSnapshot, RefreshFailure> {
        didStart = true
        return await withCheckedContinuation { continuation in
            self.continuation = continuation
        }
    }

    func complete() {
        continuation?.resume(returning: .success(snapshot))
        continuation = nil
    }
}

@MainActor
private final class SuspendedHourlyProviderRuntime: ProviderRuntime {
    let provider: Provider
    let widgetDescriptors: [WidgetDescriptor] = []
    private let initialSnapshot: ProviderSnapshot
    private let hourlySnapshot: ProviderSnapshot?
    private(set) var didStartHourlyRead = false
    private var hourlyContinuation: CheckedContinuation<ProviderSnapshot?, Never>?

    init(provider: Provider, initialSnapshot: ProviderSnapshot, hourlySnapshot: ProviderSnapshot?) {
        self.provider = provider
        self.initialSnapshot = initialSnapshot
        self.hourlySnapshot = hourlySnapshot
    }

    func refresh() async -> Result<ProviderSnapshot, RefreshFailure> {
        .success(initialSnapshot)
    }

    func refreshHourlyReads(of snapshot: ProviderSnapshot) async -> ProviderSnapshot? {
        didStartHourlyRead = true
        return await withCheckedContinuation { continuation in
            self.hourlyContinuation = continuation
        }
    }

    func completeHourlyRead() {
        hourlyContinuation?.resume(returning: hourlySnapshot)
        hourlyContinuation = nil
    }
}
