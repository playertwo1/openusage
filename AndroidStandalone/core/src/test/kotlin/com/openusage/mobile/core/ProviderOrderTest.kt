package com.openusage.mobile.core

import org.junit.Assert.assertEquals
import org.junit.Test

class ProviderOrderTest {
    private val arrival = listOf(Provider.ANTIGRAVITY, Provider.CLAUDE, Provider.CODEX, Provider.CLAUDE)

    @Test
    fun withoutASavedOrderProvidersKeepTheirArrivalOrder() {
        assertEquals(
            listOf(Provider.ANTIGRAVITY, Provider.CLAUDE, Provider.CODEX),
            ProviderOrder.apply(arrival, emptyList()),
        )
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

    @Test
    fun aRemovedProviderKeepsItsSlotWhenItReturns() {
        val saved = listOf("CODEX", "CLAUDE", "ANTIGRAVITY")
        val withoutClaude = listOf(Provider.ANTIGRAVITY, Provider.CODEX)
        assertEquals(listOf(Provider.CODEX, Provider.ANTIGRAVITY), ProviderOrder.apply(withoutClaude, saved))
        assertEquals(listOf(Provider.CODEX, Provider.CLAUDE, Provider.ANTIGRAVITY), ProviderOrder.apply(arrival, saved))
    }

    @Test
    fun staleSavedNamesAreIgnoredAndDoNotShiftKnownProviders() {
        val saved = listOf("GROK", "CODEX", "LEGACY")
        assertEquals(listOf(Provider.CODEX, Provider.ANTIGRAVITY, Provider.CLAUDE), ProviderOrder.apply(arrival, saved))
    }

    @Test
    fun consecutiveMovesStartFromTheOrderSavedByThePreviousMove() {
        var saved = listOf("CODEX", "CLAUDE", "ANTIGRAVITY")
        saved = ProviderOrder.move(ProviderOrder.apply(arrival, saved), Provider.ANTIGRAVITY, -1)
        assertEquals(listOf("CODEX", "ANTIGRAVITY", "CLAUDE"), saved)
        saved = ProviderOrder.move(ProviderOrder.apply(arrival, saved), Provider.ANTIGRAVITY, -1)
        assertEquals(listOf("ANTIGRAVITY", "CODEX", "CLAUDE"), saved)
        saved = ProviderOrder.move(ProviderOrder.apply(arrival, saved), Provider.CLAUDE, -1)
        assertEquals(listOf("ANTIGRAVITY", "CLAUDE", "CODEX"), saved)
        assertEquals(saved, ProviderOrder.move(ProviderOrder.apply(arrival, saved), Provider.ANTIGRAVITY, -1))
    }

    @Test
    fun aDuplicatedSavedNameKeepsItsFirstPosition() {
        val saved = listOf("CLAUDE", "CODEX", "CLAUDE")
        assertEquals(listOf(Provider.CLAUDE, Provider.CODEX, Provider.ANTIGRAVITY), ProviderOrder.apply(arrival, saved))
    }

    @Test
    fun hidingAProviderDoesNotEraseItsSavedPosition() {
        val saved = listOf("CODEX", "CLAUDE", "ANTIGRAVITY")
        val shown = ProviderOrder.apply(listOf(Provider.ANTIGRAVITY, Provider.CODEX), saved)
        val newSaved = ProviderOrder.move(shown, Provider.ANTIGRAVITY, -1, saved)
        assertEquals(listOf("ANTIGRAVITY", "CLAUDE", "CODEX"), newSaved)
        assertEquals(
            listOf(Provider.ANTIGRAVITY, Provider.CLAUDE, Provider.CODEX),
            ProviderOrder.apply(arrival, newSaved),
        )
    }
}
