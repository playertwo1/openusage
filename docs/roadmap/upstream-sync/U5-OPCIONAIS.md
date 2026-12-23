# U5 — Funcionalidades Opcionais (Sob Demanda)

**Estado:** Concluída em 22/12/2026 (`U5.1`–`U5.3` implementadas; `U5.4` pulada condicionalmente pois o suporte atual por API/Argon no Windows está operacional). **Checkpoint:** CP5. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Cada item só entra se o dono confirmar demanda; nenhum é obrigatório para concluir a sincronização principal (`U0`–`U4`).

**Pré-requisito:** CP4 aprovado e escolha explícita do dono sobre quais subfases executar.

## Subfases
- [x] **U5.1** Unificar múltiplas contas do mesmo provedor no dashboard em visão agregada opcional (base `213a76c9`).
- [x] **U5.2** Adicionar provedor **Capy** com API key read-only e mapper de uso/créditos (base `70dead30`).
- [x] **U5.3** Adicionar provedor **Amp** com login por device code (WorkOS) e mapper (base `d29b5089`).
- [~] **U5.4** *Pulada condicionalmente:* fallback do **Antigravity** via CLI oficial `agy` (`a22a1cf6`, `fc7b369c`, `487ab2df`, `8c203773`, `396b0a05`) — não necessário enquanto o suporte atual por API/Argon no Windows permanecer operacional.

## Aceite (CP5)
- Apenas as subfases explicitamente aprovadas foram implementadas.
- Para qualquer métrica nova: defaults de pin e ordem confirmados com o dono conforme `AGENTS.md`.
- `./script/windows.ps1 test` passa 100%.
