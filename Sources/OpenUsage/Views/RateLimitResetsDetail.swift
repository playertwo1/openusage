import SwiftUI

/// When a `claim` closure is supplied, each node also becomes claimable: hovering a node reveals a
/// "Use" affordance, clicking it expands that node in place into an inline confirm, and confirming runs
/// the claim and shows the outcome. `claim` is `nil` for any non-claimable row, which renders exactly
/// the read-only timeline. Each credit's claim carries an idempotency key (a UUID minted the first time
/// that credit enters confirm and reused for any retry), so a retried claim can never double-spend — the
/// server answers `already_redeemed` / `already_used`, which counts as success.
struct RateLimitResetsDetail: View {
    let count: Int
    let expiries: [Date]
    var onHoverChange: (Bool) -> Void
    var onPinChange: ((Bool) -> Void)?
    var claim: ((_ expiry: Date, _ redeemRequestID: String) async -> ResetClaimOutcome)?
    var confirmDetail: String?

    enum FocusTarget: Hashable, Sendable {
        case row(Entry.Key)
        case useButton(Entry.Key)
        case confirmReset(Entry.Key)
        case confirmCancel(Entry.Key)
    }

    @Environment(\.reduceAnimations) private var reduceAnimations
    @FocusState private var focused: FocusTarget?
    @State private var claimedCounts: [Date: Int] = [:]
    @State private var expiriesVersion = 0
    @State private var confirming: Entry.Key?
    @State private var claiming: Entry.Key?
    @State private var hovered: Entry.Key?
    @State private var redeemRequestIDs: [Date: String] = [:]
    @State private var banner: Banner?
    @State private var nothingToReset = false

    private static let width: CGFloat = 250

    nonisolated static func isUseButtonRevealed(
        for key: Entry.Key,
        hovered: Entry.Key?,
        focused: FocusTarget?
    ) -> Bool {
        hovered == key || focused == .row(key) || focused == .useButton(key)
    }

    private func isRowRevealed(_ entry: Entry) -> Bool {
        Self.isUseButtonRevealed(for: entry.key, hovered: hovered, focused: focused)
    }

    private var claimInProgress: Bool { confirming != nil || claiming != nil }

