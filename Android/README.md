# OpenUsage Companion · Android (M0–M4)

App Kotlin + Jetpack Compose do companion Android para o OpenUsage Windows. Suporta conexão privada via Tailscale Serve HTTPS (M2), persistência SQLite + Keystore + `WorkManager` + notificações locais 80%/95% (M3), widget Glance 4 × 2 (M4) e cenários simulados offline (M1) com `fixtures/snapshot-*.json`.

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
.\Android\gradlew.bat -p Android testDebugUnitTest lintDebug assembleDebug assembleRelease
```

Capturas geradas automaticamente pelos testes Robolectric + Roborazzi ficam em `Android/app/screenshots/` (incluindo viewport Galaxy S25 `412×915dp` e tela compacta `320dp` com fonte a `2.0×`).

## Estado atual (M2–M5)

- **M2 (Ponte privada e cliente HTTPS):** implementado em `Windows/OpenUsage.Windows/CompanionBridge.cs` (`127.0.0.1:18736`, opt-in, pareamento com código de 5 min e limite de tentativas, token Bearer SHA-256), `TailscaleBridgeHelper` + `QrCodeEncoder` (detecção/exposição Tailscale Serve e QR Code efêmero em memória `openusage://pair`) e `KeystoreSecretVault` + `CompanionApiClient` (`StrictHttpsTransport` com TLS do sistema, sem redirecionamentos, limite de 256 KiB, normalização de MagicDNS e scanner QR CameraX + ZXing / deep link).
- **M3 (Persistência e alertas):** `CompanionSqliteStore` persiste último snapshot, favoritos, histórico e chaves de deduplicação `(host, accountId, metricId, windowId, faixa)`; `CompanionRefreshWorker` agenda atualização periódica via `WorkManager` (15 min) e `CompanionNotificationHelper` emite alertas 80%/95% com deep link direto para a conta.
- **M4 (Widget 4 × 2):** `CompanionGlanceWidget` lê apenas o cache SQLite local, exibe até 3 favoritos ordenados com indicação de cache desatualizado e abre a conta correspondente ao toque.
- **M5 (Piloto físico):** pendente apenas validação manual em aparelho físico com Tailscale Serve na tailnet do usuário (`docs/android-companion/docs/PILOTO.md`).
