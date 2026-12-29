import AppKit
import SwiftUI
import XCTest

@testable import OpenUsage

final class VisibilityGatedTimelineTests: XCTestCase {
    private let baseDate = Date(timeIntervalSince1970: 1_800_000_000)

    func testFooterScheduleProducesNoEntriesWhenHidden() {
        let schedule = PopoverFooterTimelineSchedule(
            isVisible: false,
            isUpdating: false,
            nextRefreshAt: baseDate.addingTimeInterval(RefreshSetting.defaultInterval)
        )

        let entries = Array(schedule.entries(from: baseDate, mode: .normal))
        XCTAssertTrue(entries.isEmpty)
    }

    func testFooterScheduleProducesNoEntriesWhenUpdating() {
        let schedule = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: true,
            nextRefreshAt: baseDate.addingTimeInterval(RefreshSetting.defaultInterval)
        )

        let entries = Array(schedule.entries(from: baseDate, mode: .normal))
        XCTAssertTrue(entries.isEmpty)
    }

    func testFooterScheduleYieldsOnlyStartDateWhenNextRefreshIsNilOrElapsed() {
        let nilTarget = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: false,
            nextRefreshAt: nil
        )
        XCTAssertEqual(Array(nilTarget.entries(from: baseDate, mode: .normal)), [baseDate])

        let elapsedTarget = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: false,
            nextRefreshAt: baseDate.addingTimeInterval(-5)
        )
        XCTAssertEqual(Array(elapsedTarget.entries(from: baseDate, mode: .normal)), [baseDate])
    }

    func testFooterScheduleTicksOnMinuteBoundariesThenEverySecondInFinalMinute() {
        let target = baseDate.addingTimeInterval(RefreshSetting.defaultInterval)
        let schedule = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: false,
            nextRefreshAt: target
        )

        let entries = Array(schedule.entries(from: baseDate, mode: .normal))

        // Start (300s left) + 4 minute boundaries (240s, 180s, 120s, 60s) + 60 second ticks (59s..0s).
        XCTAssertEqual(entries.count, 65)
        XCTAssertEqual(entries[0], baseDate)
        XCTAssertEqual(entries[1], baseDate.addingTimeInterval(60))
        XCTAssertEqual(entries[2], baseDate.addingTimeInterval(120))
        XCTAssertEqual(entries[3], baseDate.addingTimeInterval(180))
        XCTAssertEqual(entries[4], baseDate.addingTimeInterval(240))
        XCTAssertEqual(entries[5], baseDate.addingTimeInterval(241))
        XCTAssertEqual(entries[6], baseDate.addingTimeInterval(242))
        XCTAssertEqual(entries.last, target)

        for index in 1..<entries.count {
            XCTAssertGreaterThan(entries[index], entries[index - 1], "entries must be strictly ascending")
        }
    }

    func testFooterScheduleAlignsMidMinuteStartToNextMinuteBoundary() {
        let target = baseDate.addingTimeInterval(RefreshSetting.defaultInterval)
        let openedAt = baseDate.addingTimeInterval(15.4)  // 284.6s remaining ("5m")
        let schedule = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: false,
            nextRefreshAt: target
        )

        let entries = Array(schedule.entries(from: openedAt, mode: .normal))

        XCTAssertEqual(entries.count, 65)
        XCTAssertEqual(entries[0], openedAt)
        XCTAssertEqual(entries[1], target.addingTimeInterval(-240))  // transitions to "4m"
        XCTAssertEqual(entries[2], target.addingTimeInterval(-180))  // transitions to "3m"
        XCTAssertEqual(entries[3], target.addingTimeInterval(-120))  // transitions to "2m"
        XCTAssertEqual(entries[4], target.addingTimeInterval(-60))  // transitions to "1m"
        XCTAssertEqual(entries[5], target.addingTimeInterval(-59))  // transitions to "59s"
        XCTAssertEqual(entries.last, target)
    }

    func testFooterScheduleTicksEverySecondWithinFinalMinute() {
        let target = baseDate.addingTimeInterval(RefreshSetting.defaultInterval)
        let openedAt = target.addingTimeInterval(-59.4)  // totalSeconds = 60 ("1m")
        let schedule = PopoverFooterTimelineSchedule(
            isVisible: true,
            isUpdating: false,
            nextRefreshAt: target
        )

        let entries = Array(schedule.entries(from: openedAt, mode: .normal))

        // Immediate start + 60 ticks from 59s down to 0s.
        XCTAssertEqual(entries.count, 61)
        XCTAssertEqual(entries[0], openedAt)
        XCTAssertEqual(entries[1], target.addingTimeInterval(-59))
        XCTAssertEqual(entries[2], target.addingTimeInterval(-58))
        XCTAssertEqual(entries.last, target)
    }

    func testPeriodicScheduleProducesNoEntriesWhenHidden() {
        let schedule = VisibilityGatedPeriodicTimelineSchedule(isVisible: false, interval: 30)

        let entries = Array(schedule.entries(from: baseDate, mode: .normal).prefix(4))
        XCTAssertTrue(entries.isEmpty)
    }

    func testPeriodicScheduleResumesThirtySecondEntriesWhenVisible() {
        let schedule = VisibilityGatedPeriodicTimelineSchedule(isVisible: true, interval: 30)

        let entries = Array(schedule.entries(from: baseDate, mode: .normal).prefix(4))
        XCTAssertEqual(
            entries,
            [
                baseDate,
                baseDate.addingTimeInterval(30),
                baseDate.addingTimeInterval(60),
                baseDate.addingTimeInterval(90),
            ])
    }

    func testPeriodicScheduleProducesNoEntriesForNonPositiveInterval() {
        let schedule = VisibilityGatedPeriodicTimelineSchedule(isVisible: true, interval: 0)

        let entries = Array(schedule.entries(from: baseDate, mode: .normal).prefix(4))
        XCTAssertTrue(entries.isEmpty)
    }

    func testPopoverVisibilityEnvironmentDefaultsToTrue() {
        XCTAssertTrue(EnvironmentValues().isPopoverVisible)
    }

    @MainActor
    func testMotionAwareProgressViewFallbackPolicy() {
        XCTAssertTrue(
            MotionAwareProgressView.shouldShowStaticFallback(reduceAnimations: false, isPopoverVisible: false))
        XCTAssertTrue(MotionAwareProgressView.shouldShowStaticFallback(reduceAnimations: true, isPopoverVisible: true))
        XCTAssertTrue(MotionAwareProgressView.shouldShowStaticFallback(reduceAnimations: true, isPopoverVisible: false))
        XCTAssertFalse(
            MotionAwareProgressView.shouldShowStaticFallback(reduceAnimations: false, isPopoverVisible: true))
    }
}

