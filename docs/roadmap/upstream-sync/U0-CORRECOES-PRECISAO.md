# U0 — Correções de Precisão e Alertas

**Estado:** Concluída 22/12. **Checkpoint:** CP0. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Mappers de Grok, Cursor e Ollama, janelas móveis de alerta e formatadores de duração refletem as correções do upstream sem regressões no Windows.

**Pré-requisito:** nenhum.

## Subfases
- [x] **U0.1** Grok: converter `onDemandCap.val` de centavos para dólares em `Windows/OpenUsage.Windows/UsageMappers.cs` (base `b7d81db2`), formatado com `CultureInfo.InvariantCulture`.
- [x] **U0.2** Cursor: confirmado que `Windows/OpenUsage.Windows/UsageMappers.Cursor.cs` já seleciona o gasto de Extra Usage do mesmo orçamento (`individual`/`pooled`) do limite (base `b3f6e792`).
- [x] **U0.3** Alertas: `UsageAlertTracker.cs` só rearma janela de alerta (`Warning`, `Critical`, `Burning Fast`) quando o `ResetsAt` anterior tiver passado (base `f84068b3`).
- [x] **U0.4** Ollama: aceitar contas do plano gratuito sem cota incluída quando houver saldo comprado em `UsageMappers.cs` (base `509c6282`).
- [x] **U0.5** Formatadores: adicionado `MetricPresentation.FormatDuration` (meses como `mo`, rolagem para anos `y`, sem zeros finais) e ligado em `DisplayPreferences.cs` e `DashboardView.Rings.cs` (base `905c31da`), com chave `Metric.ResetsInDuration` em `AppStrings.En.cs` e `AppStrings.PtBr.cs`.
- [x] **U0.6** Fixtures de regressão adicionadas em `UsageChecks.cs` e `Program.cs`. Evidência: `./script/windows.ps1 test` → PASS (Windows + `OpenUsage.Cli.Tests` + 25/25 QuotaRouter).

## Aceite (CP0)
- `./script/windows.ps1 test` passa 100% (`OpenUsage.Windows.Tests`, `OpenUsage.Cli.Tests`, `OpenUsage.QuotaRouter.Tests`).
- Nenhum arquivo Swift/macOS modificado e nenhuma preferência salva (`accounts.dat`) invalidada.
