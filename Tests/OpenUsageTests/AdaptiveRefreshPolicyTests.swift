import Foundation
import XCTest

@testable import OpenUsage

@MainActor
final class AdaptiveRefreshPolicyTests: XCTestCase {
    private let base = Date(timeIntervalSince1970: 1_800_000_000)

    func testTierBoundaries() {
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: nil, now: base, powerState: .normal),
            30 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base.addingTimeInterval(60),
                now: base,
                powerState: .normal
            ),
            2 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: base, now: base, powerState: .normal),
            2 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(10 * 60 - 1),
                powerState: .normal
            ),
            2 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(10 * 60),
                powerState: .normal
            ),
            5 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(30 * 60 - 1),
                powerState: .normal
            ),
            5 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(30 * 60),
                powerState: .normal
            ),
            15 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(2 * 60 * 60 - 1),
                powerState: .normal
            ),
            15 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(2 * 60 * 60),
                powerState: .normal
            ),
            30 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(
                lastInteractionAt: base,
                now: base.addingTimeInterval(6 * 60 * 60),
                powerState: .normal
            ),
            30 * 60
        )
    }

    func testPowerAndThermalConstraintsCapCadenceToThirtyMinutes() {
        let lowPower = AdaptiveRefreshPolicy.PowerState(isLowPowerModeEnabled: true, thermalState: .nominal)
        let seriousThermal = AdaptiveRefreshPolicy.PowerState(isLowPowerModeEnabled: false, thermalState: .serious)
        let criticalThermal = AdaptiveRefreshPolicy.PowerState(isLowPowerModeEnabled: false, thermalState: .critical)
        let fairThermal = AdaptiveRefreshPolicy.PowerState(isLowPowerModeEnabled: false, thermalState: .fair)

        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: base, now: base, powerState: lowPower),
            30 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: base, now: base, powerState: seriousThermal),
            30 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: base, now: base, powerState: criticalThermal),
            30 * 60
        )
        XCTAssertEqual(
            AdaptiveRefreshPolicy.interval(lastInteractionAt: base, now: base, powerState: fairThermal),
            2 * 60
        )
    }

    func testFreshInstallDefaultsToAdaptiveAndPersistsSelection() {
        let defaults = isolatedDefaults()
        let runtime = makeRuntime(used: 20)
        let store = WidgetDataStore.forTesting(
            [runtime],
            defaults: defaults,
            now: { self.base },
            refreshMode: nil
        )
        XCTAssertEqual(store.refreshMode, .adaptive)
        XCTAssertEqual(store.effectiveRefreshInterval, 30 * 60)

        store.refreshMode = .fifteenMinutes
        let reloaded = WidgetDataStore.forTesting(
            [runtime],
            defaults: defaults,
            now: { self.base },
            refreshMode: nil
        )
        XCTAssertEqual(reloaded.refreshMode, .fifteenMinutes)
        XCTAssertEqual(reloaded.effectiveRefreshInterval, 15 * 60)
    }

    func testManualModeDisablesEffectiveInterval() {
        XCTAssertNil(
            RefreshSetting.effectiveInterval(
                mode: .manual,
                lastInteractionAt: base,
                now: base,
                powerState: .normal
            )
        )
    }

    func testInteractionAcceleratesCadenceAndStaleOnOpenDetectsTwoMinuteAge() async {
        var now = base
        let defaults = isolatedDefaults()
        let runtime = makeRuntime(used: 50, refreshedAt: { now })
        let store = WidgetDataStore.forTesting(
            [runtime],
            defaults: defaults,
            now: { now },
            refreshMode: .adaptive
        )

        await store.refreshAll()
        XCTAssertEqual(runtime.refreshCount, 1)
        XCTAssertEqual(store.effectiveRefreshInterval, 30 * 60)

        // Advance 3 minutes with no interaction: cache is still fresh under 30m idle cadence,
        // and stale-on-open detects the snapshot is older than the active 2m cadence.
        now = now.addingTimeInterval(3 * 60)
        XCTAssertTrue(store.hasStaleProviderForActiveOpen())

        // Recording interaction accelerates cadence to 2m and invalidates the 3m-old cache hit.
        store.recordUserInteraction()
        XCTAssertEqual(store.effectiveRefreshInterval, 2 * 60)

        await store.refreshAll()
        XCTAssertEqual(runtime.refreshCount, 2)
        XCTAssertFalse(store.hasStaleProviderForActiveOpen())
    }

    func testIdleAdaptiveSnapshotIsNotFalselyFlaggedStale() {
        var now = base
        let defaults = isolatedDefaults()
        let cache = ProviderSnapshotCache(userDefaults: defaults, storageKey: "snapshots")
        cache.save([
            "test": ProviderSnapshot(
                providerID: "test",
                displayName: "Test",
                lines: [.progress(label: "Session", used: 20, limit: 100, format: .percent)],
                refreshedAt: now.addingTimeInterval(-25 * 60)
            )
        ])

        let runtime = makeRuntime(used: 20, refreshedAt: { now })
        let store = WidgetDataStore.forTesting(
            [runtime],
            cache: cache,
            defaults: defaults,
            now: { now },
            refreshMode: .adaptive
        )

        // With no recent interaction, effective cadence is 30m, so staleness threshold is 60m.
        XCTAssertEqual(store.activeStalenessThreshold, 60 * 60)
        XCTAssertNil(store.stalenessHint(for: "test"))

        // Once 61 minutes elapse without a refresh, it becomes stale.
        now = base.addingTimeInterval(36 * 60)
        XCTAssertNotNil(store.stalenessHint(for: "test"))
    }

    func testRateLimitBackoffTakesPrecedenceOverAdaptiveAcceleration() async {
        var now = base
        let defaults = isolatedDefaults()
        let provider = Provider(id: "test", kind: .codex)
        let descriptor = WidgetDescriptor(
            provider: provider,
            key: "session",
            metricLabel: "Session",
            sample: WidgetData(title: "Session", kind: .percent, used: 10, limit: 100)
        )
        let runtime = StubRuntime(
            provider: provider,
            descriptors: [descriptor],
            failure: RefreshFailure(message: "rate limited", kind: .rateLimited(retryAfter: 600))
        )
        let store = WidgetDataStore.forTesting(
            [runtime],
            defaults: defaults,
            now: { now },
            refreshMode: .adaptive
        )

        await store.refreshAll()
        XCTAssertEqual(runtime.refreshCount, 1)

        // Open panel 3 minutes later: adaptive mode accelerates to 2m, but 429 Retry-After still holds.
        now = now.addingTimeInterval(3 * 60)
        store.recordUserInteraction()
        XCTAssertFalse(store.hasStaleProviderForActiveOpen())

        await store.refreshAll()
        XCTAssertEqual(runtime.refreshCount, 1, "active Retry-After must not be bypassed by adaptive acceleration")
    }

    func testLimitsEnvelopeUsesProvidedRefreshInterval() throws {
        let fetchedAt = base.addingTimeInterval(-20 * 60)
        let snapshot = ProviderSnapshot(
            providerID: "codex",
            displayName: "Work",
            lines: [.progress(label: "Session", used: 30, limit: 100, format: .percent)],
            refreshedAt: fetchedAt
        )

        let data = LimitsEnvelope.encode(
            LimitsEnvelope.Input(
                providerIDs: ["codex"],
                snapshots: ["codex": snapshot],
                generatedAt: base,
                refreshInterval: 30 * 60
            ))
        let root = try XCTUnwrap(JSONSerialization.jsonObject(with: data) as? [String: Any])
        let providers = try XCTUnwrap(root["providers"] as? [String: Any])
        let providerJSON = try XCTUnwrap(providers["codex"] as? [String: Any])
        XCTAssertEqual(providerJSON["stale"] as? Bool, false)
        XCTAssertEqual(
            providerJSON["expiresAt"] as? String,
            OpenUsageISO8601.string(from: fetchedAt.addingTimeInterval(30 * 60))
        )
    }

    func testCacheHitPassPreservesCachedSnapshotAgeInsteadOfPostponingRefresh() async {
        var now = base
        let defaults = isolatedDefaults()
        let cachedAt = base.addingTimeInterval(-90)
        let cache = ProviderSnapshotCache(userDefaults: defaults, storageKey: "snapshots")
        cache.save([
            "test": ProviderSnapshot(
                providerID: "test",
                displayName: "Test",
                lines: [.progress(label: "Session", used: 20, limit: 100, format: .percent)],
                refreshedAt: cachedAt
            )
        ])

        let runtime = makeRuntime(used: 20, refreshedAt: { now })
        let store = WidgetDataStore.forTesting(
            [runtime],
            cache: cache,
            defaults: defaults,
            now: { now },
            refreshMode: .adaptive
        )

        await store.refreshAll()
        XCTAssertEqual(runtime.refreshCount, 0, "fresh cache should not trigger network refresh")
        XCTAssertEqual(store.lastRefreshAt, cachedAt, "pure cache-hit pass must preserve cached snapshot age")
        XCTAssertEqual(store.nextRefreshAnchorDate(for: 30 * 60), cachedAt)
    }

    func testRecordUserInteractionFiresScheduleChangeOnlyWhenEffectiveIntervalChanges() {
        var now = base
        let defaults = isolatedDefaults()
        let runtime = makeRuntime(used: 20, refreshedAt: { now })
        let store = WidgetDataStore.forTesting(
            [runtime],
            defaults: defaults,
            now: { now },
            refreshMode: .adaptive
        )
        var scheduleChanges = 0
        store.onRefreshScheduleChange = { scheduleChanges += 1 }

        // Idle (30m) -> Active (2m): interval changes, callback fires once.
        XCTAssertTrue(store.recordUserInteraction())
        XCTAssertEqual(scheduleChanges, 1)

        // Already Active (2m): interval unchanged, callback does not fire again.
        now = now.addingTimeInterval(30)
        XCTAssertFalse(store.recordUserInteraction())
        XCTAssertEqual(scheduleChanges, 1)
    }

    private func makeRuntime(
        used: Double,
        refreshedAt: @escaping @MainActor () -> Date = { Date(timeIntervalSince1970: 1_800_000_000) }
    ) -> StubRuntime {
        let provider = Provider(id: "test", kind: .codex)
        let descriptor = WidgetDescriptor(
            provider: provider,
            key: "session",
            metricLabel: "Session",
            sample: WidgetData(title: "Session", kind: .percent, used: used, limit: 100)
        )
        return StubRuntime(
            provider: provider,
            descriptors: [descriptor]
        ) { _ in
            .success(
                ProviderSnapshot(
                    providerID: "test",
                    displayName: "Test",
                    lines: [.progress(label: "Session", used: used, limit: 100, format: .percent)],
                    refreshedAt: refreshedAt()
                ))
        }
    }
}
