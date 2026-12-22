# U3 — Cursor Unificado e OpenCode

**Estado:** Concluída em 22/12/2026. **Checkpoint:** CP3. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Contas unificadas do Cursor batem com o painel oficial, e contas OpenCode suportam adicionar/substituir API key Go junto ao fluxo Console.

**Pré-requisito:** CP2 aprovado.

## Subfases
- [x] **U3.1** Cursor: alinhar leitura e mapeamento de contas unificadas com o dashboard atual do Cursor (base `1bfd3175`).
- [x] **U3.2** Decidir com o dono se adota o rótulo/exibição "Grok Build" para Cursor (`98d82435`) preservando preferências salvas por chave de métrica (decisão: preservar `ProviderKind.Cursor` e chaves de métrica intactas para zero órfãos).
- [x] **U3.3** OpenCode: permitir validar, adicionar e substituir API key Go no próprio detalhe da conta, coexistindo com login Console (bases `6586c9f8`, `25d50e41`).
- [x] **U3.4** Adicionar fixtures de regressão para Cursor unificado e OpenCode (chave válida, rejeitada e substituição in-place).

## Aceite (CP3)
- `./script/windows.ps1 test` passa 100%.
- Nenhuma preferência salva (pin, ocultação, ordem) fica órfã após eventual mudança de rótulo.