    private var content: Content {
        Self.content(
            count: count - claimedCounts.values.reduce(0, +),
            expiries: Self.visibleExpiries(expiries, claimed: claimedCounts)
        )
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let banner {
                bannerView(banner)
                    .transition(.scale(scale: 0.95, anchor: .top).combined(with: .opacity))
            }
            if let claiming, !content.entries.contains(where: { $0.key == claiming }) {
                claimingRow().transition(.opacity)
                if case .timeline(let entries) = content {
                    timeline(entries)
                }
            } else {
                switch content {
                case .timeline(let entries): timeline(entries)
                case .unknownExpiries(let count): unknownExpiriesState(count)
                case .empty: emptyState
                }
            }
        }
        .padding(14)
        .frame(width: Self.width)
        // Report the ideal (content-hugging) height as the fixed size, so collapsing the confirm card
        // back to a one-line node shrinks the popover again — without this, NSPopover keeps the largest
        // height it has ever measured (it grows on Use but never scales back on Cancel).
        .fixedSize(horizontal: false, vertical: true)
        .onContinuousHover { phase in
            switch phase {
            case .active: onHoverChange(true)
            case .ended: onHoverChange(false)
            }
        }
        .onChange(of: expiries) { _, newValue in
            expiriesVersion += 1
            claimedCounts = [:]
            if let confirming, !Self.entries(from: newValue).contains(where: { $0.key == confirming }) {
                cancelConfirm(restoreFocus: false)
            }
        }
    }

    private var emptyState: some View {
        VStack(spacing: 8) {
            Image(systemName: "clock.badge.xmark")
                .font(.system(size: 20))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text("You have no rate limit resets")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 8)
    }

    private func unknownExpiriesState(_ count: Int) -> some View {
        VStack(spacing: 8) {
            Image(systemName: "clock.badge.questionmark")
                .font(.system(size: 20))
                .foregroundStyle(.secondary)
                .accessibilityHidden(true)
            Text("\(count) available")
                .font(.callout)
                .foregroundStyle(.primary)
            Text("Expiry times unavailable")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
        }
        .frame(maxWidth: .infinity)
        .padding(.vertical, 8)
    }

    private func timeline(_ entries: [Entry]) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            ForEach(entries, id: \.key) { entry in
                let isFirst = entry.id == 0
                let isLast = entry.id == entries.count - 1
                HStack(alignment: .top, spacing: 10) {
                    rail(for: entry, isFirst: isFirst, isLast: isLast, dotCenterY: dotCenterY(for: entry))
                    node(entry)
                        .frame(maxWidth: .infinity, alignment: .leading)
                }
            }
        }
    }

    private func dotCenterY(for entry: Entry) -> CGFloat {
        confirming == entry.key ? confirmCardPadding + 9 : nodeHeight / 2
    }

    /// The connector rail: a hairline in two segments — a fixed-height top segment (row top → dot
    /// center) and a stretchy bottom segment (dot center → row bottom) — so it runs unbroken through the
    /// dot and, on a tall confirm node, all the way down to the next node. The first node hides its top
    /// segment and the last its bottom (nothing to connect to beyond the ends). Segments, not a
    /// GeometryReader path: `maxHeight: .infinity` rectangles reliably stretch to the row's full height
    /// inside the HStack, where a GeometryReader collapses to its 10pt default and cuts the line short.
    private func rail(for entry: Entry, isFirst: Bool, isLast: Bool, dotCenterY: CGFloat) -> some View {
        ZStack(alignment: .top) {
            VStack(spacing: 0) {
                Rectangle().fill(.quaternary).frame(width: 1.5).frame(height: dotCenterY)
                    .opacity(isFirst ? 0 : 1)
                Rectangle().fill(.quaternary).frame(width: 1.5).frame(maxHeight: .infinity)
                    .opacity(isLast ? 0 : 1)
            }
            numberedDot(entry).padding(.top, dotCenterY - 9)
        }
        .frame(width: 18)
        .accessibilityHidden(true)
    }

    private func numberedDot(_ entry: Entry) -> some View {
        ZStack {
            Circle().fill(Theme.severityColor(entry.severity)).frame(width: 18, height: 18)
            Text("\(entry.number)")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(.white)
        }
    }

    @ViewBuilder
    private func node(_ entry: Entry) -> some View {
        if confirming == entry.key {
            confirmRow(entry)
                .transition(.scale(scale: 0.95, anchor: .top).combined(with: .opacity))
        } else if claiming == entry.key {
            claimingRow()
                .transition(.opacity)
        } else {
            row(entry)
                .opacity(claimInProgress ? 0.45 : 1)
                .allowsHitTesting(!claimInProgress)
                .transition(.opacity)
        }
    }

    private let nodeHeight: CGFloat = 30
    private let confirmCardPadding: CGFloat = 10

    @ViewBuilder
    private func row(_ entry: Entry) -> some View {
        let canClaim = claim != nil && !claimInProgress
        HStack(spacing: 8) {
            Text(entry.time)
                .font(.callout)
                .foregroundStyle(.primary)
                .lineLimit(1)
            Spacer(minLength: 8)
            trailing(entry)
        }
        .frame(height: nodeHeight)
        .contentShape(Rectangle())
        .focusable(canClaim)
        .focused($focused, equals: .row(entry.key))
        .onKeyPress(keys: [.return, .space], phases: .down) { _ in
            guard focused == .row(entry.key), canClaim, !nothingToReset else { return .ignored }
            beginConfirm(entry)
            return .handled
        }
        .onHover { inside in
            if inside { hovered = entry.key } else if hovered == entry.key { hovered = nil }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(entry.accessibilityLabel)
        .accessibilityHint(claim != nil && nothingToReset ? "Nothing to reset right now" : "")
        .accessibilityActions {
            if canClaim, !nothingToReset {
                Button("Use reset") { beginConfirm(entry) }
            }
        }
    }

    @ViewBuilder
    private func trailing(_ entry: Entry) -> some View {
        let revealed = isRowRevealed(entry)
        Group {
            if claim != nil, revealed, !claimInProgress {
                Button("Use") { beginConfirm(entry) }
                    .controlSize(.small)
                    .disabled(nothingToReset)
                    .focused($focused, equals: .useButton(entry.key))
                    .accessibilityLabel("Use reset \(entry.number)")
                    .accessibilityHint(nothingToReset ? "Nothing to reset right now" : "")
                    .hoverTooltip(nothingToReset ? "Nothing to reset right now" : nil, accessibilityHint: false)
                    .transition(.opacity)
            } else if let countdown = entry.countdown {
                Text(countdown)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .monospacedDigit()
                    .fixedSize(horizontal: true, vertical: false)
                    .transition(.opacity)
            }
        }
        .animation(reduceAnimations ? nil : .easeOut(duration: 0.12), value: revealed)
    }

    private func confirmRow(_ entry: Entry) -> some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Use this reset?")
                .font(.callout.weight(.medium))
                .foregroundStyle(.primary)
            Text(confirmDetail ?? "Immediately reset your usage limits. This can't be undone.")
                .font(.system(size: 11))
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 8) {
                Button {
                    runClaim(entry)
                } label: {
                    Text("Reset").frame(maxWidth: .infinity)
                }
                .buttonStyle(.borderedProminent)
                .controlSize(.small)
                .focused($focused, equals: .confirmReset(entry.key))
                Button {
                    cancelConfirm()
                } label: {
                    Text("Cancel").frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .focused($focused, equals: .confirmCancel(entry.key))
            }
        }
        .padding(confirmCardPadding)
        .background {
            RoundedRectangle(cornerRadius: 8, style: .continuous).fill(.quaternary.opacity(0.5))
        }
        .padding(.vertical, 4)
        .onAppear {
            focused = .confirmReset(entry.key)
        }
    }

    private func claimingRow() -> some View {
        HStack(spacing: 8) {
            Text("Resetting your usage…")
                .font(.callout)
                .foregroundStyle(.secondary)
            Spacer(minLength: 8)
            MotionAwareProgressView(controlSize: .small)
        }
        .frame(height: nodeHeight)
    }

    private func bannerView(_ banner: Banner) -> some View {
        HStack(spacing: 8) {
            Image(systemName: banner.icon)
                .font(.system(size: 14))
                .foregroundStyle(banner.tint)
                .accessibilityHidden(true)
            Text(banner.text)
                .font(.callout.weight(.medium))
                .foregroundStyle(banner.tint)
                .fixedSize(horizontal: false, vertical: true)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(9)
        .background {
            RoundedRectangle(cornerRadius: 8, style: .continuous).fill(banner.tint.opacity(0.12))
        }
    }

    private static let flowAnimation: Animation = .snappy(duration: 0.25)

    private func beginConfirm(_ entry: Entry) {
        if redeemRequestIDs[entry.date] == nil {
            redeemRequestIDs[entry.date] = UUID().uuidString
        }
        withAnimation(reduceAnimations ? nil : Self.flowAnimation) {
            banner = nil
            hovered = nil
            confirming = entry.key
        }
        onPinChange?(true)
    }

    private func cancelConfirm(restoreFocus: Bool = true) {
        let previousKey = confirming
        withAnimation(reduceAnimations ? nil : Self.flowAnimation) {
            confirming = nil
        }
        onPinChange?(false)
        if restoreFocus, let previousKey {
            Task { @MainActor in
                focused = .row(previousKey)
            }
        }
    }

    private func runClaim(_ entry: Entry) {
        guard let claim else { return }
        let redeemRequestID = redeemRequestIDs[entry.date] ?? UUID().uuidString
        withAnimation(reduceAnimations ? nil : Self.flowAnimation) {
            confirming = nil
            claiming = entry.key
        }
        let versionAtClaim = expiriesVersion
        Task {
            let outcome = await claim(entry.date, redeemRequestID)
            withAnimation(reduceAnimations ? nil : Self.flowAnimation) {
                claiming = nil
                apply(outcome, for: entry.date, refreshed: expiriesVersion != versionAtClaim)
            }
            onPinChange?(false)
        }
    }

    private func apply(_ outcome: ResetClaimOutcome, for date: Date, refreshed: Bool) {
        switch outcome {
        case .success:
            if !refreshed { claimedCounts[date, default: 0] += 1 }
            nothingToReset = true
        case .nothingToReset:
            nothingToReset = true
        case .noCredit:
            if !refreshed { claimedCounts[date, default: 0] += 1 }
        case .unconfirmed, .unavailableNow, .failed:
            break
        }
        banner = Self.banner(for: outcome)
    }

    static func banner(for outcome: ResetClaimOutcome, now: Date = Date()) -> Banner {
        let text = outcome.message(now: now)
        switch outcome {
        case .success:
            return Banner(text: text, icon: "checkmark.circle.fill", tint: .green)
        case .nothingToReset:
            return Banner(text: text, icon: "info.circle.fill", tint: Theme.severityColor(.normal))
        case .unconfirmed:
            return Banner(text: text, icon: "clock.fill", tint: Theme.severityColor(.normal))
        case .noCredit, .unavailableNow:
            return Banner(text: text, icon: "exclamationmark.triangle.fill", tint: Theme.severityColor(.warning))
        case .failed:
            return Banner(text: text, icon: "xmark.circle.fill", tint: Theme.severityColor(.critical))
        }
    }

    struct Banner: Equatable {
        let text: String
        let icon: String
        let tint: Color
    }
}
