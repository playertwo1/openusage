# U2 — Pausar Contas (`Enabled`) e `openusage --refresh`

**Estado:** Não iniciada. **Checkpoint:** CP2. **Índice:** [UPSTREAM-SYNC](../UPSTREAM-SYNC.md).

**Resultado:** O usuário pode pausar uma conta sem perder login/ordem/configurações, e a CLI `openusage --refresh` solicita atualização ao app Windows em execução.

**Pré-requisito:** CP1 aprovado.

## Subfases
- [ ] **U2.1** Adicionar `Enabled` (padrão `true` para contas legadas) no `AccountStore` e switch na tela de detalhes/contas, preservando ordem e credenciais.
- [ ] **U2.2** Cancelar leituras pendentes e pular polling, alertas, dashboard, `limits-cache.json` e snapshot Companion para contas desabilitadas; reabilitar dispara refresh respeitando rate limit (base `235cdf51`).
- [ ] **U2.3** Implementar canal IPC local (named pipe do usuário atual) entre `OpenUsage.Cli` e `OpenUsage.Windows` para a flag `--refresh`, reutilizando retry offline e respeitando timeouts (base `ecfa390c`).
- [ ] **U2.4** Excluir contas pausadas durante um `--refresh` em andamento antes de publicar status ou imprimir na CLI.
- [ ] **U2.5** Atualizar `docs/windows.md` e `docs/cli.md` e adicionar testes em `OpenUsage.Windows.Tests` e `OpenUsage.Cli.Tests`.

## Aceite (CP2)
- `./script/windows.ps1 test` passa 100%.
- Conta pausada não gera request HTTP nem notificação; reativar dispara refresh sem apagar configurações salvas.
- `openusage --refresh` atualiza o cache local e retorna exit codes documentados quando o app está aberto ou fechado.
