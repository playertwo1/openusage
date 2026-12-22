# U5 — Funcionalidades Opcionais (Sob Demanda)

**Estado:** Condicional a CP4. **Checkpoint:** CP5. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Cada item só entra se o dono confirmar demanda; nenhum é obrigatório para concluir a sincronização principal (`U0`–`U4`).

**Pré-requisito:** CP4 aprovado e escolha explícita do dono sobre quais subfases executar.

## Subfases
- [ ] **U5.1** *Decidir:* unificar múltiplas contas do mesmo provedor no dashboard em visão agregada opcional (base `213a76c9`).
- [ ] **U5.2** *Decidir:* adicionar provedor **Capy** com login por device code e mapper de uso/créditos (base `70dead30`). Confirmar defaults de visibilidade/pin antes de criar métricas.
- [ ] **U5.3** *Decidir:* adicionar provedor **Amp** com login por device code e mapper (base `d29b5089`). Confirmar defaults de visibilidade/pin antes de criar métricas.
- [ ] **U5.4** *Decidir:* avaliar fallback do **Antigravity** via CLI oficial `agy` (bases `a22a1cf6`, `fc7b369c`, `487ab2df`, `8c203773`, `396b0a05`) apenas se o suporte atual por API/Argon do Windows deixar de funcionar.

## Aceite (CP5)
- Apenas as subfases explicitamente aprovadas foram implementadas.
- Para qualquer métrica nova: defaults de pin e ordem confirmados com o dono conforme `AGENTS.md`.
- `./script/windows.ps1 test` passa 100%.
