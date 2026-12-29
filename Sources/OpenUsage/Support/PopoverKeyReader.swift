import AppKit
import SwiftUI

enum PopoverKey {
    case escape
    case `return`
    case settings
    case undo
}

/// Handles the popover's navigation keys via a local key monitor. SwiftUI `.keyboardShortcut` is
/// unreliable here — a hidden/zero-size shortcut button never registers, and even a visible default
/// button only fires when the popover is the key window — so the popover's keyboard navigation rides
/// this low-level monitor instead, which sees the raw keyDown the moment the app processes it.
///
/// `onKey` returns `true` when it handled the key. Esc it declines closes the popover through the
/// panel's `onDismiss`, the same path a status-item click takes — so it stays in sync, reopens in one
/// click, and trips the controller's visibility reset; any other key it declines falls through.
///
/// None of these act while a text field is editing (an inline account rename, a sign-in field) or the
/// Settings shortcut recorder is capturing: the key goes to the field, so Return commits and Esc
/// cancels there instead. Unmodified Return also yields whenever an interactive control or focusable
/// view has keyboard focus, so Full Keyboard Access users can activate focused controls with Return.
struct PopoverKeyReader: NSViewRepresentable {
    var focusResetTrigger: PopoverScreen? = nil
    var onKey: @MainActor (PopoverKey) -> Bool

    @MainActor
    static func shouldIntercept(
        _ key: PopoverKey,
        firstResponder: NSResponder?,
        in window: NSWindow,
        isRecordingShortcut: Bool = ShortcutRecorderField.isRecordingActive
    ) -> Bool {
        if isRecordingShortcut || firstResponder is NSText {
            return false
        }
        guard key == .return else { return true }
        guard let firstResponder, firstResponder !== window else { return true }
        if firstResponder is NSControl {
            return false
        }
        if let view = firstResponder as? NSView, view.canBecomeKeyView || view.acceptsFirstResponder {
            return false
        }
        return true
    }

    @MainActor
    static func clearFocus(in window: NSWindow?) {
        guard let window, window.firstResponder !== window else { return }
        window.makeFirstResponder(nil)
    }

    func makeNSView(context: Context) -> NSView {
        let view = MonitorView()
        view.reader = self
        view.syncFocusResetTrigger(focusResetTrigger, clearOnChange: false)
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        guard let view = nsView as? MonitorView else { return }
        view.reader = self
        view.syncFocusResetTrigger(focusResetTrigger, clearOnChange: true)
    }

    final class MonitorView: NSView {
        var reader: PopoverKeyReader?
        private var monitor: Any?
        private var lastFocusResetTrigger: PopoverScreen?

        func syncFocusResetTrigger(_ trigger: PopoverScreen?, clearOnChange: Bool) {
            guard let trigger else { return }
            let changed = lastFocusResetTrigger != nil && lastFocusResetTrigger != trigger
            lastFocusResetTrigger = trigger
            if clearOnChange && changed {
                PopoverKeyReader.clearFocus(in: window)
            }
        }

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let monitor {
                NSEvent.removeMonitor(monitor)
                self.monitor = nil
            }
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
                let key: PopoverKey
                switch (event.keyCode, event.modifierFlags.intersection([.command, .option, .control, .shift])) {
                case (53, _): key = .escape
                case (36, []): key = .return
                case (43, [.command]): key = .settings
                case (6, [.command]): key = .undo
                default: return event
                }
                let eventWindow = event.window
                let consumed = MainActor.assumeIsolated { () -> Bool in
                    guard let self, let reader = self.reader, let window = self.window, window.isVisible else {
                        return false
                    }
                    guard eventWindow === window else { return false }
                    guard PopoverKeyReader.shouldIntercept(key, firstResponder: window.firstResponder, in: window)
                    else {
                        return false
                    }
                    if reader.onKey(key) { return true }
                    guard key == .escape else { return false }
                    (window as? MenuBarPanel)?.onDismiss?()
                    return true
                }
                return consumed ? nil : event
            }
        }
    }
}

@MainActor
enum MenuBarPopover {
    static var applyHeight: ((CGFloat) -> Void)?
    static var clampHeight: ((CGFloat) -> CGFloat)?
}
