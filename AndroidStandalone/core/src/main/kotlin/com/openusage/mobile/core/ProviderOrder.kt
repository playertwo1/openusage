package com.openusage.mobile.core

/** The user's chosen order of provider groups on the main screen. */
object ProviderOrder {
    /**
     * Orders [present] by the [saved] provider names. Providers missing from [saved] keep the order they
     * arrive in (their first account's position) and go after the saved ones.
     */
    fun apply(present: List<Provider>, saved: List<String>): List<Provider> {
        val distinct = present.distinct()
        val rank = saved.withIndex().associate { (index, name) -> name to index }
        return distinct.withIndex()
            .sortedWith(compareBy({ rank[it.value.name] ?: Int.MAX_VALUE }, { it.index }))
            .map { it.value }
    }

    /** Moves [provider] one step ([offset] -1 up, +1 down) within the shown order and returns the new saved order. */
    fun move(shown: List<Provider>, provider: Provider, offset: Int): List<String> {
        val list = shown.toMutableList()
        val from = list.indexOf(provider)
        val to = from + offset
        if (from < 0 || to !in list.indices) return shown.map { it.name }
        list.removeAt(from)
        list.add(to, provider)
        return list.map { it.name }
    }
}
