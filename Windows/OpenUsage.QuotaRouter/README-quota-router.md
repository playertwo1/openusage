# OpenUsage Quota Router (MVP, modo sugestão)

MCP local por `stdio` que lê a ponte do OpenUsage Windows (`127.0.0.1:18736`) e sugere **qual instância do T3**
(Claude Code, Antigravity ou Codex) tem mais margem nas janelas de 5h e semanal. Ferramenta única, somente leitura:
`quota_suggest_target`. **Não delega, não recebe o prompt da tarefa e não troca conta de sessão nenhuma.**

## Regra de escolha

1. **Aptidão primeiro:** só contas do provedor pedido (`claude` = Claude Code nativo, `antigravity` = Antigravity, `codex` = Codex),
   mapeadas manualmente, com a instância presente no catálogo do T3 (`orchestrator_capabilities`), com o mesmo
   `driverKind` e o modelo habilitado. Claude nativo e Claude via Antigravity não se substituem, nem GPT do Codex e GPT via Antigravity.
2. **Par de janelas por modelo:** Claude → `session` + `weekly`; Antigravity `gemini-*` → `gemini-5h` + `gemini-weekly`;
   Antigravity `claude-*`/`gpt-*` → `3p-5h` + `3p-weekly`; Codex `gpt-*` → `session` + `weekly` da conta Codex. Orquestradores/Argon não têm janela validada: sem recomendação.
   Uma cota nunca substitui outra.
3. **Leitura válida:** `status=current`, percentual presente, `observedAt` com no máximo `maxAgeMinutes` (padrão 10)
   de idade real da métrica (não do `generatedAt`), e nenhuma renovação (`resetsAt`) passada sem leitura nova.
   Ausência é desconhecido, nunca 0% ou 100%.
4. **Reserva:** `reservePercent` (padrão 10) restantes nas **duas** janelas. Nas últimas `reserveReleaseHours` (padrão 6; 0 desliga) antes de o
   semanal renovar, a reserva semanal é liberada, porque o que sobra se perde; a da 5h continua valendo.
5. **Esgotar antes de renovar (`drain`):** contas cujo semanal renova em até `drainHorizonHours` (padrão 48; 0 desliga)
   vêm primeiro, a de renovação mais próxima antes, porque o saldo que sobra na renovação se perde. Em tarefa longa
   a conta também precisa de `drainMin5hPercent` (padrão 25) na janela de 5h. Cada candidata traz `weeklyResetsAt`,
   `hoursToWeeklyReset` e `drain`; o motivo de rejeição por reserva diz quando o semanal renova.
6. **Pontuação:** curta `2×5h + semanal`; longa `5h + 2×semanal`. Desempate: semanal, 5h, `providerInstanceId`.

Porcentagem restante não estima o custo da tarefa; é só a margem da janela.

## Setup

```powershell
dotnet build Windows/OpenUsage.QuotaRouter -c Release
```

1. Copie `router.example.json` para `%LOCALAPPDATA%\OpenUsage.QuotaRouter\router.json` e preencha o mapa
   `accountId` (ID opaco do snapshot) → `providerInstanceId` (do T3), com `provider` e `environment`.
   Não deduza pelo rótulo “Conta N”, e-mail ou ordem: confira no app quais contas estão compartilhadas.
   Duplicatas (mesma conta, mesma instância, mesmo alias) bloqueiam qualquer recomendação.
2. Pareamento dedicado (não reaproveita o token do celular):
   no OpenUsage, Settings → Android Companion → gerar código; no terminal **deste notebook**:
   `OpenUsage.QuotaRouter.exe pair`. O token vai para o Credential Manager do Windows
   (`openusage:quota-router`), nunca para arquivo, log ou Git.
   Sem console interativo: `pair --code-file F` (o arquivo é lido uma vez; apague-o depois).
3. `OpenUsage.QuotaRouter.exe accounts` lista IDs opacos, provedor e % livre de cada janela (sem rótulos,
   e-mails ou tokens), para você conferir com o app e preencher o mapa.
