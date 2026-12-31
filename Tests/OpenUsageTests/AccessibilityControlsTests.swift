import AppKit
import XCTest

@testable import OpenUsage

@MainActor
final class AccessibilityControlsTests: XCTestCase {
    func testCopyFeedbackButtonVisibilityMatchesHoverFocusAndCopiedState() {
        XCTAssertFalse(CopyFeedbackButton.isVisible(isRevealed: false, isFocused: false, copied: false))
        XCTAssertTrue(CopyFeedbackButton.isVisible(isRevealed: true, isFocused: false, copied: false))
        XCTAssertTrue(CopyFeedbackButton.isVisible(isRevealed: false, isFocused: true, copied: false))
        XCTAssertTrue(CopyFeedbackButton.isVisible(isRevealed: false, isFocused: false, copied: true))
    }

    func testRateLimitResetsDetailRevealsUseButtonOnHoverOrFocus() {
        let first = RateLimitResetsDetail.Entry.Key(date: Date(timeIntervalSince1970: 1_000), ordinal: 0)
        let second = RateLimitResetsDetail.Entry.Key(date: Date(timeIntervalSince1970: 2_000), ordinal: 0)

        XCTAssertFalse(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: nil, focused: nil))
        XCTAssertTrue(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: first, focused: nil))
        XCTAssertTrue(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: nil, focused: .row(first)))
        XCTAssertTrue(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: nil, focused: .useButton(first)))
        XCTAssertFalse(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: second, focused: .row(second)))
        XCTAssertFalse(
            RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: nil, focused: .confirmReset(first)))
    }

    func testReorderGripShowsStepButtonsOnlyWhenFocusedWithKeyboardReorder() {
        XCTAssertFalse(ReorderGrip.showsStepButtons(hasKeyboardReorder: false, focused: nil))
        XCTAssertFalse(ReorderGrip.showsStepButtons(hasKeyboardReorder: false, focused: .grip))
        XCTAssertFalse(ReorderGrip.showsStepButtons(hasKeyboardReorder: true, focused: nil))
        XCTAssertTrue(ReorderGrip.showsStepButtons(hasKeyboardReorder: true, focused: .grip))
        XCTAssertTrue(ReorderGrip.showsStepButtons(hasKeyboardReorder: true, focused: .up))
        XCTAssertTrue(ReorderGrip.showsStepButtons(hasKeyboardReorder: true, focused: .down))
    }

    func testResetsTriggerAccessibilityLabelAndValueIncludeCountAndSeverity() {
        let normal = DashboardRowModel(label: "Limit Resets", mark: .value("2 available", severity: .normal))
        XCTAssertEqual(DashboardLiveRow.resetsAccessibilityLabel(for: normal), "Limit Resets, 2 available")
        XCTAssertEqual(DashboardLiveRow.resetsAccessibilityValue(for: normal), "")

        let warning = DashboardRowModel(label: "Limit Resets", mark: .value("1 available", severity: .warning))
        XCTAssertEqual(DashboardLiveRow.resetsAccessibilityLabel(for: warning), "Limit Resets, 1 available")
        XCTAssertEqual(DashboardLiveRow.resetsAccessibilityValue(for: warning), "a reset expires within 7 days")

        let critical = DashboardRowModel(label: "Limit Resets", mark: .value("1 available", severity: .critical))
        XCTAssertEqual(DashboardLiveRow.resetsAccessibilityValue(for: critical), "a reset expires within 48 hours")
    }

    func testAdjacentIDRespectsListBoundaries() {
        let ids = ["a", "b", "c"]
        XCTAssertNil(LayoutStore.adjacentID(in: ids, for: "a", offset: -1))
        XCTAssertEqual(LayoutStore.adjacentID(in: ids, for: "a", offset: 1), "b")
        XCTAssertEqual(LayoutStore.adjacentID(in: ids, for: "b", offset: -1), "a")
        XCTAssertEqual(LayoutStore.adjacentID(in: ids, for: "b", offset: 1), "c")
        XCTAssertNil(LayoutStore.adjacentID(in: ids, for: "c", offset: 1))
        XCTAssertNil(LayoutStore.adjacentID(in: ids, for: "b", offset: 0))
        XCTAssertNil(LayoutStore.adjacentID(in: ids, for: "missing", offset: 1))
    }

    func testPopoverKeyReaderYieldsReturnForControlsAndInterceptsWhenIdle() {
        let panel = MenuBarPanel(contentRect: NSRect(x: 0, y: 0, width: 320, height: 240))
        let container = NSView(frame: NSRect(x: 0, y: 0, width: 100, height: 40))
        let button = NSButton(title: "Toggle", target: nil, action: nil)
        let popup = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 120, height: 26), pullsDown: false)
        let textView = NSTextView(frame: NSRect(x: 0, y: 0, width: 100, height: 24))
        let focusableView = FocusableTestView(frame: NSRect(x: 0, y: 0, width: 80, height: 24))

        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: nil, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: panel, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: container, in: panel, isRecordingShortcut: false))

        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: button, in: panel, isRecordingShortcut: false))
        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: popup, in: panel, isRecordingShortcut: false))
        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: textView, in: panel, isRecordingShortcut: false))
        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(
                .return, firstResponder: focusableView, in: panel, isRecordingShortcut: false))
        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.return, firstResponder: nil, in: panel, isRecordingShortcut: true))
    }

    func testPopoverKeyReaderRoutesEscapeAcrossResponderStates() {
        let panel = MenuBarPanel(contentRect: NSRect(x: 0, y: 0, width: 320, height: 240))
        let button = NSButton(title: "Toggle", target: nil, action: nil)
        let popup = NSPopUpButton(frame: NSRect(x: 0, y: 0, width: 120, height: 26), pullsDown: false)
        let textView = NSTextView(frame: NSRect(x: 0, y: 0, width: 100, height: 24))
        let focusableView = FocusableTestView(frame: NSRect(x: 0, y: 0, width: 80, height: 24))

        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: nil, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: panel, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: button, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: popup, in: panel, isRecordingShortcut: false))
        XCTAssertTrue(
            PopoverKeyReader.shouldIntercept(
                .escape, firstResponder: focusableView, in: panel, isRecordingShortcut: false))

        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: textView, in: panel, isRecordingShortcut: false))
        XCTAssertFalse(
            PopoverKeyReader.shouldIntercept(.escape, firstResponder: nil, in: panel, isRecordingShortcut: true))
    }

    func testPopoverKeyReaderClearFocusResetsWindowFirstResponder() {
        let panel = MenuBarPanel(contentRect: NSRect(x: 0, y: 0, width: 320, height: 240))
        let focusableView = FocusableTestView(frame: NSRect(x: 0, y: 0, width: 80, height: 24))
        panel.contentView?.addSubview(focusableView)

        XCTAssertTrue(panel.makeFirstResponder(focusableView))
        XCTAssertIdentical(panel.firstResponder, focusableView)

        PopoverKeyReader.clearFocus(in: panel)
        XCTAssertIdentical(panel.firstResponder, panel)
    }

    func testSettingsOverlayIsDisabledWhenParkedAndEnabledWhileVisibleOrSliding() {
        XCTAssertFalse(DashboardView.isSettingsOverlayDisabled(pages: [.settings]))
        XCTAssertFalse(DashboardView.isSettingsOverlayDisabled(pages: [.dashboard, .settings]))
        XCTAssertFalse(DashboardView.isSettingsOverlayDisabled(pages: [.accounts, .settings]))

        XCTAssertTrue(DashboardView.isSettingsOverlayDisabled(pages: [.dashboard]))
        XCTAssertTrue(DashboardView.isSettingsOverlayDisabled(pages: [.accounts]))
        XCTAssertTrue(DashboardView.isSettingsOverlayDisabled(pages: [.dashboard, .accounts]))
    }

    func testHoverTooltipAccessibilityHintRespectsOptOutFlag() {
        XCTAssertEqual(HoverTooltips.accessibilityHint(for: "Refresh now (⌘R)", enabled: true), "Refresh now (⌘R)")
        XCTAssertNil(HoverTooltips.accessibilityHint(for: "Back", enabled: false))
        XCTAssertNil(HoverTooltips.accessibilityHint(for: "", enabled: true))
        XCTAssertNil(HoverTooltips.accessibilityHint(for: nil, enabled: true))
    }

    func testDashboardMetricRowExposesPaceTooltipForBarRowsOnly() {
        let bar = DashboardRowModel.Mark.bar(fill: 0.6, severity: .warning, value: "60%", reset: "2h", flame: false)
        let value = DashboardRowModel.Mark.value("2 available", severity: .normal)

        XCTAssertEqual(
            DashboardMetricRow.paceAccessibilityValue(for: bar, paceTooltip: "~92% used at reset"),
            "~92% used at reset"
        )
        XCTAssertNil(DashboardMetricRow.paceAccessibilityValue(for: bar, paceTooltip: nil))
        XCTAssertNil(DashboardMetricRow.paceAccessibilityValue(for: bar, paceTooltip: ""))
        XCTAssertNil(DashboardMetricRow.paceAccessibilityValue(for: value, paceTooltip: "~92% used at reset"))
    }

    func testShortcutRecorderAccessibilityLabelsValuesAndHints() {
        XCTAssertEqual(ShortcutRecorderField.recorderAccessibilityLabel, "Global Shortcut")
        XCTAssertEqual(ShortcutRecorderField.cancelButtonAccessibilityLabel, "Cancel Recording")

        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: false, shortcutDescription: nil),
            "Not set"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: false, shortcutDescription: ""),
            "Not set"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: false, shortcutDescription: "⌘⇧U"),
            "⌘⇧U"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: true, shortcutDescription: nil),
            "Recording"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: true, shortcutDescription: "⌘⇧U"),
            "Recording"
        )

        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: false, hasShortcut: false),
            "Activate to record a global shortcut."
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: false, hasShortcut: true),
            "Activate to record a new global shortcut."
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: true, hasShortcut: false),
            "Press a key combination with Command, Option, or Control. Press Escape to cancel."
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: true, hasShortcut: true),
            "Press a key combination with Command, Option, or Control. Press Escape to cancel, or Delete to clear."
        )
    }

    func testShortcutRecorderFooterHintsValidationCopyAndAnnouncements() {
        XCTAssertNil(ShortcutRecorderField.footerHint(isRecording: false, hasShortcut: false))
        XCTAssertNil(ShortcutRecorderField.footerHint(isRecording: false, hasShortcut: true))
        XCTAssertEqual(
            ShortcutRecorderField.footerHint(isRecording: true, hasShortcut: false),
            "Press Escape to cancel."
        )
        XCTAssertEqual(
            ShortcutRecorderField.footerHint(isRecording: true, hasShortcut: true),
            "Press Escape to cancel, or Delete to clear."
        )
        XCTAssertEqual(
            ShortcutRecorderField.invalidShortcutMessage,
            "Shortcuts must include Command, Option, or Control."
        )

        let idle = ShortcutRecorderField.RecordingFeedback(isRecording: false, hasShortcut: true, errorMessage: nil)
        XCTAssertNil(idle.footerHint)

        let recordingEmpty = ShortcutRecorderField.RecordingFeedback(
            isRecording: true,
            hasShortcut: false,
            errorMessage: ShortcutRecorderField.invalidShortcutMessage
        )
        XCTAssertEqual(recordingEmpty.footerHint, "Press Escape to cancel.")
        XCTAssertEqual(recordingEmpty.errorMessage, "Shortcuts must include Command, Option, or Control.")

        let recordingConfigured = ShortcutRecorderField.RecordingFeedback(
            isRecording: true,
            hasShortcut: true,
            errorMessage: nil
        )
        XCTAssertEqual(recordingConfigured.footerHint, "Press Escape to cancel, or Delete to clear.")

        XCTAssertEqual(
            ShortcutRecorderField.recordingStartedAnnouncement(hasShortcut: false),
            "Recording global shortcut. Press Escape to cancel."
        )
        XCTAssertEqual(
            ShortcutRecorderField.recordingStartedAnnouncement(hasShortcut: true),
            "Recording global shortcut. Press Escape to cancel, or Delete to clear."
        )
        XCTAssertEqual(
            ShortcutRecorderField.shortcutSavedAnnouncement(shortcutDescription: "⌘⇧U"),
            "Global shortcut set to ⌘⇧U."
        )
        XCTAssertEqual(ShortcutRecorderField.shortcutClearedAnnouncement, "Global shortcut cleared.")
        XCTAssertEqual(ShortcutRecorderField.recordingCancelledAnnouncement, "Shortcut recording cancelled.")
    }
}

private final class FocusableTestView: NSView {
    override var acceptsFirstResponder: Bool { true }
}
