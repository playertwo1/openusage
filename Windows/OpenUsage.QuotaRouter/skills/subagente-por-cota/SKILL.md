---
name: subagente-por-cota
description: Use SEMPRE antes de criar um subagente no T3 (delegate_task) para Claude Code, Antigravity ou Codex, inclusive quando o pedido só diz "delegue", "use um subagente", "mande para outro agente" ou "rode em paralelo". Também antes de um subagente nativo (Agent) quando a conta da sessão pode estar baixa. Consulta o MCP openusage-quota-router e escolhe a instância com mais saldo nas janelas de 5h e semanal, priorizando a conta cujo semanal renova primeiro para não perder saldo. Não use quando o usuário já nomeou a instância exata.
---

# Subagente pela cota (OpenUsage → T3)

Objetivo: todo subagente Claude, Antigravity ou Codex vai para a instância certa segundo o OpenUsage local:
primeiro a que vai **perder** saldo semanal se não usar (renova logo), depois a com mais disponibilidade.
A ferramenta só sugere; quem delega é você.

## Como o roteador escolhe

1. **Aptidão:** mesmo provedor, instância mapeada, modelo habilitado.
2. **Reserva:** 5h e semanal acima de `reservePercent` (10%). Abaixo disso, a conta fica em `rejected`, e o
   motivo já diz quando o semanal renova (`semanal renova em 15h`). Exceção: nas últimas
   `reserveReleaseHours` (6h) antes da renovação, a reserva **semanal** é liberada (o que sobra se perde de
   qualquer jeito); a da 5h continua valendo e semanal zerado continua fora.
3. **Esgotar antes de renovar (`drain`):** se o semanal de uma conta renova dentro de `drainHorizonHours`
   (48h), ela vai na frente, a que renova primeiro antes (prazo mais curto primeiro). Saldo semanal que sobra
   na renovação é perdido; o de uma conta que renova em 5 dias continua lá. Em tarefa `long`, a conta só entra
   em `drain` se tiver pelo menos `drainMin5hPercent` (25%) na janela de 5h, para o filho não travar no meio.
4. **Pontuação:** entre as demais (ou para desempatar), `short` = 2×5h + semanal; `long` = 5h + 2×semanal.

Cada candidata traz `weeklyResetsAt`, `hoursToWeeklyReset` e `drain`. Você não recalcula nada: siga a ordem
de `recommendation` e `alternatives`.

## Passos

1. **Carregue as ferramentas.** Se faltarem, use ToolSearch:
   `select:mcp__openusage-quota-router__quota_suggest_target,mcp__t3-code__orchestrator_capabilities,mcp__t3-code__delegate_task`.
   Se `quota_suggest_target` não existir na sessão, diga em uma linha que o roteador não está ligado ao T3 e
   delegue normalmente.
2. **Provedor e modelo.** `claude` = Claude Code nativo; `antigravity` = Antigravity (Gemini, ou Claude/GPT
   via Antigravity); `codex` = Codex (modelos `gpt-*`). Se o usuário pediu um modelo, use esse. Se não pediu,
   comece no **degrau mais barato** da escada abaixo. Não troque Claude nativo por Claude via Antigravity, nem
   GPT do Codex por GPT via Antigravity (nem o contrário), sem o usuário pedir.
3. **Perfil.**
   - `short` (pesa 5h): revisão, pesquisa, correção pontual, uma tarefa que cabe em menos de ~30 min.
   - `long` (pesa semanal): implementar uma fase ou feature, refatoração ampla, build em worktree, qualquer
     tarefa de horas ou que o filho vá conduzir sozinho por muitos turnos.
   - Na dúvida, `long`: errar para o lado da semanal protege a conta que já está apertada.
4. **Catálogo.** Chame `orchestrator_capabilities` uma vez por thread e guarde `providers` e
   `inheritedProviderInstanceId` (a instância desta sessão).
5. **Consulte.** `quota_suggest_target` com `provider`, `model`, `profile` e `availableInstances` = `providers`.
   Nunca passe o prompt da tarefa.
