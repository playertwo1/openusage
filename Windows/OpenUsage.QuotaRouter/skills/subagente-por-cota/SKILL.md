---
name: subagente-por-cota
description: Use SEMPRE antes de criar um subagente no T3 (delegate_task) para Claude Code ou Antigravity, inclusive quando o pedido só diz "delegue", "use um subagente", "mande para outro agente" ou "rode em paralelo". Consulta o MCP openusage-quota-router e escolhe a instância com mais saldo nas janelas de 5h e semanal. Não use quando o usuário já nomeou a instância exata ou para subagentes nativos que não passam por delegate_task.
---

# Subagente pela cota (OpenUsage → T3)

Objetivo: todo subagente Claude ou Antigravity vai para a instância com mais disponibilidade, segundo o
OpenUsage local. A ferramenta só sugere; quem delega é você.

## Passos

1. **Ache as ferramentas.** Se `quota_suggest_target` (servidor `openusage-quota-router`) ou
   `orchestrator_capabilities` / `delegate_task` (servidor `t3-code`) não estiverem carregadas, carregue com
   ToolSearch: `select:mcp__openusage-quota-router__quota_suggest_target,mcp__t3-code__orchestrator_capabilities,mcp__t3-code__delegate_task`.
   Se `quota_suggest_target` não existir na sessão, diga em uma linha que o roteador não está ligado ao T3 e
   delegue normalmente.
2. **Defina provedor e modelo pela tarefa.** `claude` = Claude Code nativo; `antigravity` = Antigravity
   (Gemini ou Claude/GPT via Antigravity). Use o modelo pedido; se nenhum foi pedido, o que você usaria
   normalmente. Não troque Claude nativo por Claude via Antigravity (nem o contrário) sem o usuário pedir.
3. **Perfil.** `short` para tarefa curta (pesa a janela de 5h); `long` para tarefa longa ou várias horas
   (pesa a semanal).
4. **Catálogo.** Chame `orchestrator_capabilities` e guarde o array `providers`.
5. **Consulte.** `quota_suggest_target` com `provider`, `model`, `profile` e `availableInstances` = `providers`.
   Para vários subagentes em paralelo, consulte antes de cada um.
6. **Delegue.**
   - `recommendation` presente → `delegate_task` com `target.providerInstanceId` = `recommendation.providerInstanceId`
     e `target.model` = o mesmo modelo. Mantenha escopo, isolamento e permissões que você já usaria.
     Diga ao usuário em uma linha: instância escolhida + `reason`.
   - `noRecommendation.code == "router_off"` → o usuário desligou o roteador: delegue normalmente.
   - Outro `noRecommendation` (ponte fora, sem mapa, todas abaixo da reserva, modelo sem janela) → não use o
     padrão em silêncio. Mostre o `reason` e pergunte qual instância usar, ou use a que o usuário pediu.
7. **Confirme.** Depois de delegar, confira que o filho abriu na instância escolhida (`providerInstanceId` do
   resultado ou `t3_thread_read`). Se o disparo falhar ou ficar incerto, não relance em outra conta sem perguntar.

## Regras

- Pedido explícito do usuário por instância ou modelo prevalece sobre a cota.
- Porcentagem restante não estima o custo da tarefa.
- Nunca passe o prompt da tarefa para `quota_suggest_target`.
- Ligar/desligar: `%LOCALAPPDATA%\OpenUsage.QuotaRouter\bin\OpenUsage.QuotaRouter.exe on|off|status`.
