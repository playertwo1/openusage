import SwiftUI

struct DashboardLiveRow: View {
    let line: DashboardLine
    var resetClaim: ResetClaimService?
    var onToggleMeterStyle: (() -> Void)?
    var onToggleResetDisplay: (() -> Void)?

    @Environment(\.reduceAnimations) private var reduceAnimations
    @Environment(\.isPopoverVisible) private var isPopoverVisible
    @State private var hover = HoverPopoverState()
    @FocusState private var isResetsTriggerFocused: Bool

    var body: some View {
        Group {
            if line.data.resetsAt != nil || !line.data.expiriesAt.isEmpty {
                TimelineView(VisibilityGatedPeriodicTimelineSchedule(isVisible: isPopoverVisible, interval: 30)) {
                    context in
                    row(now: context.date)
                }
            } else {
                row(now: Date())
            }
        }
        .onDisappear { hover.dismiss() }
    }

    private func row(now: Date) -> some View {
        let model = line.data.dashboardRow(now: now)
        return DashboardMetricRow(
            model: model,
            onToggleMeterStyle: line.data.hasMeterStyleToggle ? onToggleMeterStyle : nil,
            onToggleResetDisplay: onToggleResetDisplay,
            paceTooltip: line.data.paceTooltip(now: now),
            valueTooltip: line.data.meterStyleTooltip,
            resetTooltip: line.data.resetTooltip(now: now),
            figure: line.data.showsResetExpiries ? { AnyView(resetsTrigger($0, model: model)) } : { $0 }
        )
    }

    nonisolated static func resetsAccessibilityLabel(for model: DashboardRowModel) -> String {
        if case .value(let text, _) = model.mark {
            return "\(model.label), \(text)"
        }
        return model.label
    }

    nonisolated static func resetsAccessibilityValue(for model: DashboardRowModel) -> String {
        if case .value(_, let severity) = model.mark {
            return DashboardMetricRow.expiryAccessibilityValue(severity) ?? ""
        }
        return ""
    }

    private func resetsTrigger(_ figure: AnyView, model: DashboardRowModel) -> some View {
        let lit = hover.overInline || hover.isPresented || isResetsTriggerFocused
        return Button {
            if hover.isPresented && hover.isPresentationPinned {
                hover.dismiss()
            } else {
                hover.presentPinned()
            }
        } label: {
            figure
                .background {
                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                        .fill(.quaternary)
                        .padding(.horizontal, -6)
                        .padding(.vertical, -2)
                        .opacity(lit ? 1 : 0)
                }
                .animation(reduceAnimations ? nil : .easeOut(duration: 0.12), value: lit)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .focused($isResetsTriggerFocused)
        .accessibilityLabel(Self.resetsAccessibilityLabel(for: model))
        .accessibilityValue(Self.resetsAccessibilityValue(for: model))
        .accessibilityHint("Opens rate limit reset details")
        .onContinuousHover { phase in
            if case .active = phase { hover.inlineHover(true) } else { hover.inlineHover(false) }
        }
        .motionAwareHoverPopover(
            isPresented: Binding(
                get: { hover.isPresented },
                // A click-outside dismiss removes the detail view without an `.ended` hover event,
                // so a plain assignment would strand the hover bookkeeping and block future hides.
                set: { if !$0 { hover.dismiss() } }
            ),
            reduceAnimations: reduceAnimations
        ) {
            RateLimitResetsDetail(
                count: line.data.resetCreditCount,
                expiries: line.data.expiriesAt,
                onHoverChange: { inside in hover.detailHover(inside) },
                onPinChange: { pinned in hover.setPinned(pinned) },
                claim: resetClaim.flatMap { service in
                    service.isClaimable
                        ? { expiry, redeemRequestID in
                            await service.claim(creditExpiringAt: expiry, redeemRequestID: redeemRequestID)
                        } : nil
                },
                confirmDetail: resetClaim?.confirmDetail
            )
        }
    }
}
