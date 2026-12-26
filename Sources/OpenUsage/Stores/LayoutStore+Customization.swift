extension LayoutStore {
    func provider(id: String) -> Provider? { registry.provider(id: id) }

    func isMetricEnabled(_ descriptorID: String) -> Bool {
        !hiddenMetricIDs.contains(descriptorID)
    }

    var visibleDescriptors: [WidgetDescriptor] { displayGroups.flatMap(\.metrics) }

    func orderedProviderIDs() -> [String] {
        registry.orderedProviderIDs(savedOrder: providerOrder)
    }

    func orderedProviders() -> [Provider] {
        orderedProviderIDs().compactMap { registry.provider(id: $0) }
    }

    var displayGroups: [ProviderMetrics] {
        orderedProviders().compactMap { provider in
            let metrics = orderedSupportedMetrics(for: provider.id).filter { !hiddenMetricIDs.contains($0.id) }
            return metrics.isEmpty ? nil : ProviderMetrics(provider: provider, metrics: metrics)
        }
    }

    func customizeDetail(for providerID: String) -> ProviderMetrics? {
        guard let provider = registry.provider(id: providerID) else { return nil }
        let metrics = orderedSupportedMetrics(for: providerID)
        return metrics.isEmpty ? nil : ProviderMetrics(provider: provider, metrics: metrics)
    }

    func orderedSupportedMetrics(for providerID: String) -> [WidgetDescriptor] {
        metricOrder(for: providerID).compactMap { registry.descriptor(id: $0) }
    }

    var pinnedGroups: [ProviderMetrics] {
        orderedProviders().compactMap { provider in
            let metrics = orderedSupportedMetrics(for: provider.id).filter { pinnedMetricIDs.contains($0.id) }
            return metrics.isEmpty ? nil : ProviderMetrics(provider: provider, metrics: metrics)
        }
    }

    @discardableResult
    func reorderProvider(dragged: String, target: String) -> Bool {
        recordingUndoStep {
            let ordered = orderedProviderIDs()
            guard let next = Self.reordered(ordered, dragged: dragged, target: target) else { return false }
            providerOrder = next
            persistProviderOrder()
            return true
        }
    }

    @discardableResult
    func reorderFamily(dragged: String, target: String) -> Bool {
        recordingUndoStep {
            var families: [String] = []
            var members: [String: [String]] = [:]
            for provider in orderedProviders() {
                let family = provider.kind.rawValue
                if members[family] == nil { families.append(family) }
                members[family, default: []].append(provider.id)
            }
            guard let next = Self.reordered(families, dragged: dragged, target: target) else { return false }
            providerOrder = next.flatMap { members[$0] ?? [] }
            persistProviderOrder()
            return true
        }
    }

    @discardableResult
    func reorderMetric(dragged: String, target: String, in providerID: String) -> Bool {
        recordingUndoStep {
            guard let next = Self.reordered(metricOrder(for: providerID), dragged: dragged, target: target) else {
                return false
            }
            metricOrderByProvider[providerID] = next
            persistMetricOrder()
            return true
        }
    }

    @discardableResult
    func moveProvider(_ providerID: String, by offset: Int) -> Bool {
        guard let target = Self.adjacentID(in: orderedProviderIDs(), for: providerID, offset: offset) else {
            return false
        }
        return reorderProvider(dragged: providerID, target: target)
    }

    @discardableResult
    func moveMetric(_ metricID: String, in providerID: String, by offset: Int) -> Bool {
        guard let target = Self.adjacentID(in: metricOrder(for: providerID), for: metricID, offset: offset) else {
            return false
        }
        return reorderMetric(dragged: metricID, target: target, in: providerID)
    }

    nonisolated static func adjacentID(in ids: [String], for id: String, offset: Int) -> String? {
        guard offset != 0, let index = ids.firstIndex(of: id) else { return nil }
        let targetIndex = index + offset
        guard ids.indices.contains(targetIndex) else { return nil }
        return ids[targetIndex]
    }

    /// Pure reorder: remove `dragged`, reinsert it adjacent to `target` (after it when moving down, before
    /// it when moving up). Returns nil when either id is missing or they're identical. Mirrors the proven
    /// macOS drag-reorder math from crafcat7/Peakmon (Apache-2.0).
    static func reordered(_ ids: [String], dragged: String, target: String) -> [String]? {
        guard dragged != target,
            let from = ids.firstIndex(of: dragged),
            let to = ids.firstIndex(of: target)
        else { return nil }
        var next = ids
        next.remove(at: from)
        guard let adjusted = next.firstIndex(of: target) else { return nil }
        let insert = from < to ? adjusted + 1 : adjusted
        next.insert(dragged, at: min(insert, next.count))
        return next
    }
}