6. **Delegue.**
   - `recommendation` presente → `delegate_task` com `target.providerInstanceId` =
     `recommendation.providerInstanceId` e o mesmo modelo. Mantenha escopo, isolamento e permissões.
     Diga ao usuário em uma linha, por exemplo:
     `Subagente em claude-rafa (claudeAgent): 5h 98%, semanal 39%. fael ficou de fora (5h 6%, abaixo da reserva).`
     Se `drain` for `true`, diga isso:
     `Subagente em claude-fael: semanal renova em 28h com 41% sobrando, esgotando antes que se perca.`
   - `noRecommendation` → siga a tabela abaixo.
7. **Confirme.** Confira que o filho abriu na instância escolhida (`providerInstanceId` do resultado ou
   `t3_thread_read`). Se o disparo falhar ou ficar incerto, não relance em outra conta sem perguntar.

## Escada de custo: comece barato, suba só se a auditoria reprovar

Todo subagente começa no degrau 1. Primeiro sobe o esforço; só troca de modelo depois do esforço `high`.

| Degrau | Claude (`effort`) | Antigravity / Gemini (`thought_level`) | Codex (`reasoningEffort`) |
|---|---|---|---|
| 1 | `claude-haiku-5-5`, medium | `gemini-4-hydrogen`, medium | `gpt-6-luna`, medium |
| 2 | `claude-haiku-5-5`, high | `gemini-4-hydrogen`, high | `gpt-6-luna`, high |
| 3 | `claude-sonnet-5-5`, medium | `gemini-4-neon`, medium | `gpt-6.2-sol`, medium |
| 4 | `claude-sonnet-5-5`, high | `gemini-4-neon`, high | `gpt-6.2-sol`, high |
| 5 | `claude-opus-5-5`, medium | `gemini-4-carbon`, medium | — (topo: pergunte) |
| 6 | `claude-opus-5-5`, high | `gemini-4-carbon`, high | — |

- Codex: consulte o roteador como os outros (`provider: codex`). Hoje há uma conta só, então a consulta serve
  para não delegar a uma conta abaixo da reserva. Mantenha `serviceTier: default`.
- Nunca passe de `high`. Fable, `xhigh`, `max`, `ultrathink` e `ultracode` só com pedido do usuário.
- No `Agent` nativo, a mesma escada vale com `model` (`haiku`, `sonnet`, `opus`) e `effort`.
- Se você já sabe que a tarefa está acima do degrau 1 (ex.: arquitetura delicada, bug que já derrubou um
  degrau antes nesta thread), pode começar mais alto. Diga em uma linha por quê.

**Auditoria e escalada.** Quando o filho entregar, audite você mesmo o resultado contra os critérios de aceite
do brief (testes, diff, o que foi pedido). Se reprovar:

1. Suba **um** degrau. Ao trocar de modelo, consulte `quota_suggest_target` de novo com o novo modelo.
2. Mande ao novo filho só o brief original, o que falhou na auditoria (achados objetivos, com arquivo e linha)
   e o estado atual (o diff ou a branch). Não mande a conversa inteira do filho anterior.
3. Depois de 2 escaladas reprovadas, pare e pergunte ao usuário antes de subir mais.

Aviso ao usuário a cada escalada, em uma linha: `Hydrogen/medium reprovou (teste X falha). Subindo para Hydrogen/high.`

## Contexto mínimo para o filho

Cada token do brief é gasto de novo pelo filho. Mande só o necessário para aquela tarefa:

- **Objetivo** em 1–3 frases e **critério de aceite** verificável (comando de teste, comportamento esperado).
- **Caminhos exatos** dos arquivos que ele precisa ler ou mudar, com linhas quando souber. Ele lê sozinho;
  não cole o conteúdo de arquivos no brief.
- **Restrições** que ele não descobriria sozinho (o que não mexer, convenção do projeto, decisão já tomada).
- Trechos curtos só quando forem a informação em si (uma mensagem de erro, uma assinatura de função).

Não faça:

