import SwiftUI

struct CustomizeMetricRow<Grip: View, Trailing: View>: View {
    let title: String
    @ViewBuilder var grip: Grip
    @ViewBuilder var trailing: Trailing

    var body: some View {
        HStack(spacing: 10) {
            grip
            Text(title)
                .foregroundStyle(.primary)
            Spacer(minLength: 8)
            trailing
        }
        .padding(.horizontal, 12)
        .padding(.vertical, PanelMetrics.controlRowPadding)
    }
}

struct CustomizeSwitchPlaceholder: View {
    var body: some View {
        Capsule()
            .fill(.quaternary)
            .frame(width: 28, height: 16)
    }
}

struct CustomizeStarPlaceholder: View {
    var body: some View {
        Image(systemName: "star")
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.quaternary)
            .frame(width: 18, height: 18)
    }
}

struct ReorderGrip: View {
    enum FocusTarget: Hashable, Sendable {
        case grip
        case up
        case down
    }

    var itemLabel: String? = nil
    var canMoveUp = false
    var canMoveDown = false
    var onMoveUp: (() -> Void)? = nil
    var onMoveDown: (() -> Void)? = nil

    @FocusState private var focused: FocusTarget?
    @Environment(\.reduceAnimations) private var reduceAnimations

    private var hasKeyboardReorder: Bool {
        onMoveUp != nil || onMoveDown != nil
    }

    nonisolated static func showsStepButtons(hasKeyboardReorder: Bool, focused: FocusTarget?) -> Bool {
        hasKeyboardReorder && focused != nil
    }

    var body: some View {
        let showButtons = Self.showsStepButtons(hasKeyboardReorder: hasKeyboardReorder, focused: focused)
        HStack(spacing: 2) {
            Image(systemName: "line.3.horizontal")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(.tertiary)
                .frame(width: 16, height: 22)
                .contentShape(Rectangle())
                .focusable(hasKeyboardReorder)
                .focused($focused, equals: .grip)
                .onKeyPress(.upArrow, phases: .down) { _ in
                    guard canMoveUp, let onMoveUp else { return .ignored }
                    onMoveUp()
                    return .handled
                }
                .onKeyPress(.downArrow, phases: .down) { _ in
                    guard canMoveDown, let onMoveDown else { return .ignored }
                    onMoveDown()
                    return .handled
                }
                .accessibilityLabel(itemLabel.map { "Reorder \($0)" } ?? "Reorder")
                .accessibilityHint(hasKeyboardReorder ? "Use Move Up or Move Down to reorder" : "")
                .accessibilityActions {
                    if canMoveUp, let onMoveUp {
                        Button("Move Up", action: onMoveUp)
                    }
                    if canMoveDown, let onMoveDown {
                        Button("Move Down", action: onMoveDown)
                    }
                }

            if showButtons {
                stepButton(
                    systemImage: "chevron.up",
                    label: itemLabel.map { "Move \($0) Up" } ?? "Move Up",
                    enabled: canMoveUp,
                    focusTarget: .up,
                    action: onMoveUp
                )
                stepButton(
                    systemImage: "chevron.down",
                    label: itemLabel.map { "Move \($0) Down" } ?? "Move Down",
                    enabled: canMoveDown,
                    focusTarget: .down,
                    action: onMoveDown
                )
            }
        }
        .animation(reduceAnimations ? nil : .easeOut(duration: 0.12), value: showButtons)
    }

    private func stepButton(
        systemImage: String,
        label: String,
        enabled: Bool,
        focusTarget: FocusTarget,
        action: (() -> Void)?
    ) -> some View {
        Button {
            action?()
        } label: {
            Image(systemName: systemImage)
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(enabled ? Color.secondary : Color.secondary.opacity(0.35))
                .frame(width: 18, height: 20)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .disabled(!enabled)
        .focused($focused, equals: focusTarget)
        .accessibilityLabel(label)
    }
}
