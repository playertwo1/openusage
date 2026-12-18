# OpenUsage for Windows

Native Windows edition of OpenUsage: a tray app that shows the 5h and weekly limits of your AI coding
accounts (Claude, Codex, Cursor, Copilot, Antigravity, Grok, Ollama, OpenCode, OpenRouter, Z.ai).

<p align="center">
  <a href="../docs/images/windows/overview-dark.png"><img src="../docs/images/windows/overview-dark.png" alt="Windows main panel, dark theme, with demo accounts and an expanded weekly pace chart" width="330"></a>
  &nbsp;&nbsp;
  <a href="../docs/images/windows/mini-widget-chart.png"><img src="../docs/images/windows/mini-widget-chart.png" alt="Mini widget hover panel with a demo account's weekly usage chart" width="370"></a>
</p>

<p align="center"><sub>Demonstration data only.</sub></p>

## Features

- **Main panel, mini widget and provider icon notch** for reading limits and reset times at a glance.
- **Weekly pace:** compares usage with an even pace and projects whether the week will last.
- **Low usage alerts:** a bubble that grows out of the mini widget (a tray notification when the widget is off) each time the 5h or weekly window falls to 50%, 40%, 30%,
  20% and 10% remaining. The weekly alert says whether you are on pace to last the week. Toggle it in
  Settings → General → Low Usage Alerts.
- **Multiple accounts** per provider, in your saved order. Sign-in is always started by you from **Add Account**.
- **In-place re-authentication:** choose **Sign In Again** (OAuth providers) or **Update API Key** (API-key providers) from any account's actions menu—or directly from an expired card—to refresh credentials while keeping the account and its display settings.
- **Provider status banners:** polls public status feeds for configured providers (Claude, ChatGPT, Cursor, Copilot, and Antigravity) independently of quota refreshes and surfaces incident summaries with official HTTPS status links on affected cards. Toggle it in Settings → General → Provider Status Checks.
- Credentials are encrypted with DPAPI and stored in `%LOCALAPPDATA%\OpenUsage.Windows`.

## Download

Get `OpenUsage-Setup-x64.exe` from the
[latest Windows release](https://github.com/playertwo1/openusage/releases) and run it. It installs for
the current user (no admin) in `%LOCALAPPDATA%\Programs\OpenUsage`, adds a Start menu entry and an
uninstaller in Settings → Apps, and starts OpenUsage at sign-in. The portable `.exe` in the same release
still runs without installing. Windows 10 or 11; no separate .NET installation needed.

Ctrl+Alt+U opens the panel. Details: [Windows guide](../docs/windows.md) and [tour](../docs/windows-tour.md).

## Build from source

Requires the .NET 10 SDK.

```powershell
./script/windows.ps1 build     # compile
./script/windows.ps1 test      # regression checks
./script/windows.ps1 run       # run from source
./script/windows.ps1 publish   # single-file x64 build in dist/windows/win-x64/
./script/windows.ps1 installer # per-user setup in dist/windows/ (needs Inno Setup 6)
```

`publish` cannot overwrite `OpenUsage.exe` while it is running; exit the app first.

## Layout

| Path | Contents |
|---|---|
| `OpenUsage.Windows/` | The WPF-in-WinForms app: tray, panels, provider sign-in and usage mappers |
| `installer/` | Inno Setup script for the per-user installer |
| `OpenUsage.Windows.Tests/` | Regression checks, run with `script/windows.ps1 test` |
| `CHANGELOG.md` | Release notes per Windows version |

Windows and macOS are built and released separately; Windows tags are `windows-vX.Y.Z`.
Licensed under the [MIT License](../LICENSE).
