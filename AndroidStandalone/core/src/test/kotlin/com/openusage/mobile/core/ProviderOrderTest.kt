package com.openusage.mobile.core

import org.junit.Test
import org.junit.Assert.assertEquals

class ProviderOrderTest {
    private val arrival = listOf(Provider.ANTIGRAVITY, Provider.CLAUDE, Provider.CODEX, Provider.CLAUDE)

    @Test
    fun withoutASavedOrderProvidersKeepTheirArrivalOrder() {
        assertEquals(listOf(Provider.ANTIGRAVITY, Provider.CLAUDE, Provider.CODEX), ProviderOrder.apply(arrival, emptyList()))
    }

    @Test
    fun savedOrderComesFirstAndUnknownProvidersFollow() {
        val saved = listOf("CODEX", "CLAUDE")
        assertEquals(listOf(Provider.CODEX, Provider.CLAUDE, Provider.ANTIGRAVITY), ProviderOrder.apply(arrival, saved))
    }

    @Test
    fun movingAProviderSwapsItWithItsNeighbour() {
        val shown = listOf(Provider.CODEX, Provider.CLAUDE, Provider.ANTIGRAVITY)
        assertEquals(listOf("CODEX", "ANTIGRAVITY", "CLAUDE"), ProviderOrder.move(shown, Provider.ANTIGRAVITY, -1))
        assertEquals(listOf("CLAUDE", "CODEX", "ANTIGRAVITY"), ProviderOrder.move(shown, Provider.CODEX, 1))
    }

    @Test
    fun movingPastTheEdgeKeepsTheOrder() {
        val shown = listOf(Provider.CODEX, Provider.CLAUDE)
        assertEquals(listOf("CODEX", "CLAUDE"), ProviderOrder.move(shown, Provider.CODEX, -1))
        assertEquals(listOf("CODEX", "CLAUDE"), ProviderOrder.move(shown, Provider.CLAUDE, 1))
    }
}
