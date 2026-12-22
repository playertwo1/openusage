# U0 — Correções de Precisão e Alertas

**Estado:** Não iniciada. **Checkpoint:** CP0. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Mappers de Grok, Cursor e Ollama, janelas móveis de alerta e formatadores de duração refletem as correções do upstream sem regressões no Windows.

**Pré-requisito:** nenhum.

## Subfases
- [ ] **U0.1** Grok: converter `onDemandCap.val` de centavos para dólares em `Windows/OpenUsage.Windows/UsageMappers.cs` (base `b7d81db2`).
- [ ] **U0.2** Cursor: ler o gasto de Extra Usage do mesmo orçamento (`individual`/`pooled`) do limite selecionado, evitando misturar cap pessoal com gasto de equipe (base `b3f6e792`).
- [ ] **U0.3** Alertas: só rearmar janela de alerta (`Warning`, `Critical`, `Burning Fast`) quando o `ResetsAt` anterior tiver passado, evitando alertas repetidos em janelas móveis (base `f84068b3`).
- [ ] **U0.4** Ollama: aceitar contas do plano gratuito sem cota incluída em vez de tratar como falha (base `509c6282`).
- [ ] **U0.5** Formatadores: exibir meses como `mo`, rolar para anos quando aplicável e omitir zeros finais (base `905c31da`).
- [ ] **U0.6** Adicionar fixtures de regressão em `Windows/OpenUsage.Windows.Tests/` cobrindo U0.1–U0.5.

## Aceite (CP0)
- `./script/windows.ps1 test` passa 100% (`OpenUsage.Windows.Tests`, `OpenUsage.Cli.Tests`, `OpenUsage.QuotaRouter.Tests`).
- Nenhum arquivo Swift/macOS modificado e nenhuma preferência salva (`accounts.dat`) invalidada.
