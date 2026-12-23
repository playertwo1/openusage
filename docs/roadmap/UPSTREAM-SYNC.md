# Etapa: Sincronização com Upstream (`robinebers/openusage`)

**Estado:** Concluída (`U0`–`U5` finalizadas em 22/12/2026). Atualizado em 22/12/2026.

**Objetivo:** Trazer para o fork (`playertwo1/openusage` — Windows, CLI e Android) as correções, melhorias de segurança e funcionalidades úteis publicadas em `robinebers/openusage` desde o fork (`7129ab29`) até `v0.8.3-beta.1` (`c36bce4a`, 275 commits), sem portar código macOS-only.

**Decisões:** Baseado na auditoria anterior ([upstream-release-audit-2026-11-08.md](../research/upstream-release-audit-2026-11-08.md)) e no diff até `c36bce4a`. **Princípio:** Portar regras e contratos em C#/Kotlin com fixtures de regressão; nunca cherry-pickar código Swift.

Este arquivo é só um índice. Para trabalhar numa fase, leia apenas o documento dela.

| Fase | Resultado | Checkpoint | Estado | Documento |
|---|---|---|---|---|
| U0 | Correções rápidas de precisão (Grok, Cursor, Ollama, formatadores) e alertas | CP0 | Concluída 22/12 | [U0 — Correções de Precisão](upstream-sync/U0-CORRECOES-PRECISAO.md) |
| U1 | Blindagem de domínios/URLs, tratamento offline no refresh e retry de grants Claude | CP1 | Concluída 22/12 | [U1 — Segurança e Resiliência](upstream-sync/U1-SEGURANCA-RESILIENCIA.md) |
| U2 | Switch `Enabled` para pausar contas e `openusage --refresh` na CLI | CP2 | Concluída 22/12 | [U2 — Pausar Contas e CLI Refresh](upstream-sync/U2-PAUSAR-E-CLI-REFRESH.md) |
| U3 | Leitura de contas unificadas no Cursor e API key Go + Console no OpenCode | CP3 | Concluída 22/12 | [U3 — Cursor e OpenCode](upstream-sync/U3-CURSOR-OPENCODE.md) |
| U4 | Listagem detalhada e consumo manual de resets acumulados (Claude/Codex) | CP4 | Concluída 22/12 | [U4 — Resets Manuais](upstream-sync/U4-RESETS-MANUAIS.md) |
| U5 | Itens opcionais sob demanda: unificar contas, Capy, Amp e Antigravity CLI | CP5 | Concluída 22/12 (U5.1–U5.3; U5.4 pulada condicionalmente) | [U5 — Opcionais](upstream-sync/U5-OPCIONAIS.md) |

## Regras da etapa
- Executar `U0` → `U4` em ordem; cada fase fecha com `./script/windows.ps1 test` verde (e testes Android quando o contrato/app for alterado).
- Fora de escopo: SwiftUI/AppKit, Sparkle, PostHog iOS, menu bar macOS, Launch at Login, chinês simplificado (`#1754`/`#1755`/`#1769`), Pullfrog e GHE.com/Enterprise (salvo pedido explícito).
- Preservar ordem salva de provedores/contas, métricas ocultas, privacidade (`Hide Account Names`) e compatibilidade com `accounts.dat` legado.
- Nenhum POST de consumo de reset ou mudança de contrato público sem confirmação explícita e revalidação do endpoint.
