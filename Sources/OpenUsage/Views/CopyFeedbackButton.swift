import SwiftUI

struct CopyFeedbackButton: View {
    let accessibilityLabel: String
    var isRevealed = true
    var onFocusChange: ((Bool) -> Void)? = nil
    let action: () -> Bool

    @State private var copied = false
    @State private var resetTask: Task<Void, Never>?
    @FocusState private var isFocused: Bool
    @Environment(\.reduceAnimations) private var reduceAnimations

    nonisolated static func isVisible(isRevealed: Bool, isFocused: Bool, copied: Bool) -> Bool {
        isRevealed || isFocused || copied
    }

    private var visible: Bool {
        Self.isVisible(isRevealed: isRevealed, isFocused: isFocused, copied: copied)
    }

    var body: some View {
        Button {
            guard action() else { return }

            withAnimation(reduceAnimations ? nil : Motion.spring) { copied = true }
            resetTask?.cancel()
            resetTask = Task {
                try? await Task.sleep(for: .seconds(1.4))
                guard !Task.isCancelled else { return }
                withAnimation(reduceAnimations ? nil : .easeOut(duration: 0.18)) { copied = false }
            }
        } label: {
            Image(systemName: copied ? "checkmark" : "doc.on.doc")
                .font(.system(size: 11, weight: .semibold))
                .foregroundStyle(copied ? Color.green : Color.secondary)
                .symbolEffect(.bounce, value: reduceAnimations ? false : copied)
                .opacity(visible ? 1 : 0)
                .animation(reduceAnimations ? nil : .easeOut(duration: 0.12), value: visible)
                .frame(width: 28, height: 28)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .focused($isFocused)
        .padding(-6)
        .accessibilityLabel(accessibilityLabel)
        .onChange(of: isFocused) { _, focused in
            onFocusChange?(focused)
        }
        .onDisappear {
            resetTask?.cancel()
            resetTask = nil
        }
    }
}
