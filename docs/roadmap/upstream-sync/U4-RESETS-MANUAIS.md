# U4 — Consumo Manual de Resets Acumulados (Claude/Codex)

**Estado:** Concluída em 22/12/2026. **Checkpoint:** CP4. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** O usuário visualiza cada reset disponível com nome, janela e validade, e pode consumir manualmente o reset escolhido com confirmação explícita e proteção contra POST duplicado.

**Pré-requisito:** CP3 aprovado.

## Subfases
- [x] **U4.1** Exibir lista individual de resets com nome, janela e expiração, removendo copy ambígua (bases `974f3931`, `d899e15c`).
- [x] **U4.2** Verificar escopo OAuth (`user:inference` no Claude, base `ea46fc61`) e confirmar contrato atual do endpoint de consumo em fonte primária antes de habilitar POST.
- [x] **U4.3** Implementar ação manual "Usar" com confirmação explícita nomeando o reset e a janela, re-fetch imediato antes do POST e refresh após sucesso.
- [x] **U4.4** Garantir que resultado HTTP ambíguo/timeout **nunca** execute retry automático do POST; apenas reexibir estado atualizado e exigir nova confirmação.
- [x] **U4.5** Cobrir lista vazia, expiração, confirmação cancelada, sucesso e POST ambíguo com testes mockados e atualizar `docs/windows.md`.

## Aceite (CP4)
- `./script/windows.ps1 test` passa 100%.
- Zero POST disparado sem confirmação do usuário e re-fetch imediato prévio.
- Zero retry automático em falha ambígua.