4. Publique em local estável (`dotnet publish -c Release -o %LOCALAPPDATA%\OpenUsage.QuotaRouter\bin`) e registre
   no T3 como servidor MCP do ambiente (todos os agentes) ou de um projeto: comando `...\OpenUsage.QuotaRouter.exe`,
   argumento `mcp`. Fallback sem T3: `OpenUsage.QuotaRouter.exe suggest --provider claude --model claude-sonnet-5-5 --profile short`.
5. Orientação aos agentes: um bloco `openusage-quota-router` em `~/.claude/CLAUDE.md`, `~/.gemini/GEMINI.md`
   e `~/.codex/AGENTS.md` manda consultar a ferramenta antes de `delegate_task`. É orientação, não trava.
6. Skill `subagente-por-cota` (passo a passo para o agente): está em `skills/subagente-por-cota/SKILL.md`.
   Instale para todos os agentes copiando para `~/.agents/skills/subagente-por-cota` e criando junções em
   `~/.claude/skills`, `~/.codex/skills`, `~/.gemini/skills` e `~/.gemini/antigravity/skills`:

   ```powershell
   $src = "$HOME\.agents\skills\subagente-por-cota"
   New-Item -ItemType Directory -Force $src | Out-Null
   Copy-Item Windows\OpenUsage.QuotaRouter\skills\subagente-por-cota\SKILL.md $src
   foreach ($d in "$HOME\.claude\skills","$HOME\.codex\skills","$HOME\.gemini\skills","$HOME\.gemini\antigravity\skills") {
     $t = Join-Path $d 'subagente-por-cota'
     if (-not (Test-Path $t)) { New-Item -ItemType Junction -Path $t -Target $src | Out-Null }
   }
   ```

Uso pelo agente-orquestrador: chamar `orchestrator_capabilities`, depois `quota_suggest_target` com
`availableInstances` = o array `providers`. Uma instrução de prompt ou skill para consultar a ferramenta
**orienta** o agente; não garante a consulta. Não há roteamento automático global.

## Ligar e desligar quando quiser

Três níveis, do mais leve ao mais forte:

| O quê | Como | Efeito |
|---|---|---|
| Pausar a escolha pela cota | `OpenUsage.QuotaRouter.exe off` (volta com `on`; veja com `status`) | Vale na próxima chamada, sem reiniciar o T3. A ferramenta responde `router_off` e os agentes delegam normalmente. |
| Desvincular do T3 | T3 → Settings → MCP servers → desativar `openusage-quota-router`, ou peça a um agente do T3: "desative o MCP openusage-quota-router" (`t3_mcp_server_update` com `enabled: false`) | Sessões novas não veem a ferramenta. Religar: `enabled: true`. |
| Vincular de novo do zero | Peça a um agente do T3: "registre o MCP openusage-quota-router: comando `%LOCALAPPDATA%\OpenUsage.QuotaRouter\bin\OpenUsage.QuotaRouter.exe`, argumento `mcp`" | Recria o registro no ambiente. |

## Desligar de vez e revogar

- Desligar: desative ou remova o servidor no T3 (tabela acima).
- Revogar: `OpenUsage.QuotaRouter.exe unpair` apaga o token local; revogue também o dispositivo
  (ID em `pairedDeviceId`) no OpenUsage, Settings → Android Companion. Desligar a ponte no app corta todo acesso.

## Testes

`dotnet run --project Windows/OpenUsage.QuotaRouter.Tests` — 21 cenários sintéticos (2 Claude + 3 Antigravity + Codex),
incluindo contrato com o `CompanionBridgeServer` real (pareamento, snapshot, revogação 401), e o MCP pelo executável.
Testes de modo fixture: `mcp --snapshot-file F --now ISO` (`--now` só vale com fixture).

## Fora do MVP

Delegação automática, alteração do T3 upstream, proxy de autenticação, troca de conta em sessão existente,
painel novo. A janela `sonnet` do Claude ainda não é usada como trava (não validada).
