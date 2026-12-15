import SwiftUI

struct AccountListView: View {
    @Environment(LayoutStore.self) private var layout
    @Environment(PopoverState.self) private var popover
    let reorderSpaceName: String
    @Binding var reorderLift: ReorderLift?
    let frameStore: ReorderFrameStore

    @State private var activeProviderID: String?

    var body: some View {
        let providers = layout.orderedProviders()
        Group {
            if providers.isEmpty {
                ContentUnavailableView { Label("No Accounts", systemImage: "person.crop.circle") }
            } else {
                VStack(spacing: 0) {
                    ForEach(Array(providers.enumerated()), id: \.element.id) { index, provider in
                        accountRow(
                            provider,
                            canMoveUp: index > 0,
                            canMoveDown: index < providers.count - 1
                        )
                    }
                }
                .cardSurface()
            }
        }
        .animation(Motion.spring, value: providers.map(\.id))
    }

    private func accountRow(_ provider: Provider, canMoveUp: Bool, canMoveDown: Bool) -> some View {
        AccountListRow(
            provider: provider,
            grip: {
                ReorderGrip(
                    itemLabel: provider.fullName,
                    canMoveUp: canMoveUp,
                    canMoveDown: canMoveDown,
                    onMoveUp: { moveProvider(provider.id, by: -1) },
                    onMoveDown: { moveProvider(provider.id, by: 1) }
                )
                .highPriorityGesture(accountDragGesture(for: provider))
            },
            onOpen: { withAnimation(Motion.spring) { popover.customizeProviderID = provider.id } }
        )
        .opacity(activeProviderID == provider.id ? 0 : 1)
        .reorderFrame(id: provider.id, in: .named(reorderSpaceName))
    }

    private func moveProvider(_ providerID: String, by offset: Int) {
        var moved = false
        withAnimation(Motion.spring) {
            moved = layout.moveProvider(providerID, by: offset)
        }
        if moved { Haptics.snap() }
    }

    private func accountDragGesture(for provider: Provider) -> some Gesture {
        reorderDragGesture(
            id: provider.id,
            coordinateSpaceName: reorderSpaceName,
            frameStore: frameStore,
            active: $activeProviderID,
            lift: $reorderLift,
            makeLift: { value in
                ReorderLift.make(
                    id: provider.id,
                    preview: AnyView(AccountListRow(provider: provider, grip: { ReorderGrip() }).liftedRowSurface()),
                    value: value,
                    frames: frameStore.frames
                )
            },
            orderedIDs: { layout.orderedProviders().map(\.id) },
            reorder: { layout.reorderProvider(dragged: provider.id, target: $0) }
        )
    }
}
