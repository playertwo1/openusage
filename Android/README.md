# OpenUsage Companion · Android (M0/M1)

Protótipo navegável Kotlin + Jetpack Compose do companion Android para o OpenUsage Windows. Opera exclusivamente com fixtures sintéticas locais (`snapshot-valid.json`, `snapshot-stale.json`, `snapshot-empty.json`) — sem rede, sem Tailscale ativo, sem contas reais e sem credenciais de provedores.

## Base M0 e mapeamento Windows → Contrato V1

- **SHA de origem inspecionado:** `be4c297`
- **Coleta, scheduler e projeção no Windows (`Windows/OpenUsage.Windows/`):**
  - `MainForm.cs`: agenda principal de 5 minutos (`Timer`, `statuses: Dictionary<Guid, AccountStatus>`) e execução em bandeja sem processo separado.
  - `UsageService` + `Models.cs`: produz `UsageSnapshot(Plan, IReadOnlyList<Metric>)` por `Account(Guid Id, ProviderKind Kind, string Label, Credential Credential)`.
- **Hipóteses de identidade e janelas para a ponte C# em M2:**
  - `accountId`: ID aleatório opaco persistido por conta compartilhada no host Windows (não expor `Account.Id` interno se atrelado a metadados locais e nunca derivar de e-mail/OAuth).
  - `label`: rótulo público neutro (ex.: `"Conta 1"`, `"Conta 2"`), desacoplado da navegação e deduplicação.
  - `metricId` / `kind`: mapeados por descritor estável (`5h` → `session`, `weekly` → `weekly`, pools separados do Antigravity como `gemini-pro`, `gemini-flash`, `claude` → `group`).
  - `windowId`: derivado apenas de janela verificável ou `ResetsAt` estável com tolerância a pequenos ajustes de relógio; quando incerto, enviar `null` (exibe uso, sem alertar por janela).

## Como compilar e testar

```powershell
.\Android\gradlew.bat -p Android testDebugUnitTest assembleDebug lintDebug
```

Capturas geradas automaticamente pelos testes Robolectric + Roborazzi ficam em `Android/app/screenshots/` (incluindo viewport Galaxy S25 `412×915dp` e tela compacta `320dp` com fonte a `2.0×`).

## Pendências para M2 (e marcos seguintes)

- **M2 · Ponte privada no Windows e cliente HTTPS:**
  - Expor listener HTTP opt-in somente em `127.0.0.1` dentro do processo `OpenUsage.Windows` (`POST /companion/v1/pair` e `GET /companion/v1/snapshot`), nascendo desligado por padrão.
  - Emitir código de pareamento descartável (5 min, limite de 5 tentativas, comparação em tempo constante) e credencial Bearer aleatória de >= 256 bits, com revogação imediata ao desligar ou revogar no PC.
  - Armazenar a credencial de pareamento no Android ancorada no `Android Keystore` e substituir o repositório simulado em memória por cliente HTTPS estrito (TLS do sistema, sem fallback HTTP, sem redirecionamento, limite de 256 KiB).
  - Validar acesso ponta a ponta com `Tailscale Serve` e política da tailnet em ambiente autorizado.
- **M3 · Persistência local e segundo plano:**
  - Persistir último snapshot válido, preferências e chaves de deduplicação `(host, accountId, metricId, windowId, faixa)` em Room/DataStore e agendar `WorkManager` periódico (>= 15 min) com `NotificationManager` real.
- **M4 · Widget Glance 4 × 2:**
  - Implementar widget `GlanceAppWidget` lendo o mesmo cache local e a lista ordenada de até 3 favoritos, abrindo `Cotas` pelo cabeçalho e `AccountDetail(accountId)` pela linha.
