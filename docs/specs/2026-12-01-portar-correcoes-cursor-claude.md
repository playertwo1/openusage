# Spec: portar correções de Extra Usage do Cursor e de reset grants do Claude

**Status:** especificação apenas. Este PR não implementa nada. A implementação fica para outro responsável.

**Repositório:** `playertwo1/openusage` (fork de `robinebers/openusage`), edição Windows 0.2.2, usada como widget de uso no desktop.

**Pedido aprovado (1/12/2026):** «Sim, abrir PR com spec no openusage para portar as correções do Cursor e do Claude».

**Fora de escopo:** sincronizar o fork inteiro com os 241 commits do original. Não mesclar `upstream/main`. Não abrir PR nem issue no repositório `robinebers/openusage`. Não implementar a interface «Use» dos resets do Claude no macOS, que a edição Windows ainda não tem.

---

## 1. Contexto

O fork está **18 commits à frente** e **241 atrás** de `robinebers/openusage`.

| Ref | SHA | Data (America/Sao_Paulo) |
| --- | --- | --- |
| Ponto de divergência (`merge-base`) | `7129ab29aa5ff31bae93f86f13aff497c6bd5e0a` | 28/10/2026 09:35 |
| `origin/main` (fork) | `308f1ed46484a2c7b3afb13635b00383742a9a91` | 29/11/2026 18:14 |
| `upstream/main` (quando esta spec foi escrita) | `53f70b396698656cb5e1e3f59c40d1b86d6b5296` | 20/11/2026 03:30 |

Comparação: https://github.com/playertwo1/openusage/compare/main...robinebers:main

Os 18 commits próprios do fork criam e evoluem a edição Windows em C# (`Windows/OpenUsage.Windows/**`), com testes, workflow, README e um acréscimo de três linhas no topo de `docs/architecture.md` apontando para `docs/windows.md`. Os arquivos Swift que os quatro PRs do original alteram (mapeadores e runtimes de Cursor e Claude, changelog, `docs/providers.md`, `docs/refreshing.md`) estão **idênticos** ao ponto de divergência no fork, com a única exceção de `docs/architecture.md`.

Isso não significa que um `cherry-pick` dos PRs vá aplicar limpo. Os quatro PRs foram escritos **216 a 234 commits depois** do ponto de divergência, sobre um código Swift que já tinha mudado bastante. Os conflitos observados (seção 4) vêm dessa deriva do original, não das 18 commits Windows.

Mais importante: o widget que o Rafael usa é a aplicação C# em `Windows/`. Aplicar os patches Swift no mesmo repositório **não corrige** o comportamento no Windows. A implementação deve **portar a lógica** para o C#, usando os PRs do original como especificação de comportamento e de testes.

---

## 2. O que portar

Quatro PRs já mesclados no original, nesta ordem sugerida.

### 2.1 Cursor #1661 — Extra Usage lê o gasto do mesmo orçamento que o limite

- **PR:** https://github.com/robinebers/openusage/pull/1661
- **Título:** fix(cursor): read Extra Usage spend from the same budget as its limit
- **Mesclado em:** 11/11/2026 01:24 (America/Sao_Paulo), commit de merge/rebase `b3f6e7920d54318b4fb02ccd08d878abaea139e5`
- **Commits do branch:**
  - `0015447436fe1f947460090aca01c507a734e5db` — lê o gasto do mesmo orçamento que o limite
  - `cced85260fcaf181566ceab9a69769f202182677` — mantém `totalSpend` numa cota pessoal e escolhe o orçamento uma vez

**O que corrige.** `spendLimitUsage` pode trazer na mesma resposta uma cota pessoal (`individualLimit`, `individualUsed`, `individualRemaining`) e o pool do time (`pooledLimit`, `pooledUsed`, `pooledRemaining`). O original (e o Windows hoje) preferia a cota pessoal no **limite**, mas pegava o primeiro valor acima de zero entre `individualUsed`, `pooledUsed` e `totalSpend` no **gasto**. Um membro que gastou US$ 0 de uma cota de US$ 100 lia os US$ 120 do pool do time («US$ 120 de US$ 100»). No sentido inverso, Team Spend podia ler o gasto de um membro contra o pool.

