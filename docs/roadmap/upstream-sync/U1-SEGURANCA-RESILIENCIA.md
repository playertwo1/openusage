# U1 — Segurança, Rede e Retry de Grants Claude

**Estado:** Concluída 22/12. **Checkpoint:** CP1. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** Preferências adulteradas não redirecionam logins/chaves, falhas sem conectividade não marcam contas como erro e a leitura inicial de reset grants do Claude tem retry seguro.

**Pré-requisito:** CP0 aprovado.

## Subfases
- [x] **U1.1** `Api.ValidateCredentialUrl` em `Windows/OpenUsage.Windows/Api.cs` rejeita URLs inválidas ou HTTP não-loopback antes de enviar `token`, `Authorization` ou `Cookie` (mantendo `AllowAutoRedirect = false`).
- [x] **U1.2** `AccountRefreshCoordinator.IsOfflineError` e retry interno de até 2 tentativas para falhas offline (`NameResolutionError`, `ConnectionError`, `NetworkUnreachable`, `HostUnreachable`, etc.) em `AccountRefreshCoordinator.cs` sem piscar erro na conta se recuperar (base `24a761fc`).
- [x] **U1.3** Confirmado que `UsageService.cs` já evita cachear falha transitória de conexão na primeira leitura de reset grants do Claude (`!entry.HasAnswered && isConnectionError`), mantendo `entry.Body` (tipos de grant) e respeitando backoff 429 (base `cbb3bf74`).
- [x] **U1.4** Testes de regressão adicionados em `Windows/OpenUsage.Windows.Tests/Program.cs`. Evidência: `./script/windows.ps1 test` → PASS (Windows + `OpenUsage.Cli.Tests` + 25/25 QuotaRouter).

## Aceite (CP1)
- `./script/windows.ps1 test` passa 100%.
- Nenhuma credencial, token ou corpo de resposta HTTP é logado em caso de erro.
- URL fora da lista/domínio permitido é rejeitada sem efetuar request.
