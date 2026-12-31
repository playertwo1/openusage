# Windows

The Windows development edition is a separate C#/.NET application in `Windows/`, with WPF views
hosted by the Windows Forms tray/window lifecycle.
The Swift app and macOS release pipeline remain independent. This is a local development build,
published separately as the `windows-v*` releases, such as 0.1.1.

## Build And Run

Use Windows 10 or Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
From PowerShell in the repository:

```powershell
./script/windows.ps1 run
./script/windows.ps1 test
./script/windows.ps1 publish
```

`publish` creates `dist/windows/win-x64/OpenUsage.exe` and the read-only CLI at
`dist/windows/win-x64/bin/openusage.exe`, both portable executables that include their .NET
runtime. Use `-Runtime win-arm64` for Windows on Arm. `installer` publishes x64, builds
`dist/windows/OpenUsage-Setup-x64.exe` with Inno Setup 6, and writes `dist/windows/SHA256SUMS.txt`
covering the installer and portable binaries: a per-user install in
`%LOCALAPPDATA%\Programs\OpenUsage` with a Start menu entry, an uninstaller in Settings → Apps, an
optional (on by default) launch at sign-in, and an optional (on by default) user `PATH` entry for
`{app}\bin` so `openusage` is available in new terminals. Uninstalling removes the binary and `PATH`
entry while keeping your account data. Setup closes a running copy first, including a portable
`OpenUsage-windows-*.exe`, and points launch at sign-in to the installed app; if OpenUsage stays open,
it stops and asks you to exit it. Windows CI builds, tests and uploads the x64
executables separately from macOS releases.

## Accounts And Usage

The panel starts 600 logical pixels wide and adjusts its height when you change pages, filters,
accounts or expand a weekly chart.
Its maximum height is the monitor's work area; excess content remains reachable by scrolling.
Settings → Appearance → Soft Transparency switches between slight whole-window transparency
and an opaque panel. High contrast always uses an opaque panel. This effect does not blur the desktop.
The expanded mini widget uses provider marks and names (numbered for multiple accounts of the same
provider), with labelled 5h and Week rows, percentages, bars, and reset countdowns. Hover for account details and an inline refresh button.
Dragging the widget within 32 logical pixels of a work-area edge attracts it to that edge with a
6-pixel margin. Corners attract on both axes, and the saved position is restored per monitor.
New preferences start with the expanded panel. Choose **Expanded panel** or **Provider icons** in
Settings → General → Mini Widget Style. The compact pill shows one icon with a calm micro-ring (and account pips for multiple accounts) for each provider with
visible usage. It attaches flush to the top or bottom edge horizontally and to a side edge vertically;
corners attach on both edges while the pill stays fully visible. Click the pill to expand the mini;
use the minus button or right-click menu to return to icons. The choice is saved.
Hovering over the icon pill opens the usage panel without expanding the mini. Click an account
in that panel to show its weekly pace chart in place; click again to close it. Only one chart is
expanded at a time. Accounts without a weekly reset time show an explanation instead of a chart.

Use **Add Account** to sign in. Claude, ChatGPT, Cursor, Antigravity, Copilot and Grok use browser or
device-code sign-in. Ollama, OpenCode, OpenRouter and Z.ai use API keys. OpenRouter balance requires
a Management key. Multiple accounts per provider are supported.

OAuth tokens are renewed automatically when due. Cursor renews seven days early, matching Swift,
because its access JWT also becomes its next refresh token. A failed early renewal keeps a still-valid
token usable and displays an account-specific warning. For any account, open its actions menu—or use
the inline button on an expired card—and choose **Sign In Again** (OAuth) or **Update API Key** to
refresh credentials without removing the account.

Accounts with accumulated resets can list them in a **Resets** dialog (title, what each refills, and a
countdown with the expiry date; an expired or imminent reset shows **Expiring**). **Use** is enabled only
for a reset that is usable now and always opens an explicit confirmation naming the reset and the window
it refills. Cancelling never contacts the provider. Each confirmed spend carries a fresh request id and
the buttons stay disabled while it runs. If the outcome is ambiguous (for example a timeout or dropped
connection after the request was sent), OpenUsage never retries the POST automatically: the list is
refreshed and you must confirm again, so a reset cannot be spent twice.

Provider response mapping and metric defaults follow the current Swift edition. All metrics start
shown. Providers keep insertion order; a new account goes after its provider's existing accounts.
**Accounts** supports renaming, removal, provider/account reordering and metric visibility. Right-click
a metric to reorder it. Stars choose tray-menu favorites, initially matching the Swift defaults.
The Windows tray has an icon and a short hover summary rather than the macOS text strip.

## Visualization

**Overview** has quick switches for **Remaining / Used** and **All / Favorites**. New preferences
start with **Remaining** selected. Remaining values are calculated only for provider-reported
percentages or bounded limits; balances and other unbounded values retain their reported meaning.

**Accounts** groups accounts by provider. Each account is one list with a row per metric: favorite star, name, bar, value, reset and a Show switch. Right-click a row for move and hide actions.

**History** shows provider-reported usage history on demand for supported providers (OpenRouter, ChatGPT/Codex, Cursor, and Ollama) while keeping daily spend, tokens, and model breakdowns out of Overview, the mini widget, and the tray summary. History is fetched only when you open the History tab, change the selected account, or click Refresh, and is cached in memory per account (evicted on account removal or re-authentication). Missing provider fields render as unavailable rather than zero, and unsupported providers display an explicit unavailable notice.

