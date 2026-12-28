import Foundation

enum RefreshMode: String, Hashable, Sendable, CaseIterable {
    case adaptive
    case manual
    case oneMinute = "1m"
    case twoMinutes = "2m"
    case fiveMinutes = "5m"
    case fifteenMinutes = "15m"
    case thirtyMinutes = "30m"

    var label: String {
        switch self {
        case .adaptive: "Adaptive"
        case .manual: "Manual"
        case .oneMinute: "1 min"
        case .twoMinutes: "2 min"
        case .fiveMinutes: "5 min"
        case .fifteenMinutes: "15 min"
        case .thirtyMinutes: "30 min"
        }
    }

    var fixedInterval: TimeInterval? {
        switch self {
        case .adaptive, .manual: nil
        case .oneMinute: 60
        case .twoMinutes: 2 * 60
        case .fiveMinutes: 5 * 60
        case .fifteenMinutes: 15 * 60
        case .thirtyMinutes: 30 * 60
        }
    }
}

enum RefreshSetting {
    static let modeKey = "refreshMode"
    static let lastInteractionKey = "refreshLastInteractionAt"
    static let defaultMode = RefreshMode.adaptive
    static let defaultInterval: TimeInterval = 5 * 60

    static let interval: TimeInterval = defaultInterval

    static let failureBackoffBase = defaultInterval
    static let failureBackoffCap: TimeInterval = 60 * 60

    static let secondaryReadInterval: TimeInterval = 60 * 60
    static let forcedResetGrantsMinimumAge: TimeInterval = 15 * 60

    static func loadMode(from defaults: UserDefaults) -> RefreshMode {
        defaults.enumValue(forKey: modeKey, default: defaultMode)
    }

    static func loadLastInteractionAt(from defaults: UserDefaults) -> Date? {
        guard defaults.object(forKey: lastInteractionKey) != nil else { return nil }
        return Date(timeIntervalSince1970: defaults.double(forKey: lastInteractionKey))
    }

    static func saveLastInteractionAt(_ date: Date?, to defaults: UserDefaults) {
        if let date {
            defaults.set(date.timeIntervalSince1970, forKey: lastInteractionKey)
        } else {
            defaults.removeObject(forKey: lastInteractionKey)
        }
    }

    static func effectiveInterval(
        mode: RefreshMode,
        lastInteractionAt: Date?,
        now: Date,
        powerState: AdaptiveRefreshPolicy.PowerState = .current
    ) -> TimeInterval? {
        switch mode {
        case .manual:
            return nil
        case .adaptive:
            return AdaptiveRefreshPolicy.interval(
                lastInteractionAt: lastInteractionAt,
                now: now,
                powerState: powerState
            )
        default:
            return mode.fixedInterval
        }
    }

    static func effectiveInterval(
        from defaults: UserDefaults,
        now: Date,
        powerState: AdaptiveRefreshPolicy.PowerState = .current
    ) -> TimeInterval? {
        effectiveInterval(
            mode: loadMode(from: defaults),
            lastInteractionAt: loadLastInteractionAt(from: defaults),
            now: now,
            powerState: powerState
        )
    }
}
