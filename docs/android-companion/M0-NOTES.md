# M0 · Notas da base Windows

Inspeção somente de leitura do app Windows para a ponte Companion. Nenhuma conta real foi lida; nada no Windows foi alterado.

## Origem
- SHA inspecionado: `be4c2978286f05beb603a24bb3f90655cd0d4b11` (branch `wip/android-companion-m0-m1`, a partir de `main`).
- Projeto: `Windows/OpenUsage.Windows`, `net10.0-windows`, WinForms (`MainForm`, bandeja, timers) hospedando WPF via `ElementHost` (`ShellView`, `DashboardView`, `MiniWidgetView`). Testes: `Windows/OpenUsage.Windows.Tests`, rodados com `./script/windows.ps1 test`.
- Arquivo de contas: `%LOCALAPPDATA%\OpenUsage.Windows\accounts.dat` (JSON `AppState` cifrado com DPAPI, `CurrentUser`). O kit chama de `contas.dat`; o nome real é `accounts.dat`. A ponte nunca lê esse arquivo diretamente: usa o estado já carregado em memória.

## Pontos de coleta
- `UsageService.FetchAsync(kind, credential)`: uma chamada HTTP por provedor e conta.
- `UsageMappers.Claude/Codex/...` e `UsageMappers.Antigravity` (`UsageMappers*.cs`): JSON do provedor → `UsageSnapshot(Plan, Metrics)`, com `Metric(Label, Value, Limit, Unit, ResetsAt, Text)`.
- `UsageService.RefreshSecondaryAsync`: só Claude; perfil e créditos de reset com cache de 1 h, remapeando o último corpo de uso já obtido.
- A inversão "restante → usado" já acontece uma vez nos mappers (ex.: `AntigravityPercent` usa `1 - remainingFraction`; Copilot e Ollama idem). A ponte não deve inverter de novo.

## Projeção de UI
- Fonte única para o DTO: `MainForm.statuses`, um `Dictionary<Guid, AccountStatus>` com `Snapshot`, `FetchedAt`, `Error`, `RetryAfter`. Só em memória.
- Ordem de contas: `AppState.Accounts` (ordem salva pelo usuário, já agrupada por `ProviderKind`, nunca por nome). Ordem de métricas: `AccountStore.Ordered`. Métricas ocultas: `AccountStore.IsHidden`.
- Escolha de janela sessão/semanal: `MetricPresentation.Window` (`Session`/`Gemini 5h`/`Claude 5h` e `Weekly`/`Gemini`/`Claude Weekly`).
- Após reiniciar o app, `statuses` fica vazio até a primeira passada → a API deve responder 503, não um snapshot vazio.

## Scheduler
- `MainForm.RefreshAsync`: timer WinForms de 5 min; pula a conta se `FetchedAt` tem menos de 5 min (salvo atualização manual); contas em sequência; timeout de 2 min por conta; passadas sobrepostas são ignoradas.
- `secondaryTimer` de 150 s, só Claude, entre passadas.
- HTTP 429: espera salva em `AppState.RetryAfter` (Claude 60 min, demais 5 min) e sobrevive a reinício.
- Em erro, o último `Snapshot` bom permanece e `Error` recebe a mensagem amigável. A UI marca "Out of date" quando `FetchedAt` passa de 5 min (`DashboardView.Manage.cs`).
- O telefone nunca dispara esse ciclo; "Atualizar" no Android só lê o snapshot do PC.

## observedAt e status
- Hipótese: `observedAt = AccountStatus.FetchedAt`. Ele só muda em sucesso da passada principal. `RefreshSecondaryAsync` troca o `Snapshot` sem mexer em `FetchedAt`, mas reaproveita o mesmo corpo de uso, então o horário continua correto. Nunca recarimbar ao exportar.
- `status = stale` quando `Error != null` com snapshot anterior, ou quando `FetchedAt` ultrapassa o TTL.
- `status = unavailable` (com `usedPercent` e `observedAt` nulos) quando não há snapshot, ou quando há snapshot mas `FetchedAt` é nulo (acontece após "Sign In Again", que zera `FetchedAt` e mantém o snapshot).
- Métricas sem percentual (`Text`, `usd`, `credits`, `resets`, `count` sem limite) ficam fora do V1: não chamar contagem de percentual.

