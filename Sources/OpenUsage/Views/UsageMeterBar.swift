import SwiftUI

struct UsageMeterBar: View {
    let fill: Double
    let severity: WidgetData.MeterSeverity
    var paceMarker: Double? = nil

    static let height = DashboardGrid.barHeight
    private static let markerWidth: CGFloat = 2
    private static let markerHalo: CGFloat = 0.75

    var body: some View {
        GeometryReader { proxy in
            ZStack(alignment: .leading) {
                Capsule().fill(.quaternary)
                Capsule()
                    .fill(Theme.severityColor(severity))
                    .frame(width: fillWidth(track: proxy.size.width))
                if let x = markerOffset(track: proxy.size.width) {
                    Capsule()
                        .fill(.primary)
                        .frame(width: Self.markerWidth, height: Self.height + 4)
                        .padding(Self.markerHalo)
                        .background(Capsule().fill(Color(nsColor: .windowBackgroundColor)))
                        .offset(x: x)
                }
            }
        }
        .frame(height: Self.height)
        .animation(Motion.spring, value: fill)
        .accessibilityHidden(true)
    }

    private func fillWidth(track: CGFloat) -> CGFloat {
        guard fill > 0 else { return 0 }
        return max(Self.height, track * min(fill, 1))
    }

    private func markerOffset(track: CGFloat) -> CGFloat? {
        guard let paceMarker, paceMarker > 0, paceMarker < 1, track > 0 else { return nil }
        let totalWidth = Self.markerWidth + Self.markerHalo * 2
        let raw = track * paceMarker - totalWidth / 2
        return min(max(raw, 0), max(0, track - totalWidth))
    }
}