@MainActor
final class MotionAwareProgressViewVisibilityTests: QuietWindowTestCase {
    func testHiddenPopoverDoesNotMountAnimatingProgressIndicator() async throws {
        let hiddenHost = show(
            MotionAwareProgressView(controlSize: .mini)
                .environment(\.reduceAnimations, false)
                .environment(\.isPopoverVisible, false),
            in: .borderless,
            size: CGSize(width: 24, height: 24)
        ).host
        try await Task.sleep(for: .milliseconds(100))
        hiddenHost.layoutSubtreeIfNeeded()
        XCTAssertEqual(progressIndicators(in: hiddenHost).count, 0)

        let visibleHost = show(
            MotionAwareProgressView(controlSize: .mini)
                .environment(\.reduceAnimations, false)
                .environment(\.isPopoverVisible, true),
            in: .borderless,
            size: CGSize(width: 24, height: 24)
        ).host
        try await Task.sleep(for: .milliseconds(100))
        visibleHost.layoutSubtreeIfNeeded()
        XCTAssertEqual(progressIndicators(in: visibleHost).count, 1)
    }

    private func progressIndicators(in view: NSView) -> [NSProgressIndicator] {
        var found: [NSProgressIndicator] = []
        if let indicator = view as? NSProgressIndicator {
            found.append(indicator)
        }
        for subview in view.subviews {
            found.append(contentsOf: progressIndicators(in: subview))
        }
        return found
    }
}