## Política de contas
- `Account.Id` é um `Guid` aleatório criado ao adicionar (`AddAccountForm.SignInAsync`). Não deriva de e-mail.
- `Account.Label` vem por padrão do e-mail do provedor (Claude, ChatGPT, Google, Grok em `ProviderLogin*.cs`). `Credential.Extras["account_identity"]` também contém e-mail ou ID do provedor.
- Duplicatas só são barradas ao refazer login no Claude (`IsDuplicateClaudeIdentity`). Duas contas podem ter o mesmo rótulo ou até o mesmo login; cada uma continua com seu próprio `Guid`.

## ID do Companion e rótulos neutros
- Proposta: um ID aleatório próprio por conta compartilhada, guardado no `AppState`, em vez do `Guid` cru (que aparece nas linhas do `AppLog`). Nunca derivar de e-mail ou `account_identity`. Estável após renomear ou refazer login; apagado junto em `AccountStore.Remove`.
- Nunca exportar `Label`, `Plan`, `account_identity` nem tokens. Rótulo exportado: `Conta N` pela ordem dentro do provedor, a mesma regra de `MetricPresentation.AccountName` com `HideAccountNames`.
- `metricId` estável por métrica: Codex `session`, `weekly`; Claude `session`, `weekly`, `sonnet`; Antigravity usa o `bucketId` da fonte: `gemini-5h`, `gemini-weekly`, `3p-5h`, `3p-weekly`, `argon`. O `label` é o texto que o Windows já mostra (`Session`, `Gemini 5h`, `Claude Weekly`...).

## Mapeamento 2 Claude + 3 Antigravity
Cada linha é uma conta, identificada pelo ID, nunca pelo nome. Veja [snapshot-valid.json](contract/fixtures/snapshot-valid.json).

| accountId | provider | label | métricas |
| --- | --- | --- | --- |
| `test-co-1` | codex | Conta 1 | session, weekly |
| `test-cl-1` | claude | Conta 1 | session, weekly, sonnet (`other`) |
| `test-cl-2` | claude | Conta 2 | session, weekly |
| `test-anti-1` | antigravity | Conta 1 | gemini-5h, gemini-weekly, 3p-5h, 3p-weekly |
| `test-anti-2` | antigravity | Conta 2 | gemini-5h, gemini-weekly, argon, 3p-5h, 3p-weekly |
| `test-anti-3` | antigravity | Conta 3 | gemini-5h, gemini-weekly, 3p-5h (0%), 3p-weekly |

- Antigravity usa `kind = group` em todos os buckets: cada um é um pool de uma família de modelos e uma janela. Assim Gemini e Claude nunca se misturam, e a conta não tem duas métricas `session` competindo.
- `argon` só aparece em alguns planos (o mapper o descarta se ausente ou desativado). Bucket ausente não vira zero; simplesmente não há linha.
- Os nomes `gemini-pro`, `gemini-flash` e `claude` do kit original não existem no Windows e foram trocados nas três fixtures. `snapshot-stale.json` e `snapshot-invalid.json` derivam da válida com as mesmas mudanças do kit (stale: tudo `stale`, `weekly` do Codex sem `windowId`, `3p-weekly` da `test-anti-3` `unavailable`; invalid: 104% e campo `access_token` proibido).

## Hipótese de windowId
- Nenhum mapper recebe um ID de janela da fonte.
- Hipótese: `windowId = metricId + ":" + resetsAt` em UTC arredondado ao minuto (`session:20261201T1440Z`); `null` quando `resetsAt` é nulo.
- Codex calcula `reset_after_seconds` relativo ao agora, então o horário oscila a cada leitura. Arredondar (ou tolerar alguns minutos) antes de formar o ID, senão cada leitura vira janela nova e repete alertas. A validar com leituras reais em M2.

## Alertas: Windows ≠ Android
- Windows (`MainForm.Notify`): restante 50/40/30/20/10% nas janelas sessão e semanal, com mapa `notified` só em memória (perde-se ao reiniciar).
- Android (API.md): 80% e 95% **usados**, deduplicados por `(host, accountId, metricId, windowId, faixa)` e persistidos.
- São regras independentes: a ponte não exporta nem reaproveita o estado de alertas do Windows.

## Pendências para M2
- Confirmar a estabilidade do `windowId` com leituras reais de Codex e Antigravity.
- Decidir onde guardar o ID do Companion e a seleção de contas compartilhadas no `AppState` (campo novo precisa de padrão para arquivos antigos e de entrada em `AccountStore.Validate`).
