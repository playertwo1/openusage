# OpenUsage for Windows

## 0.2.16

- **Ritmo semanal:** horário de trabalho opcional, com ou sem fins de semana, para calcular o uso esperado e o dia em que a cota acaba (#122).
- **Mini Widget, painel flutuante e bandeja:** contas com erro ou que precisam de novo login continuam visíveis, com aviso de dados antigos e botões de recuperação (#132).
- **Atualizações:** instaladores antigos são apagados e o SHA-256 é calculado durante o download (#119).
- **Capy:** saldo sem limite aparece como disponível, não mais como gasto, no CLI `openusage` (#131).
- **QuotaRouter:** lembra a última conexão que funcionou e troca sozinho se ela cair (#128).
- **Cursor:** login e leitura de uso validam o token da mesma forma (#130).

## 0.2.15

- **Instalador:** fecha também a cópia portátil (`OpenUsage-windows-*.exe`) antes de instalar e avisa se o OpenUsage continuar aberto.
- **Ícone da bandeja:** medidor de cota com duas barras ao vivo no ícone do sistema.
- **Mini Widget:** navegação por teclado, estados de erro e dimensionamento por monitor.
- **Atualizações e QuotaRouter:** suporte a instaladores versionados e não versionados no `WindowsUpdateService` e reutilização do `BridgeClient` no servidor MCP.

## 0.2.14

- **Contas pausadas:** experiência corrigida no painel, nos anéis e no Mini Widget.
- **Alertas e cache:** fila de alertas corrigida e gravação do cache de limites dedicada.
- **CLI `openusage`:** tratamento do cache corrigido.

## 0.2.11

- **Configurable refresh interval:** choose how often Windows refreshes usage in Settings; the polling timers follow it.
- **Settings, dialog and Mini Widget UX:** fixes to the Windows Settings page, dialogs and the Mini Widget.
- **High Contrast and tooltips:** High Contrast Mini backgrounds, exact reset times, empty Favorites recovery and icon tooltips are fixed.
- **Internal cleanup:** cached SVG geometries and brushes, shared companion server helpers, and removed unused helpers, icons, strings and the orphaned `Pace.OnPace` key.

## 0.2.9

- **Re-login keeps the companion bridge:** removing the only account of a provider and adding it again keeps it shared with the same opaque ID, so it no longer vanishes from the bridge and the quota router. Other new accounts still stay private until shared.

## 0.2.8

- **Installer:** `OpenUsage-Setup-x64.exe` installs per user (no admin) with a Start menu entry, an uninstaller in Settings → Apps and launch at sign-in.
- **Launch At Sign-In:** now shows as off when Windows Startup Apps has disabled OpenUsage, and turning it on re-enables it there.

## 0.2.4

- **QR Code & Tailscale Serve discovery:** Settings automatically detects the active Tailscale Serve HTTPS URL (or lets you enable it on a free port), adds one-click URL copy, and renders an in-memory ephemeral pairing QR Code alongside the 5-minute 6-digit code.

## 0.2.3

- **Priority limits:** configurable Warning (20%–70% left, default 30%) and Critical (5%–25% left, default 15%) levels in Settings with push validation, preserving existing 50/40/30/20/10% notification defaults.
- **Cursor Extra Usage & unified accounts:** Extra Usage reads spend and remaining from the same personal or team budget (`#1661`), and unified Cursor accounts (`isMerged`) read `GetComplatCreditBalance` and `usage-status` (`#1693`).
- **Claude reset grants:** read reset grants alongside usage (hourly, or 15m on manual refresh), share in-flight reads, preserve cached grants on errors, and retry connection failures before the first answer (`#1664`, `#1666`).
- **Android companion bridge (M2):** opt-in loopback-only HTTP bridge (`127.0.0.1:18736`, off by default) for Tailscale Serve with per-account sharing, opaque account IDs, 5-minute pairing codes, Bearer token verification and immediate revocation.

## 0.2.2

- **Claude re-login:** choose Sign In Again from a Claude account's actions menu to refresh its sign-in and retry usage without removing the account.
- **Mini widget alert bubbles:** low usage alerts now appear as a bubble from the mini widget when it is enabled.

## 0.2.1

- **Low usage alerts:** notify each time the 5h or weekly window falls to 50%, 40%, 30%, 20% and 10% remaining. The weekly alert also says whether you are on pace to last the week or will run out before it ends.

## 0.2.0

- **Provider icon notch:** replace the collapsed ball with a compact pill showing provider icons. It docks flush at the top, bottom, sides and corners; side placement turns the pill vertical while keeping it fully visible.
- **Mini widget settings:** choose the icon notch or expanded panel, keep the hover usage flyout, and activate the notch with click, Enter or Space.
- **Windows dashboard:** refresh the account layout, default to Remaining, show provider plan badges and improve the weekly pace chart.
- **Antigravity quotas:** use the hub client identity for Gemini quota buckets and try the daily quota endpoint first.

## 0.1.1

- **Antigravity rings fixed:** Antigravity names its windows by model family, so the Overview rings, the bars, the mini widget, the weekly pace and the daily history found nothing to show. OpenUsage now uses Session, Gemini 5h or Claude 5h for the 5h window and Weekly, Gemini or Claude Weekly for the week, taking the first one present in that order. They keep the purple and cyan identity colors.
- **Removed the Ctrl+Alt+W shortcut:** it is the same as AltGr+W, which types the question mark on some keyboard layouts. The mini widget is now turned on from Settings or the tray menu. Ctrl+Alt+U, which opens the panel, is unchanged.

## 0.1.0

First release of the Windows edition: a C#/.NET 10 tray app that shows the usage limits of the AI coding accounts you add inside it (Claude, Codex, Cursor, Copilot, Antigravity, Grok, Ollama, OpenCode, OpenRouter, Z.ai).

- **Sign-in and storage:** you sign in to each provider from the app. Accounts and tokens are kept in a file protected by your Windows account. Nothing is read from other tools.
- **Overview:** one list with a row per account. Each row has a double ring (5h Session outside, Weekly inside), both windows with their reset times, and a pace marker on the Weekly bar. A number turns red from 85% used and amber when the weekly projection passes 100%. Click a row for the weekly pace chart: use against an even 14.3% a day, the projection and the day the limit runs out.
- **Used / Remaining** and **All / Favorites** switches, in the saved account order.
- **Accounts:** accounts grouped by provider, one row per metric with favorite star, bar, value, reset and a Show switch. Rename, remove and reorder accounts, providers and metrics.
- **Settings:** theme (system, light, dark), text size (100%, 110%, 125%), used or remaining, reset format, favorites only, hide account names, launch at sign-in, low usage alerts.
- **Mini widget:** an optional floating panel you drag anywhere, with a hover flyout, a right-click menu, a vertical layout and a position remembered per monitor. Toggle it from the tray, Settings.
- **Tray:** favorites in the tooltip and menu, Ctrl+Alt+U to open the panel, notifications when a limit passes 90%.
- **Weekly history:** daily use comes from the provider's weekly percentages that the app saw, so days it was closed show a dash. There is no spend or token total, because the providers do not report one.

Known limits: the window is opaque (no Acrylic or Mica), the shortcuts are fixed, and there is no installer or automatic update. Run the portable `OpenUsage.exe` from `./script/windows.ps1 publish`.