**Settings** saves theme (system, light or dark), text size (100%, 110%,
125%), usage and reset format, favorites filtering, account-name privacy, **Priority Limits** (Warning 20%–70% left, default 30%; Critical 5%–25% left, default 15%), **Android Companion** (opt-in loopback bridge on `127.0.0.1:18736` with per-account sharing, Tailscale Serve HTTPS URL detection/setup, 5-minute pairing codes with ephemeral QR code and device revocation) and mini widget style. Privacy hides labels in Overview,
tray favorites, the tray summary and notification titles. Accounts still shows them for management.
The focusable provider action button supports keyboard reordering. The window can be moved by its header and resized at its
edges. The header mark hides it in the tray. Existing account files load with display defaults;
credentials and account/metric ordering are preserved.

Usage refreshes on the configured interval (**Settings → General → Refresh Interval**: Manual, 1 min, 2 min, 5 min, 15 min, or 30 min; default 5 min); **Refresh** starts a manual pass. Overlapping passes are skipped.
Antigravity quota summaries are fetched on every pass; its plan/project lookup is cached for one hour.
Claude's reset grants are read right after usage when due (at most once an hour, or after 15 minutes on manual refresh, retrying on the next pass if a connection error occurs before the first answer), while its hourly profile read runs halfway through the active refresh interval (150 seconds at the default 5 min cadence, disabled in Manual mode). HTTP 429 waits survive app restarts: one hour for Claude and five minutes
for other providers. Manual refresh respects those waits. Errors appear under the affected account.
Last successful values stay visible, marked out of date once older than the configured refresh interval (not flagged in Manual mode). Removing an account
cancels its active refresh and discards late responses.

## Windows Integration And Storage

Closing the window leaves the tray icon running. Click it or press your global shortcut (defaults to **Ctrl+Alt+U**, customizable or disabled in **Settings → General**) to toggle the panel.
Click the header's OpenUsage mark to hide only the panel. The executable, taskbar and
desktop shortcut use the embedded OpenUsage icon. Use **Exit OpenUsage** to end the process.
Right-click the icon and choose **Exit** to quit. If the shortcut is in use by another app, open
**Settings → General** to record a different shortcut or disable it, or use the tray icon. **Settings → General → Launch At Sign-In** starts OpenUsage hidden in the tray when you
sign in to Windows. It shows as off when the entry is disabled in Windows Settings → Apps → Startup
(or Task Manager), and turning it on clears that disabled state. Settings also controls opt-in desktop alerts: low-usage alerts (50%, 40%, 30%, 20% and 10% remaining in 5h and weekly windows, with weekly pace status), quota reset alerts, unused-quota alerts, and privacy-safe credential-expiry alerts (sent once per expiry episode naming only the provider and cleared after a successful refresh). Alerts appear as a bubble beside the mini widget (a tray notification if the widget is off) and disappear after eight seconds; click to open the panel.

Metadata, preferences and credentials are encrypted together with Windows DPAPI for the current
Windows user, under `%LOCALAPPDATA%\OpenUsage.Windows\accounts.dat`. Removing an account deletes its
credential and customization. The app reads no credentials from other tools. Writes replace the
encrypted file atomically; an unreadable file is reported instead of overwritten. After each refresh
pass and whenever accounts change, the app also writes a non-secret `openusage.limits.v1` snapshot
cache atomically to `%LOCALAPPDATA%\OpenUsage.Windows\limits-cache.json` (never storing tokens,
keys, or response bodies). The read-only `openusage` console CLI (`bin\openusage.exe`) reads this
cache directly (`openusage --refresh` first asks the running app to refresh over a user-only local named pipe, exit code 3 if the app is not running) without launching the tray app or accessing `accounts.dat`; see [Command line](cli.md)
for output format, filtering, and exit codes. **Open Data Folder**
also exposes `errors.log`: error types and HTTP status codes, never credentials, bodies or exception
messages. No telemetry is sent by this Windows implementation.

## Verification And Current Limits

Regression checks cover protected storage, ordering, OAuth grants/callbacks and fixture-based mapping
for all ten providers without real accounts. Real sign-in and quotas require manual verification
with accounts the user adds. OAuth providers may restrict client or operating-system behavior.

This Windows implementation covers sign-in, consumption, tray favorites, basic settings, in-app
updates, and the read-only `openusage` CLI/cache export. Installed copies check `playertwo1/openusage`
GitHub Releases (`windows-v*` tags) automatically every 6 hours and on demand in **Settings → Updates**
(or from the tray menu), verify `OpenUsage-Setup-x64.exe` against `SHA256SUMS.txt` over HTTPS, and run
the per-user Inno Setup installer silently without UAC prompts; portable copies open the GitHub
Releases page instead. It does not yet include screenshot sharing or spending a limit
reset. Provider-reported reset counts can
be shown; the Windows app does not spend them. The macOS release workflow does not publish Windows.

Overview keeps accounts in saved order with a separate heading and two metric lines per account.
Click the account heading to expand its weekly pace chart. The chart compares observed weekly
usage with an even pace and shows the projection. No spend or token totals are estimated.
Favorites, metric visibility and reordering live on the Accounts screen.

**Mini Widget** is an optional floating panel, enabled in Settings or the tray menu. It can be
collapsed to a compact provider icon notch. Hover over the notch for account usage, then click an
account to expand its chart in that panel. Clicking the notch opens the compact mini with two bars
and percentages per account; clicking the mini again or its minus button returns to provider icons.
Drag either view to snap it to edges and corners.
The widget stays out of the taskbar, does not take focus and remembers its position per monitor.
Soft Transparency is optional; it does not provide Acrylic, Mica or Liquid Glass blur.
