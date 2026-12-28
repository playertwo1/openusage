package com.openusage.mobile.core

/** The user's chosen order of provider groups on the main screen. */
object ProviderOrder {
    /**
     * Orders [present] by the [saved] provider names. Providers missing from [saved] keep the order they
     * arrive in (their first account's position) and go after the saved ones.
     */
    fun apply(
        present: List<Provider>,
        saved: List<String>,
    ): List<Provider> {
        val distinct = present.distinct()
        val rank = saved.distinct().withIndex().associate { (index, name) -> name to index }
        return distinct
            .withIndex()
            .sortedWith(compareBy({ rank[it.value.name] ?: Int.MAX_VALUE }, { it.index }))
            .map { it.value }
    }

    /** Swap adjacent visible providers while keeping temporarily absent groups in their saved slots. */
    fun move(
        shown: List<Provider>,
        provider: Provider,
        offset: Int,
        saved: List<String> = emptyList(),
    ): List<String> {
        val order = (saved + shown.map { it.name }).distinct().toMutableList()
        val from = shown.indexOf(provider)
        val to = from + offset
        if (from < 0 || to !in shown.indices) return order
        val first = order.indexOf(provider.name)
        val second = order.indexOf(shown[to].name)
        order[first] = shown[to].name
        order[second] = provider.name
        return order
    }
}
