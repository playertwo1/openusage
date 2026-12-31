import AppKit
import Carbon.HIToolbox
import KeyboardShortcuts
import SwiftUI

/// A click-to-record shortcut field backed by the KeyboardShortcuts store.
///
/// This replaces `KeyboardShortcuts.Recorder`, whose NSSearchField needs to become first
/// responder of a key window to see key presses — focus plumbing that does not work inside the
/// menu-bar popover on macOS 26+ (clicking the field looked focused but recorded nothing).
/// Recording here uses a local key-event monitor instead, which only needs the app to be active,
/// so it works wherever the popover does. Storage and the global hotkey stay with the
/// KeyboardShortcuts library (`setShortcut` persists and re-registers automatically).
struct ShortcutRecorderField: View {
    struct RecordingFeedback: Equatable, Sendable {
        var isRecording = false
        var hasShortcut = false
        var errorMessage: String?

        var footerHint: String? {
            ShortcutRecorderField.footerHint(isRecording: isRecording, hasShortcut: hasShortcut)
        }
    }

    nonisolated static let recorderAccessibilityLabel = "Global Shortcut"
    nonisolated static let cancelButtonAccessibilityLabel = "Cancel Recording"
    nonisolated static let invalidShortcutMessage = "Shortcuts must include Command, Option, or Control."
    nonisolated static let shortcutClearedAnnouncement = "Global shortcut cleared."
    nonisolated static let recordingCancelledAnnouncement = "Shortcut recording cancelled."

    nonisolated static func accessibilityValue(isRecording: Bool, shortcutDescription: String?) -> String {
        if isRecording {
            return "Recording"
        }
        if let shortcutDescription, !shortcutDescription.isEmpty {
            return shortcutDescription
        }
        return "Not set"
    }

    nonisolated static func accessibilityHint(isRecording: Bool, hasShortcut: Bool) -> String {
        if isRecording {
            let instructions = "Press a key combination with Command, Option, or Control."
            if let hint = footerHint(isRecording: true, hasShortcut: hasShortcut) {
                return "\(instructions) \(hint)"
            }
            return instructions
        }
        return hasShortcut
            ? "Activate to record a new global shortcut."
            : "Activate to record a global shortcut."
    }

    nonisolated static func footerHint(isRecording: Bool, hasShortcut: Bool) -> String? {
        guard isRecording else { return nil }
        return hasShortcut
            ? "Press Escape to cancel, or Delete to clear."
            : "Press Escape to cancel."
    }

    nonisolated static func recordingStartedAnnouncement(hasShortcut: Bool) -> String {
        if let hint = footerHint(isRecording: true, hasShortcut: hasShortcut) {
            return "Recording global shortcut. \(hint)"
        }
        return "Recording global shortcut."
    }

    nonisolated static func shortcutSavedAnnouncement(shortcutDescription: String) -> String {
        "Global shortcut set to \(shortcutDescription)."
    }

    let name: KeyboardShortcuts.Name
    var isVisible = true
    var onFeedbackChange: ((RecordingFeedback) -> Void)?

    @MainActor static private(set) var isRecordingActive = false

    @State private var isRecording = false
    @State private var keyMonitor: Any?
    /// Re-renders the chip after `setShortcut` (the library's store isn't observable).
    @State private var currentShortcut: KeyboardShortcuts.Shortcut?
    @State private var validationError: String?

