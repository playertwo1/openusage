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
        XCTAssertFalse(RateLimitResetsDetail.isUseButtonRevealed(for: first, hovered: nil, focused: .confirmReset(first)))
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
}
