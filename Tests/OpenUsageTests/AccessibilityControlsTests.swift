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

    func testShortcutRecorderAccessibilityValueAndHintReflectState() {
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: false, shortcutDescription: nil, validationError: nil),
            "Not set"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(
                isRecording: false, shortcutDescription: "⌘⇧U", validationError: nil),
            "⌘⇧U"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(isRecording: true, shortcutDescription: "⌘⇧U", validationError: nil),
            "Recording"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityValue(
                isRecording: true,
                shortcutDescription: nil,
                validationError: ShortcutRecorderField.modifierRequiredMessage
            ),
            ShortcutRecorderField.modifierRequiredMessage
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: false),
            "Activate to record a global shortcut"
        )
        XCTAssertEqual(
            ShortcutRecorderField.accessibilityHint(isRecording: true),
            "Press a key combination with Command, Option, or Control, Delete to clear, or Escape to cancel"
        )
    }

    func testShortcutRecorderControlVisibilityAndBorderKind() {
        XCTAssertFalse(ShortcutRecorderField.showsCancelButton(isRecording: false))
        XCTAssertTrue(ShortcutRecorderField.showsCancelButton(isRecording: true))

        XCTAssertFalse(ShortcutRecorderField.showsClearButton(isRecording: false, hasShortcut: false))
        XCTAssertTrue(ShortcutRecorderField.showsClearButton(isRecording: false, hasShortcut: true))
        XCTAssertFalse(ShortcutRecorderField.showsClearButton(isRecording: true, hasShortcut: true))

        XCTAssertEqual(ShortcutRecorderField.borderKind(isRecording: false, hasError: false), .standard)
        XCTAssertEqual(ShortcutRecorderField.borderKind(isRecording: true, hasError: false), .recording)
        XCTAssertEqual(ShortcutRecorderField.borderKind(isRecording: true, hasError: true), .error)
        XCTAssertEqual(ShortcutRecorderField.borderKind(isRecording: false, hasError: true), .error)
    }
}

private final class FocusableTestView: NSView {
    override var acceptsFirstResponder: Bool { true }
}
