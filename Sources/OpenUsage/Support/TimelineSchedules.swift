import Foundation
import SwiftUI

private struct IsPopoverVisibleKey: EnvironmentKey {
    static let defaultValue = true
}

extension EnvironmentValues {
    var isPopoverVisible: Bool {
        get { self[IsPopoverVisibleKey.self] }
        set { self[IsPopoverVisibleKey.self] = newValue }
    }
}

/// Periodic `TimelineSchedule` that pauses completely while the popover is hidden.
/// When `isVisible` flips to `true`, the first yielded entry is `startDate` so the view
/// renders fresh values on the opening frame before continuing on the periodic interval.
struct VisibilityGatedPeriodicTimelineSchedule: TimelineSchedule, Equatable, Sendable {
    let isVisible: Bool
    let interval: TimeInterval

    func entries(from startDate: Date, mode: TimelineScheduleMode) -> Entries {
        Entries(isVisible: isVisible, startDate: startDate, interval: interval)
    }

    struct Entries: Sequence, IteratorProtocol, Sendable {
        private let interval: TimeInterval
        private var nextDate: Date?

        init(isVisible: Bool, startDate: Date, interval: TimeInterval) {
            self.interval = interval
            self.nextDate = isVisible && interval > 0 ? startDate : nil
        }

        mutating func next() -> Date? {
            guard let current = nextDate else { return nil }
            nextDate = current.addingTimeInterval(interval)
            return current
        }
    }
}

/// Adaptive `TimelineSchedule` for `PopoverFooter`'s refresh countdown.
/// Yields no entries while the popover is hidden or a refresh is already running.
/// While visible and idle, yields `startDate` immediately, then ticks on minute boundaries
/// while more than 60 seconds remain (`5m` -> `4m` -> `3m` -> `2m` -> `1m`), and every
/// second during the final minute (`1m` -> `59s` -> ... -> `0s`).
struct PopoverFooterTimelineSchedule: TimelineSchedule, Equatable, Sendable {
    let isVisible: Bool
    let isUpdating: Bool
    let nextRefreshAt: Date?

    func entries(from startDate: Date, mode: TimelineScheduleMode) -> Entries {
        Entries(
            isVisible: isVisible,
            isUpdating: isUpdating,
            nextRefreshAt: nextRefreshAt,
            startDate: startDate
        )
    }

    struct Entries: Sequence, IteratorProtocol, Sendable {
        private let nextRefreshAt: Date?
        private var pendingStartDate: Date?
        private var nextRemainingSeconds: Int?
        private var lastYielded: Date?

        init(isVisible: Bool, isUpdating: Bool, nextRefreshAt: Date?, startDate: Date) {
            self.nextRefreshAt = nextRefreshAt
            guard isVisible, !isUpdating else {
                self.pendingStartDate = nil
                self.nextRemainingSeconds = nil
                return
            }
            self.pendingStartDate = startDate
            self.nextRemainingSeconds = Self.initialNextRemainingSeconds(
                from: startDate,
                nextRefreshAt: nextRefreshAt
            )
        }

        mutating func next() -> Date? {
            if let start = pendingStartDate {
                pendingStartDate = nil
                lastYielded = start
                return start
            }

            guard let targetDate = nextRefreshAt else { return nil }
            while let seconds = nextRemainingSeconds {
                let candidate = targetDate.addingTimeInterval(-Double(seconds))
                nextRemainingSeconds = Self.advanceRemainingSeconds(from: seconds)
                if let lastYielded, candidate <= lastYielded {
                    continue
                }
                lastYielded = candidate
                return candidate
            }
            return nil
        }

        private static func initialNextRemainingSeconds(from startDate: Date, nextRefreshAt: Date?) -> Int? {
            guard let targetDate = nextRefreshAt else { return nil }
            let remaining = targetDate.timeIntervalSince(startDate)
            guard remaining > 0 else { return nil }
            let totalSeconds = Int(remaining.rounded(.up))
            return advanceRemainingSeconds(from: totalSeconds)
        }

        private static func advanceRemainingSeconds(from totalSeconds: Int) -> Int? {
            if totalSeconds > 60 {
                let minutes = Int((Double(totalSeconds) / 60).rounded(.up))
                return (minutes - 1) * 60
            }
            if totalSeconds > 0 {
                return totalSeconds - 1
            }
            return nil
        }
    }
}