- "Explore o repositório", "leia a documentação", ou listas de dezenas de arquivos e documentos "para contexto".
- Colar specs, roadmaps, logs inteiros ou o histórico desta conversa.
- Passar a mesma pesquisa que você já fez: mande a conclusão, não o material bruto.

Se o filho precisar de algo que não estava no brief, ele pergunta ou lê o arquivo indicado. Brief curto que
falha barato é melhor que brief enorme que acerta caro.

## Vários subagentes em paralelo

A leitura de cota não muda entre consultas seguidas (`observedAt` é o mesmo), então consultar antes de cada
filho manda todos para a mesma conta. Em vez disso:

1. Consulte **uma vez** por grupo (mesmo provedor, modelo e perfil).
2. Candidatas = `recommendation` + toda `alternative` com `drain: true` + as `alternatives` cuja `score`
   esteja a até 15% da recomendada.
3. Distribua os filhos em rodízio entre as candidatas, começando pela recomendada. Se a recomendada é `drain`,
   mande a ela os filhos `long` (são os que mais gastam semanal) e espalhe os `short`.
4. Se houver só uma candidata e mais de 3 filhos `long`, avise que todos vão para a mesma conta.

## Subagente nativo (Agent) e a conta da sessão

O `Agent` nativo gasta a cota da instância desta sessão (`inheritedProviderInstanceId`). Antes de criar um
subagente nativo Claude, se você ainda não consultou nesta thread ou se a última leitura tem mais de 10 min:

- Consulte (`provider: claude`, o modelo do filho, o perfil da tarefa).
- Se a instância da sessão estiver em `rejected` (abaixo da reserva), não use o `Agent` nativo: use
  `delegate_task` para a instância recomendada, com o mesmo modelo, e diga em uma linha que a conta da sessão
  está abaixo da reserva.
- Caso contrário, siga com o `Agent` nativo normalmente.

## Quando não há recomendação

| `code` | O que fazer |
|---|---|
| `router_off` | O usuário desligou o roteador: delegue normalmente. |
| `no_candidates` | Todas abaixo da reserva ou sem janela para o modelo. Mostre o `reason` e `rejected` e pergunte qual instância usar. |
| `bridge_error` com "coletando a primeira leitura" | Tente de novo uma vez; se repetir, trate como ponte fora. |
| `bridge_error`, `bridge_unauthorized` | O app OpenUsage está fechado, com a ponte desligada ou o pareamento expirou. Mostre o `reason` e pergunte. |
| `not_paired` | Diga que é preciso rodar `OpenUsage.QuotaRouter.exe pair` e pergunte qual instância usar agora. |
| `no_mapping`, `map_invalid`, `config_missing`, `config_invalid` | Problema no `router.json`. Mostre o `reason` e pergunte. |
| `profile_invalid`, `argument_missing`, `quota_group_unknown`, `provider_unsupported` | O erro foi seu: corrija os argumentos e consulte de novo. |

Para qualquer código que não seja `router_off`, não delegue em silêncio para a instância padrão.

## Regras

- Pedido explícito do usuário por instância ou modelo prevalece sobre a cota.
- A porcentagem restante não estima o custo da tarefa.
- `drain` não fura a reserva da 5h. A semanal só é liberada nas últimas 6h antes da renovação; aí o `reason`
  diz "reserva semanal liberada perto da renovação". Avise o usuário em uma linha, porque essa conta pode
  ficar sem saldo para o uso direto dele até renovar.
- Em `no_candidates`, os motivos em `rejected` dizem quando cada semanal volta; use isso ao perguntar ao
  usuário (ex.: "as 3 Antigravity voltam em ~15h").
- Config: `%LOCALAPPDATA%\OpenUsage.QuotaRouter\router.json` (reserva, idade máxima da leitura,
  `drainHorizonHours` (0 desliga o `drain`), `drainMin5hPercent`, `reserveReleaseHours` (0 mantém a reserva
  sempre), mapa de contas).
- Ligar, desligar ou ver o estado: `%LOCALAPPDATA%\OpenUsage.QuotaRouter\bin\OpenUsage.QuotaRouter.exe on|off|status`.
