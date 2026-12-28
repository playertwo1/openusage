import AppKit
import SwiftUI

struct PopoverFooter: View {
    @Environment(AppContainer.self) private var container
    @Environment(PopoverState.self) private var popover
    @Environment(WidgetDataStore.self) private var dataStore
    @Environment(\.isPopoverVisible) private var isPopoverVisible
    let screen: PopoverScreen
    let horizontalPadding: CGFloat

    @ViewBuilder
    var body: some View {
        Group {
            if screen == .accounts {
                EmptyView()
            } else {
                HStack(alignment: .center, spacing: 8) {
                    footerIdentity
                    Spacer(minLength: 8)
                    if screen == .dashboard {
                        optionsMenu
                    }
                }
            }
        }
        .padding(.horizontal, horizontalPadding)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity)
        .barGlass()
        .overlay(alignment: .top) {
            if screen == .dashboard, popover.shareNotice.value {
                shareCopiedPill
                    .offset(y: -34)
            }
        }
        .animation(Motion.spring, value: popover.shareNotice.value)
        .animation(Motion.spring, value: popover.shareNotice.trigger)
    }

    /// The Options pull-down on one glass capsule. The system `.buttonStyle(.glass)` renders flat on a
    /// `Menu`, so `.menuStyle(.button)` + `.buttonStyle(.plain)` strip the menu chrome and
    /// `interactiveGlass` owns the surface. Accounts and Settings carry their key equivalents only as
    /// labels: while the menu is closed `PopoverKeyReader` handles (and consumes) them first when no
    /// interactive control has focus, so they can't double-fire. ⌘Q is unowned elsewhere, so it rides
    /// its menu item directly.
    private var optionsMenu: some View {
        Menu {
            Button {
                popover.toggle(.accounts)
            } label: {
                Label("Accounts", systemImage: "person.crop.circle")
            }
            .keyboardShortcut(.return, modifiers: [])

            Button {
                popover.toggle(.settings)
            } label: {
                Label("Settings", systemImage: "gearshape")
            }
            .keyboardShortcut(",")

            Divider()

            Link(destination: URL(string: "https://github.com/robinebers/openusage/issues/new/choose")!) {
                Label("Report an Issue…", systemImage: "ladybug")
            }

            Button {
                AboutPanel.present()
            } label: {
                Label("About OpenUsage", systemImage: "info.circle")
            }
            Button(role: .destructive) {
                NSApplication.shared.terminate(nil)
            } label: {
                Label("Quit OpenUsage", systemImage: "power")
            }
            .keyboardShortcut("q")
        } label: {
            HStack(spacing: 5) {
                Text("Options")
                    .font(.system(size: 13, weight: .semibold))
                Image(systemName: "chevron.down")
                    .font(.system(size: 11, weight: .semibold))
            }
            .padding(.leading, 14)
            .padding(.trailing, 12)
            .frame(height: 28)
            .contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.plain)
        .menuIndicator(.hidden)
        .fixedSize()
        .interactiveGlass(in: Capsule())
    }

    private var shareCopiedPill: some View {
        TransientPill(
            systemImage: "checkmark.circle.fill",
            text: "Copied to clipboard",
            tint: Theme.positive,
            trigger: popover.shareNotice.trigger
        )
    }

    private var footerIdentity: some View {
        VStack(alignment: .leading, spacing: 0) {
            Text("OpenUsage \(AppInfo.version)")
            if let notice = popover.pinNotice.value {
                Text(notice)
                    .foregroundStyle(Theme.notice)
                    .denyShake(trigger: popover.pinNotice.trigger, shakeOnAppear: true)
            } else {
                nextUpdateButton
            }
        }
        .font(.caption2)
        .foregroundStyle(.secondary)
        .animation(Motion.spring, value: popover.pinNotice.value)
    }

    private var nextRefreshAt: Date? {
        guard let interval = dataStore.effectiveRefreshInterval else { return nil }
        return dataStore.nextRefreshAt ?? dataStore.lastRefreshAt?.addingTimeInterval(interval)
    }

    private var nextUpdateButton: some View {
        Button {
            refreshNow()
        } label: {
            TimelineView(
                PopoverFooterTimelineSchedule(
                    isVisible: isPopoverVisible,
                    isUpdating: isUpdating,
                    nextRefreshAt: nextRefreshAt
                )
            ) { context in
                HStack(spacing: 5) {
                    Text(updateStatusText(now: context.date))
                        .monospacedDigit()
                        .contentTransition(.numericText())
                    if isUpdating {
                        MotionAwareProgressView(controlSize: .mini)
                    }
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .keyboardShortcut("r", modifiers: .command)
        .hoverTooltip("Refresh now (⌘R)")
        .disabled(isUpdating)
    }

    private var isUpdating: Bool {
        !dataStore.refreshingProviderIDs.isEmpty
    }

    private func refreshNow() {
        guard !isUpdating else { return }
        Task { await container.refreshNow() }
    }

    private func updateStatusText(now: Date) -> String {
        if isUpdating { return "Updating…" }
        guard let interval = dataStore.effectiveRefreshInterval else {
            return "Manual refresh"
        }
        let target = dataStore.nextRefreshAt ?? (dataStore.lastRefreshAt ?? now).addingTimeInterval(interval)
        let remaining = max(0, target.timeIntervalSince(now))
        let totalSeconds = Int(remaining.rounded(.up))
        let countdown: String
        if totalSeconds >= 60 {
            let minutes = Int((Double(totalSeconds) / 60).rounded(.up))
            countdown = "\(minutes)m"
        } else {
            countdown = "\(totalSeconds)s"
        }
        if dataStore.refreshMode == .adaptive {
            return "Adaptive · Next in \(countdown)"
        }
        return "Next update in \(countdown)"
    }
}