    var body: some View {
        HStack(spacing: 6) {
            Button(action: toggleRecording) {
                chipContent
                    .padding(.horizontal, 10)
                    .padding(.vertical, 4)
                    .background(
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .fill(.quinary)
                    )
                    .overlay(
                        RoundedRectangle(cornerRadius: 6, style: .continuous)
                            .strokeBorder(chipBorderStyle, lineWidth: chipBorderWidth)
                    )
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel(Self.recorderAccessibilityLabel)
            .accessibilityValue(
                Self.accessibilityValue(
                    isRecording: isRecording,
                    shortcutDescription: currentShortcut?.description
                )
            )
            .accessibilityHint(
                Self.accessibilityHint(
                    isRecording: isRecording,
                    hasShortcut: currentShortcut != nil
                )
            )

            if isRecording {
                Button("Cancel", action: cancelRecording)
                    .buttonStyle(.plain)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .fixedSize(horizontal: true, vertical: false)
                    .padding(.horizontal, 4)
                    .padding(.vertical, 4)
                    .contentShape(Rectangle())
                    .accessibilityLabel(Self.cancelButtonAccessibilityLabel)
            } else if currentShortcut != nil {
                Button(action: clear) {
                    Image(systemName: "xmark.circle.fill")
                        .symbolRenderingMode(.hierarchical)
                        .foregroundStyle(.secondary)
                        .imageScale(.medium)
                }
                .buttonStyle(.plain)
                .hoverTooltip("Clear Shortcut", accessibilityHint: false)
                .accessibilityLabel("Clear Shortcut")
            }
        }
        .onAppear {
            currentShortcut = KeyboardShortcuts.getShortcut(for: name)
            notifyFeedback()
        }
        .onChange(of: isVisible) { _, isVisible in
            if !isVisible { stopRecording() }
        }
        .onDisappear {
            stopRecording()
        }
    }

    private var chipBorderStyle: AnyShapeStyle {
        if validationError != nil {
            return Theme.notice
        }
        return isRecording ? AnyShapeStyle(.tint) : AnyShapeStyle(.separator)
    }

    private var chipBorderWidth: CGFloat {
        (isRecording || validationError != nil) ? 1.5 : 1
    }

    @ViewBuilder
    private var chipContent: some View {
        if isRecording {
            Text("Type Shortcut…")
                .font(.callout)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        } else if let currentShortcut {
            Text(currentShortcut.description)
                .font(.system(.callout, design: .monospaced))
                .lineLimit(1)
        } else {
            Text("Record Shortcut")
                .font(.callout)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
    }

    private func toggleRecording() {
        if isRecording {
            cancelRecording()
        } else {
            startRecording()
        }
    }

    private func clear() {
        KeyboardShortcuts.setShortcut(nil, for: name)
        currentShortcut = nil
        validationError = nil
        notifyFeedback()
        Self.postAnnouncement(Self.shortcutClearedAnnouncement)
    }

    private func cancelRecording() {
        guard isRecording else { return }
        stopRecording()
        Self.postAnnouncement(Self.recordingCancelledAnnouncement)
    }

    private func startRecording() {
        stopRecording()
        guard
            let monitor = NSEvent.addLocalMonitorForEvents(
                matching: .keyDown,
                handler: { event in
                    MainActor.assumeIsolated {
                        handleRecorded(event)
                    }
                    return nil
                })
        else {
            NSSound.beep()
            return
        }
        keyMonitor = monitor
        validationError = nil
        isRecording = true
        Self.isRecordingActive = true
        notifyFeedback()
        NSApp.activate(ignoringOtherApps: true)
        // Key events only reach the local monitor while some window is key: make the popover
        // window the chip was clicked in key.
        NSApp.currentEvent?.window?.makeKey()
        KeyboardShortcuts.disable(name)
        Self.postAnnouncement(Self.recordingStartedAnnouncement(hasShortcut: currentShortcut != nil))
    }

    private func handleRecorded(_ event: NSEvent) {
        if event.keyCode == UInt16(kVK_Escape),
            event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty
        {
            cancelRecording()
            return
        }
        if event.keyCode == UInt16(kVK_Delete),
            event.modifierFlags.intersection([.command, .option, .control, .shift]).isEmpty
        {
            clear()
            stopRecording()
            return
        }
        guard let shortcut = KeyboardShortcuts.Shortcut(event: event), isValid(shortcut) else {
            validationError = Self.invalidShortcutMessage
            notifyFeedback()
            NSSound.beep()
            Self.postAnnouncement(Self.invalidShortcutMessage)
            return
        }
        KeyboardShortcuts.setShortcut(shortcut, for: name)
        currentShortcut = shortcut
        stopRecording()
        Self.postAnnouncement(Self.shortcutSavedAnnouncement(shortcutDescription: shortcut.description))
    }

    private func isValid(_ shortcut: KeyboardShortcuts.Shortcut) -> Bool {
        !shortcut.modifiers.intersection([.command, .option, .control]).isEmpty
    }

    private func stopRecording() {
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
        let hadChanges = isRecording || validationError != nil
        validationError = nil
        if isRecording {
            isRecording = false
            Self.isRecordingActive = false
            KeyboardShortcuts.enable(name)
        }
        if hadChanges {
            notifyFeedback()
        }
    }

    private func notifyFeedback() {
        onFeedbackChange?(
            RecordingFeedback(
                isRecording: isRecording,
                hasShortcut: currentShortcut != nil,
                errorMessage: validationError
            )
        )
    }

    private static func postAnnouncement(_ message: String) {
        NSAccessibility.post(
            element: NSApp as Any,
            notification: .announcementRequested,
            userInfo: [
                .announcement: message,
                .priority: NSAccessibilityPriorityLevel.medium.rawValue,
            ]
        )
    }
}
