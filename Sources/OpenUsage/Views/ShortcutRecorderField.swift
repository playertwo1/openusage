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
    enum BorderKind: Equatable {
        case standard
        case recording
        case error
    }

    static let modifierRequiredMessage = "Include Command, Option, or Control with your shortcut."
    static let recordingHintMessage =
        "Press a shortcut with Command, Option, or Control. Press Escape to cancel."

    let name: KeyboardShortcuts.Name
    var isVisible = true
    var onRecordingChange: ((Bool) -> Void)?
    var onValidationError: ((String?) -> Void)?

    @MainActor static private(set) var isRecordingActive = false

    @State private var isRecording = false
    @State private var validationError: String?
    @State private var keyMonitor: Any?
    /// Re-renders the chip after `setShortcut` (the library's store isn't observable).
    @State private var currentShortcut: KeyboardShortcuts.Shortcut?

    static func accessibilityValue(
        isRecording: Bool,
        shortcutDescription: String?,
        validationError: String?
    ) -> String {
        if isRecording {
            return validationError ?? "Recording"
        }
        return shortcutDescription ?? "Not set"
    }

    static func accessibilityHint(isRecording: Bool) -> String {
        if isRecording {
            return "Press a key combination with Command, Option, or Control, Delete to clear, or Escape to cancel"
        }
        return "Activate to record a global shortcut"
    }

    static func showsCancelButton(isRecording: Bool) -> Bool {
        isRecording
    }

    static func showsClearButton(isRecording: Bool, hasShortcut: Bool) -> Bool {
        !isRecording && hasShortcut
    }

    static func borderKind(isRecording: Bool, hasError: Bool) -> BorderKind {
        if hasError { return .error }
        if isRecording { return .recording }
        return .standard
    }

    var body: some View {
        let border = Self.borderKind(isRecording: isRecording, hasError: validationError != nil)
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
                            .strokeBorder(
                                borderStyle(for: border),
                                lineWidth: border == .standard ? 1 : 1.5
                            )
                    )
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Global Shortcut")
            .accessibilityValue(
                Self.accessibilityValue(
                    isRecording: isRecording,
                    shortcutDescription: currentShortcut?.description,
                    validationError: validationError
                )
            )
            .accessibilityHint(Self.accessibilityHint(isRecording: isRecording))

            if Self.showsCancelButton(isRecording: isRecording) {
                Button("Cancel", action: cancelRecording)
                    .buttonStyle(.plain)
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .accessibilityLabel("Cancel Recording")
            }

            if Self.showsClearButton(isRecording: isRecording, hasShortcut: currentShortcut != nil) {
                Button(action: clearAndAnnounce) {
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
        }
        .onChange(of: isVisible) { _, isVisible in
            if !isVisible { stopRecording() }
        }
        .onDisappear {
            stopRecording()
        }
    }

    private func borderStyle(for kind: BorderKind) -> AnyShapeStyle {
        switch kind {
        case .error: AnyShapeStyle(Theme.notice)
        case .recording: AnyShapeStyle(.tint)
        case .standard: AnyShapeStyle(.separator)
        }
    }

    @ViewBuilder
    private var chipContent: some View {
        if isRecording {
            Text("Type Shortcut…")
                .font(.callout)
                .foregroundStyle(.secondary)
        } else if let currentShortcut {
            Text(currentShortcut.description)
                .font(.system(.callout, design: .monospaced))
        } else {
            Text("Record Shortcut")
                .font(.callout)
                .foregroundStyle(.secondary)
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
        setValidationError(nil)
    }

    private func clearAndAnnounce() {
        clear()
        announce("Global shortcut cleared")
    }

    private func cancelRecording() {
        stopRecording()
        announce("Shortcut recording cancelled")
    }

    private func setValidationError(_ message: String?) {
        validationError = message
        onValidationError?(message)
    }

    private func announce(_ message: String) {
        NSAccessibility.post(
            element: NSApp as Any,
            notification: .announcementRequested,
            userInfo: [
                .announcement: message,
                .priority: NSAccessibilityPriorityLevel.high.rawValue,
            ]
        )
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
        setValidationError(nil)
        isRecording = true
        Self.isRecordingActive = true
        onRecordingChange?(true)
        NSApp.activate(ignoringOtherApps: true)
        // Key events only reach the local monitor while some window is key: make the popover
        // window the chip was clicked in key.
        NSApp.currentEvent?.window?.makeKey()
        KeyboardShortcuts.disable(name)
        announce("Recording shortcut. \(Self.recordingHintMessage)")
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
            announce("Global shortcut cleared")
            return
        }
        guard let shortcut = KeyboardShortcuts.Shortcut(event: event), isValid(shortcut) else {
            NSSound.beep()
            setValidationError(Self.modifierRequiredMessage)
            announce(Self.modifierRequiredMessage)
            return
        }
        KeyboardShortcuts.setShortcut(shortcut, for: name)
        currentShortcut = shortcut
        setValidationError(nil)
        stopRecording()
        announce("Global shortcut set to \(shortcut.description)")
    }

    private func isValid(_ shortcut: KeyboardShortcuts.Shortcut) -> Bool {
        !shortcut.modifiers.intersection([.command, .option, .control]).isEmpty
    }

    private func stopRecording() {
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
        setValidationError(nil)
        guard isRecording else { return }
        isRecording = false
        Self.isRecordingActive = false
        onRecordingChange?(false)
        KeyboardShortcuts.enable(name)
    }
}
