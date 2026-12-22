# U2 — Pausar Contas (`Enabled`) e `openusage --refresh`

**Estado:** Concluída 22/12. **Checkpoint:** CP2. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** O usuário pode pausar uma conta sem perder login/ordem/configurações, e a CLI `openusage --refresh` solicita atualização ao app Windows em execução.

**Pré-requisito:** CP1 aprovado.

## Subfases
- [x] **U2.1** Adicionado `AppState.Disabled` (padrão vazio para contas legadas), `IsEnabled`/`SetEnabled` (com limpeza no `Remove`) em `AccountStore.cs`, menu "Pause Account"/"Resume Account" ("Pausar conta"/"Reativar conta") e estado esmaecido em `DashboardView.Manage.cs`.
- [x] **U2.2** `AccountRefreshCoordinator.cs` pula contas pausadas e não publica/notifica se pausada no meio do refresh; `UsageAlertTracker.cs` retorna vazio; `DashboardView.Rings.cs`, `LimitsCacheWriter.cs` (com `MainForm.WriteLimitsCache` passando `disabled: store.State.Disabled`) e `CompanionBridge.cs` omitem contas pausadas (base `235cdf51`).
- [x] **U2.3** Criado `CliRefreshPipeServer.cs` (named pipe por SID restrito ao usuário atual, timeout 25s, protocolo `refresh [provider]` → `OK`/`ERR`), ligado no `MainForm.cs`, e flag `--refresh` em `OpenUsage.Cli` com exit code `3` quando o app está fechado ou falha (base `ecfa390c`).
- [x] **U2.4** Contas pausadas durante refresh em andamento são descartadas antes de publicar/notificar/gravar cache.
- [x] **U2.5** `docs/cli.md` e `docs/windows.md` atualizados; adicionados `DisabledAccountChecks.cs` e testes de named pipe em `OpenUsage.Cli.Tests/Program.cs`. Evidência: `./script/windows.ps1 test` → PASS (Windows + CLI + 25/25 QuotaRouter).

## Aceite (CP2)
- `./script/windows.ps1 test` passa 100%.
- Conta pausada não gera request HTTP nem notificação; reativar dispara refresh sem apagar configurações salvas.
- `openusage --refresh` atualiza o cache local e retorna exit codes documentados quando o app está aberto ou fechado.
