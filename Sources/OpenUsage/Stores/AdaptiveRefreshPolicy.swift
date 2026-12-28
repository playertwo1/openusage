import Foundation

/// Pure, deterministic interaction- and power-adaptive refresh policy mirroring CodexBar's
/// 2m / 5m / 15m / 30m tier model.
enum AdaptiveRefreshPolicy {
    static let activeInterval: TimeInterval = 2 * 60
    static let recentInterval: TimeInterval = 5 * 60
    static let idleInterval: TimeInterval = 15 * 60
    static let maxInterval: TimeInterval = 30 * 60

    static let activeWindow: TimeInterval = 10 * 60
    static let recentWindow: TimeInterval = 30 * 60
    static let idleWindow: TimeInterval = 2 * 60 * 60

    struct PowerState: Equatable, Sendable {
        var isLowPowerModeEnabled: Bool
        var thermalState: ProcessInfo.ThermalState

        static let normal = PowerState(isLowPowerModeEnabled: false, thermalState: .nominal)

        static var current: PowerState {
            let info = ProcessInfo.processInfo
            return PowerState(
                isLowPowerModeEnabled: info.isLowPowerModeEnabled,
                thermalState: info.thermalState
            )
        }

        var isConstrained: Bool {
            isLowPowerModeEnabled || thermalState == .serious || thermalState == .critical
        }
    }

    static func interval(
        lastInteractionAt: Date?,
        now: Date,
        powerState: PowerState = .current
    ) -> TimeInterval {
        if powerState.isConstrained {
            return maxInterval
        }
        guard let lastInteractionAt else {
            return maxInterval
        }
        let age = now.timeIntervalSince(lastInteractionAt)
        if age < activeWindow {
            return activeInterval
        }
        if age < recentWindow {
            return recentInterval
        }
        if age < idleWindow {
            return idleInterval
        }
        return maxInterval
    }
}