**Regra a portar** (escolher o orçamento uma vez, como tripla limite / campos de gasto / campo de restante):

1. Se houver `individualLimit`: limite = cota pessoal; gasto = `individualUsed`; incluir `totalSpend` **somente** quando não houver sinal de gasto do time (nem formato de time, nem `pooledUsed` > 0); restante = `individualRemaining`.
2. Senão, se `pooledLimit` > 0: limite = `pooledLimit`; gasto = `pooledUsed`; restante = `pooledRemaining`.
3. Sem limite: qualquer figura reportada, como hoje.
4. Se nenhum gasto reportado for > 0, inferir `limite − restante` **do mesmo orçamento**. Um restante ausente não conta o limite inteiro como gasto.
5. Caso mantido de propósito (#723 do original): cota pessoal sem sinal de time, com `individualUsed: 0` e `totalSpend: 1200`, continua lendo US$ 12.

No original a linha se chama «On-demand» e, no pool do time, ganha o título «Team Spend». No Windows a linha já se chama **Extra Usage**. Manter esse rótulo. Não é necessário inventar o título «Team Spend» nesta tarefa, desde que o par gasto/limite esteja certo.

**Arquivos tocados no original:**

- `Sources/OpenUsage/Providers/Cursor/CursorUsageMapper.swift`
- `Tests/OpenUsageTests/CursorTeamPoolTests.swift`
- `CHANGELOG.md`

**Onde portar no Windows:**

- `Windows/OpenUsage.Windows/UsageMappers.Cursor.cs`, linhas 41–48 — o bug está **literalmente** reproduzido:

```csharp
var spendCap = F(spendLimit, "individualLimit").Number() ?? F(spendLimit, "pooledLimit").Number() ?? 0;
var remaining = F(spendLimit, "individualRemaining").Number() ?? F(spendLimit, "pooledRemaining").Number() ?? 0;
var reported = new[] { F(spendLimit, "individualUsed").Number(), F(spendLimit, "pooledUsed").Number(), F(spendLimit, "totalSpend").Number() };
var spend = reported.FirstOrDefault(x => x > 0) ?? (inferred > 0 ? inferred : reported.FirstOrDefault() ?? 0);
```

- Testes novos em `Windows/OpenUsage.Windows.Tests/UsageChecks.cs`, espelhando `testExtraUsageReadsItsSpendFromTheSameBudgetAsItsLimit`.
- O teste atual com `individualLimit: 10000` e `individualRemaining: 9000` (gasto inferido de US$ 10) **precisa continuar passando**.

### 2.2 Cursor #1693 — contas unificadas (Cursor + X + Grok) como no painel

- **PR:** https://github.com/robinebers/openusage/pull/1693
- **Título:** fix(cursor): read unified accounts the way Cursor's dashboard does
- **Mesclado em:** 15/11/2026 06:19 (America/Sao_Paulo), commit de merge/rebase `1bfd3175245d85795229826c00ebe136ef536db0`
- **Commit do branch:** `b14c0b72bd63f05c22bb48c1bf9ce9f22f27a83b`

**O que corrige.** Uma conta unificada (`isMerged: true` em `GetPlanInfo`) tem um único pool semanal incluído. O painel do Cursor, nesses casos, mostra:

- **Total Usage** só desse pool; **sem** as linhas Cursor Models, Other Models e Grok Bot.
- **Credits** = saldo do cartão Credits do painel, via `POST https://api2.cursor.sh/aiserver.v1.DashboardService/GetComplatCreditBalance`, campo `usdRemainingCents` (em centavos). O original deixa de chamar `GetCreditGrantsBalance` e o Stripe nessas contas.
- **Extra Usage** = Additional usage do painel, via `GET https://cursor.com/api/dashboard/v2/usage-status?scope=user`: o gasto do mês além do pool, pago com créditos. Sem limite mensal, mostra só o valor (mesmo US$ 0). Com limite, mostra gasto contra o limite e a data de reset. Esconde quando `additionalUsageOff` é verdadeiro, quando `availability` não é `available`, ou quando `limitCents` é 0.

Contas não unificadas continuam no caminho atual (incluindo a regra do #1661). Não chamar os dois endpoints novos nessas contas.

**Arquivos tocados no original:**

- `Sources/OpenUsage/Providers/AccountProviderRuntime.swift` (`cursorMergedRead`)
- `Sources/OpenUsage/Providers/Cursor/AccountProviderRuntime+CursorUsage.swift`
- `Sources/OpenUsage/Providers/Cursor/CursorUsageClient.swift` (URLs novas)
- `Sources/OpenUsage/Providers/Cursor/CursorUsageMapper.swift`
- `Tests/OpenUsageTests/CursorUnifiedAccountTests.swift` (arquivo novo)
- `docs/providers.md`

**Onde portar no Windows:**

- `Windows/OpenUsage.Windows/UsageService.cs`, método `Cursor` (hoje em torno das linhas 116–135): ler `isMerged` de `GetPlanInfo` (já buscado de hora em hora); se for verdadeiro, chamar `GetComplatCreditBalance` e `usage-status`, **não** chamar `GetCreditGrantsBalance`, Stripe nem `GetSandUsageStatus` (Grok Bot).
- `Windows/OpenUsage.Windows/UsageMappers.Cursor.cs`: ramo unificado que monta Credits e Extra Usage como acima e retorna sem as linhas de modelos/Grok Bot.
- Testes em `UsageChecks.cs` a partir das fixtures de `CursorUnifiedAccountTests.swift` (shapes do ticket SCO-181 do original). O `UsageService` de teste precisa aceitar os caminhos novos e garantir que eles **não** são chamados numa conta comum.
- Observação: os favoritos padrão do Windows pinam «Cursor Models» e «Other Models» (`Models.cs`). Numa conta unificada essas linhas somem; o Total Usage passa a ser a métrica principal. Não é necessário redesenhar os favoritos nesta tarefa, mas o implementador deve conferir que a UI não quebra quando essas linhas não existem.

### 2.3 Claude #1664 — repetir a leitura de reset grants se falhar antes da primeira resposta

- **PR:** https://github.com/robinebers/openusage/pull/1664
- **Título:** fix(claude): retry a reset-grants read that fails before the first answer
- **Mesclado em:** 11/11/2026 01:27 (America/Sao_Paulo), commit de merge/rebase `cbb3bf744952d11c2cd253e7ddb8f26af3608d01`
- **Commits do branch a considerar:**
  - `573752508b27d3dbb521392a2382ab19876b4d02` — retry se falhar antes da primeira resposta
  - `6540f7842b2682b2ff751fa736fb9a0340d08ab5` — só deixa a leitura «em dívida» quando a falha foi de **conexão** antes da primeira resposta; se a requisição chegou no provedor, vale a hora
  - `8d439bdcf8d8f3bd890ded606b089530f768e3ca` e o merge `cff607c5…` são só limpeza de changelog / rebase — **não** portar

**O que corrige.** Se a primeira leitura de reset grants falha por falta de rede (máquina acordando sem conexão, por exemplo), o cliente não deve esperar uma hora para tentar de novo, nem apagar uma linha já conhecida. Uma falha **depois** de já ter obtido uma resposta, ou uma falha que não é de conexão, continua respeitando o intervalo de uma hora.

**Arquivos tocados no original:**

- `Sources/OpenUsage/Providers/Claude/AccountProviderRuntime+ClaudeResets.swift`
- `Tests/OpenUsageTests/ClaudeRequestCadenceTests.swift`
- `CHANGELOG.md`, `docs/refreshing.md`

**Onde portar no Windows:**

- `Windows/OpenUsage.Windows/UsageService.cs`, método `Hourly` (hoje em torno das linhas 200–202). Hoje, qualquer falha (exceto 429, que é relançado quando `propagateRateLimit` é verdadeiro) grava `(agora, null)` no cache e bloqueia novas tentativas por uma hora. Isso **apaga** grants anteriores e atrasa a primeira leitura bem-sucedida.
- Comportamento pedido: se ainda não houve resposta bem-sucedida **e** o erro foi de conexão (rede, timeout, DNS — não 401/403/429/5xx do provedor), **não** carimbar a hora e tentar de novo na próxima passagem. Nos demais erros, carimbar a hora **mas conservar o corpo anterior**, se houver.
- A edição Windows **não** implementa o botão «Use» dos resets. Portar só a política de cache e de nova tentativa. Não construir a UI de resgate.

### 2.4 Claude #1666 — ler os reset grants junto com o uso e guardar os tipos no cache

- **PR:** https://github.com/robinebers/openusage/pull/1666
- **Título:** fix(claude): read reset grants with usage and keep their kinds in the cache (unproven)
- **Mesclado em:** 11/11/2026 05:20 (America/Sao_Paulo), commit de merge/rebase `647ff1267445783489ce5d0c188f77cfdfc9228e`
- **Commits do branch:**
  - `bea6a4c8c2f630c22d52190b6048af3b24da0cad` — ler grants com o uso e guardar os tipos
  - `e4882b10bdadc72727f5b522cd78a94c47d045bb` — grants fora do modelo compartilhado de uso; uma leitura em voo compartilhada com o Use
  - `58a5fe52684f0c913112c2dcee05f69f1a4146f8` — conservar os grants salvos quando a leitura falha; uma só leitura compartilhada com o Use

O título do PR traz **(unproven)**. Tratar a mudança de cadência com cautela (seção 7).

**O que corrige.**

1. Os reset grants passam a ser lidos **logo depois** da leitura de uso, no máximo uma vez por hora (e, num refresh forçado, se a última leitura tiver mais de 15 minutos). O perfil (`/api/oauth/profile`) permanece na passagem secundária, a meio caminho entre os ciclos de uso.
2. O cache guarda o último status completo (tipos de grant, `resets_left`, `ends_at`, `usable_now`), não só a conta. Uma leitura que falha **conserva** o status salvo.
3. Várias telas ou um eventual «Use» compartilham a leitura já em andamento, em vez de disparar outra.
4. Uma conta que inicia com o hub inacessível preenche os tipos assim que o hub volta.

**Arquivos tocados no original:**

- `Sources/OpenUsage/Models/ProviderSnapshot.swift`
- `Sources/OpenUsage/Providers/AccountProviderRuntime.swift`
- `Sources/OpenUsage/Providers/Claude/AccountProviderRuntime+ClaudeResets.swift`
- `Sources/OpenUsage/Providers/Claude/AccountProviderRuntime+ClaudeUsage.swift`
- `Sources/OpenUsage/Providers/Claude/ClaudeResetGrantStatus.swift`
- `Sources/OpenUsage/Support/AppLog.swift`
- `Tests/OpenUsageTests/CLIProxyHubTunnelTests.swift`
- `Tests/OpenUsageTests/ClaudeRequestCadenceTests.swift`
- `Tests/OpenUsageTests/SignInAgainTests.swift`
- `docs/architecture.md`, `docs/providers.md`, `docs/refreshing.md`, `CHANGELOG.md`

**Onde portar no Windows:**

- `Windows/OpenUsage.Windows/UsageService.cs`:
  - `Claude`: depois do uso, se os grants estiverem vencidos (1 hora, ou 15 minutos num refresh forçado), lê-los na mesma passagem. Continuar usando o cache se ainda for válido.
  - `RefreshSecondaryAsync`: **deixar de** ler grants; permanecer só com o perfil. Atualizar o comentário da linha 56 («a grants read in the same burst triggers 429»), que descreve a premissa antiga.
  - Compartilhar uma leitura em andamento por conta, se uso e secundário puderem coincidir.
- `Windows/OpenUsage.Windows/UsageMappers.cs` (`Claude`): a linha **Limit Resets** continua sendo a soma dos `resets_left` vigentes; o cache deve reter o JSON/status completo para não perder a conta (nem os tipos) quando a próxima leitura falhar.
- Teste em `UsageChecks.cs` linha 146: hoje afirma `Claude secondary reads must not share the usage burst` e verifica que `/api/oauth/profile` não entra no `FetchAsync`. Depois do porte, **o perfil continua fora** do burst de uso; `/api/oauth/usage?cedar_ember=1&skip_spend=1` **pode** aparecer no `FetchAsync`, no máximo uma vez por hora. Ajustar o teste, não apagá-lo sem equivalente.
- Não portar `CLIProxyHubTunnelTests` / `SignInAgainTests` (arquivos Swift que **não existem** no fork; foram criados depois do ponto de divergência). A edição Windows não espelha hub CLIProxyAPI nem o fluxo «Use».

O #1666 incorpora e amplia o #1664. Implementar os dois juntos na camada de cache/cadência, com o #1666 mandando na hora de ler e o #1664 mandando na política de retry da primeira falha de conexão.

---

## 3. Ordem sugerida (porte manual, não cherry-pick)

1. **#1661** — mudança isolada no mapeador Cursor. Sem endpoint novo. Desbloqueia o caso Extra Usage/time que o Rafael pode estar vendo agora.
2. **#1693** — em seguida, porque o ramo unificado retorna cedo e não deve reaplicar a lógica de `spendLimitUsage` do #1661; as contas comuns continuam no caminho do #1661.
3. **#1664 e #1666 juntos** — mesma área (`Hourly` / `Claude` / `RefreshSecondaryAsync`). Fazer o #1664 isolado no Swift e depois o #1666 só aumentaria retrabalho.

**Não usar cherry-pick dos commits Swift como caminho de implementação** para o widget Windows: esses commits não alteram `Windows/`. Cherry-pick também conflita no tree Swift (seção 4). Se, além do Windows, alguém quiser atualizar a biblioteca Swift do fork, isso é trabalho à parte e manual; não é desta tarefa e não justifica um sync completo.

---

## 4. Avaliação de conflitos com as 18 commits do fork

Verificado em 1/12/2026 sobre `origin/main` (`308f1ed4`), tentando `git cherry-pick` de cada commit de correção (não do merge commit).

Interseção de caminhos entre os quatro PRs e as 18 commits do fork: **somente** `docs/architecture.md` (o fork adicionou três linhas no topo apontando para `docs/windows.md`; o #1666 muda um parágrafo sobre `refreshHourlyReads` mais abaixo). Todos os `.swift` listados nos PRs estão idênticos ao merge-base no fork.

Mesmo assim o cherry-pick **não aplica limpo**, porque cada PR foi escrito 216–234 commits depois do merge-base:

| PR | Resultado do cherry-pick no fork | Como resolver se alguém insistir no Swift |
| --- | --- | --- |
| #1661 (`00154474`) | Conflito em `CHANGELOG.md` e `CursorUsageMapper.swift`. Os testes de `CursorTeamPoolTests.swift` entraram no auto-merge. | Não cherry-pickar. Portar a função `onDemandSpendCents` / escolha do orçamento no C#. O changelog do original não é o da edição Windows; se houver nota, ela vai em `Windows/CHANGELOG.md`. |
| #1693 (`b14c0b72`) | Conflito em `AccountProviderRuntime.swift`, `AccountProviderRuntime+CursorUsage.swift`, `CursorUsageMapper.swift`, `docs/providers.md`. `CursorUsageClient.swift` e o arquivo novo de testes auto-mergiram. | Portar endpoints + ramo `isMerged` no C#. Não tentar resolver o runtime Swift antigo (216+ commits atrás) linha a linha. |
| #1664 (`57375250`) | O Swift `AccountProviderRuntime+ClaudeResets.swift` e os testes auto-mergiram. Conflito só em `CHANGELOG.md` e `docs/refreshing.md`. | É o único cujo patch Swift quase aplica. Ainda assim o alvo da tarefa é o `Hourly` em C#. Se o Swift for tocado, resolver changelog/docs na mão e lembrar que o #1666 mexe de novo no mesmo arquivo. |
| #1666 (`bea6a4c8`) | Conflito em 13 caminhos, inclusive `ProviderSnapshot.swift`, os dois runtimes Claude, `AccountProviderRuntime.swift`, `AppLog.swift`, `ProviderRuntime.swift`, os três docs, `CHANGELOG.md`, `ClaudeRequestCadenceTests.swift`, e **modify/delete** de `CLIProxyHubTunnelTests.swift` e `SignInAgainTests.swift` (não existem no fork; nasceram depois, em `#1535` e no suporte a hub). | Não cherry-pickar. Portar só cadência e cache no C#. Não recriar os testes Swift de hub. Em `docs/architecture.md`, se for documentado, preservar o parágrafo Windows do topo e, se a frase da cadência for atualizada, falar da edição Windows (`RefreshSecondaryAsync` / timer de 150 s), não do atalho ⌘R do macOS. |

Conclusão: as 18 commits próprias não se sobrepõem à lógica dos quatro PRs. O obstáculo é a deriva de 241 commits do original e o fato de a edição Windows ser uma reimplementação em C#. Por isso a recomendação é porte manual no Windows, não cherry-pick nem sync.

---

## 5. Critérios de aceite (comportamento no Windows)

Tudo abaixo é observável no widget Windows (dashboard, mini widget e alertas que leem as mesmas métricas). A biblioteca Swift do repositório pode permanecer como está.

### Cursor, Extra Usage (#1661)

- Membro com cota pessoal de US$ 100, `individualUsed: 0`, pool do time com `pooledUsed` / `totalSpend` de US$ 120: Extra Usage mostra **US$ 0 / US$ 100**, nunca US$ 120 / US$ 100.
- Conta só de pool (`pooledLimit` > 0, sem cota pessoal): Extra Usage usa `pooledUsed` e `pooledLimit`, não o `individualUsed` de um membro.
- Sem gasto reportado > 0: o gasto é `limite − restante` daquele mesmo orçamento.
- Cota pessoal sem sinal de time, `individualUsed: 0`, `totalSpend: 1200`: Extra Usage lê US$ 12.
- O caso já coberto pelo teste atual (US$ 10 / US$ 100 inferidos de `individualLimit` 10000 e `individualRemaining` 9000) continua verde.

### Cursor, conta unificada (#1693)

- `GetPlanInfo` com `isMerged: true`: Total Usage é o pool semanal; não aparecem Cursor Models, Other Models nem Grok Bot.
- Credits vem de `GetComplatCreditBalance` (`usdRemainingCents`). Extra Usage vem de `usage-status` (Additional usage), com as regras de esconder / só valor / valor contra limite da seção 2.2.
- Nessa conta, o cliente **não** chama `GetCreditGrantsBalance`, Stripe nem `GetSandUsageStatus`.
- Conta não unificada: nenhum dos dois endpoints novos é chamado; o restante permanece como no #1661.

### Claude, reset grants (#1664 e #1666)

- Depois da primeira leitura de uso bem-sucedida, a linha Limit Resets aparece nessa mesma passagem (não espera os ~150 s do timer secundário), no máximo uma vez por hora.
- `/api/oauth/profile` continua **fora** do burst de uso; segue no `RefreshSecondaryAsync`.
- Se a primeira leitura de grants falhar por conexão, a próxima passagem tenta de novo (não espera uma hora). Limit Resets, se já existia, permanece.
- Se uma leitura posterior falhar, o status/contagem anterior permanece visível e a hora é respeitada (exceto o caso «primeira resposta + falha de conexão»).
- Refresh forçado só relê grants se a última leitura tiver mais de 15 minutos.
- Não há regressão de 429 sustentado no endpoint de uso por causa da nova cadência. Se isso aparecer, voltar os grants para a passagem secundária, **mantendo** a política de cache do #1664/#1666 (conservar o último status, retry da primeira falha de conexão).

---

## 6. Plano de testes

Rodar a suíte Windows já existente e acrescentar casos. Caminho típico: `Windows/OpenUsage.Windows.Tests` (o script `script/windows.ps1` e o workflow `.github/workflows/windows.yml` já conhecem essa suíte). Não é necessário fazer o app Swift/macOS passar nesta tarefa.

1. **Regressão:** `UsageChecks`, `UiChecks` e demais testes Windows atuais, em especial o Extra Usage inferido de US$ 10 / US$ 100 e o teste de que o perfil do Claude não viaja no burst de uso.
2. **#1661:** quatro casos do `testExtraUsageReadsItsSpendFromTheSameBudgetAsItsLimit` (cota pessoal vs pool, pool vs membro, inferência no mesmo orçamento, `totalSpend` só na cota pessoal sem sinal de time). Valores do original estão em centavos (10000 = US$ 100).
3. **#1693:** fixtures unificadas (`isMerged`, `includedUsagePeriod` semanal, `GetComplatCreditBalance`, `usage-status` com additional usage ligado/desligado, com e sem `limitCents`). Assertir linhas presentes e ausentes, e quais URLs o `UsageService` chamou.
4. **#1664 / #1666:**
   - `FetchAsync` de Claude dispara grants no máximo uma vez; a segunda chamada dentro da hora reutiliza o cache.
   - Perfil continua só no `RefreshSecondaryAsync`, uma vez por hora.
   - Falha de conexão na primeira leitura de grants: a passagem seguinte tenta de novo; uma linha já cacheada não some.
   - Falha depois de uma leitura boa: a linha permanece; não há nova chamada até passar a hora.
   - Dois chamadores simultâneos compartilham uma única requisição de grants.
5. **Manual no Windows** (conta real do Rafael, se o implementador tiver acesso): Cursor time com cota pessoal; Cursor unificado (se houver); Claude com Limit Resets, inclusive depois de interromper a rede e religar.

---

## 7. Riscos

- **429 do Claude.** O #1666 é marcado como unproven e inverte a premissa hoje documentada no próprio código Windows («a grants read in the same burst triggers 429»). Portar a cadência com o fallback da seção 5. Não aumentar a frequência além de uma vez por hora (15 minutos só no refresh forçado).
- **Conta unificada mal detectada.** Se `isMerged` for lido errado, a conta comum perde Credits/Stripe/Grok Bot, ou a unificada continua mostrando linhas que o painel já unificou. Só entrar no ramo novo quando `isMerged == true`.
- **Unidades.** O original trabalha em centavos e converte para dólares nas linhas. O Windows já divide por 100 em Extra Usage e Credits. Não misturar as duas escalas.
- **Alertas de uso baixo.** Os alertas de 50/40/30/20/10% (commits próprios do fork) leem as mesmas métricas. Uma Extra Usage inflada pelo bug do #1661 pode estar disparando alerta indevido; o porte deve corrigir isso, e os testes de limiar (`Windows/OpenUsage.Windows.Tests`) precisam continuar verdes.
- **Não sincronizar o original.** Puxar `upstream/main` traria 241 commits e quase certamente quebraria ou confundiria a edição Windows. Esta tarefa não faz isso.
- **Cherry-pick Swift.** Além de não consertar o widget, o #1666 esbarra em arquivos que o fork nem tem. Não é um atalho.

---

## 8. Fora de escopo (explícito)

- Sync completo com `robinebers/openusage` / fast-forward / merge de `upstream/main`.
- Qualquer PR, issue ou push no repositório original.
- Implementar o botão «Use» / resgate de reset grant do Claude, tipos na UI, ou suporte a hub CLIProxyAPI.
- Portar correções vizinhas do original que não sejam #1661, #1693, #1664 e #1666 (por exemplo, outras das 241 commits: Extra Usage do Cursor no histórico, OpenCode, Devin, etc.).
- Alterar a edição Swift/macOS, o changelog raiz ou os docs do original, salvo se o implementador documentar o comportamento Windows em `Windows/CHANGELOG.md` / `docs/windows.md` como parte da implementação.
- Abrir este trabalho como pronto para merge: a implementação, quando existir, entra em **outro** PR, a partir desta spec.

---

## 9. Referências rápidas

- Compare do fork com o original: https://github.com/playertwo1/openusage/compare/main...robinebers:main
- #1661: https://github.com/robinebers/openusage/pull/1661
- #1693: https://github.com/robinebers/openusage/pull/1693
- #1664: https://github.com/robinebers/openusage/pull/1664
- #1666: https://github.com/robinebers/openusage/pull/1666
