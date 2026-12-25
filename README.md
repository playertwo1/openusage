<div align="center">

# OpenUsage

### Your AI limits. One quiet place — on Windows, Android, and macOS.

Session limits, weekly usage, pace projections, and reset times — in your system tray, docked on your desktop, on your phone over Wi-Fi / Bluetooth / Tailscale, or one hover away.

[Downloads](#get-started) · [Windows](#openusage-for-windows) · [Android Companion](#openusage-android-companion) · [Android Mobile](#openusage-mobile-standalone-android) · [Architecture & Protocols](#architecture--companion-protocols) · [Providers](#supported-providers) · [Security](#your-accounts-your-credentials) · [Build](#build-from-source)

</div>

<p align="center">
  <a href="docs/images/windows/overview-dark.png"><img src="docs/images/windows/overview-dark.png" alt="OpenUsage Windows: AMOLED dark dashboard with demo accounts and expanded weekly pace chart" width="320"></a>
  &nbsp;&nbsp;
  <a href="docs/images/windows/mini-widget-chart.png"><img src="docs/images/windows/mini-widget-chart.png" alt="OpenUsage Windows: hover flyout with expanded weekly usage chart" width="360"></a>
  &nbsp;&nbsp;
  <a href="Android/app/screenshots/01-cotas-galaxy-s25.png"><img src="Android/app/screenshots/01-cotas-galaxy-s25.png" alt="OpenUsage Android Companion: live quotas screen on Galaxy S25" width="165"></a>
</p>

<p align="center"><sub>Real renders of OpenUsage Windows and OpenUsage Android Companion using demonstration data.</sub></p>

This fork extends [Robin Ebers' OpenUsage](https://github.com/robinebers/openusage) with a native **Windows** desktop edition (C# / .NET 10 WinForms + WPF), a native **Android Companion** app (Kotlin / Jetpack Compose + Glance Widget), **multi-transport local & remote sync** (Same-Wi-Fi LAN, Bluetooth LE GATT, and Tailscale Serve), and an optional local **Quota Router** for AI coding agents.

> **Latest Release — Windows v0.2.14 & Android Companion v0.2.13:**
> - Fixes for paused accounts, the usage alert queue, the limits cache and the `openusage` CLI on Windows; remaining-quota alert and Bluetooth pairing screen fixes on Android.
>
> **Previous — Windows v0.2.11:**
> - **Configurable refresh interval:** choose how often Windows refreshes usage in Settings; the polling timers follow it.
> - **Settings, dialog and Mini Widget UX:** fixes to the Windows Settings page, dialogs and the Mini Widget.
> - **High Contrast and tooltips:** High Contrast Mini backgrounds, exact reset times, empty Favorites recovery and icon tooltips are fixed.
> - **Internal cleanup:** cached SVG geometries and brushes, shared companion server helpers, and removed unused helpers, icons, strings and the orphaned `Pace.OnPace` key.
>
> **Previous — Windows v0.2.9:**
> - **Signing in again keeps the companion bridge:** removing the only account of a provider and adding it back keeps it shared with the same opaque ID, so it no longer vanishes from the Android Companion and the Quota Router. Other new accounts still stay private until you share them.
> - **Quota Router — Grok:** the optional router now reads Grok's weekly window and recommends it for agents that call Grok through the `grok-cli` MCP.
>
> **Previous — Windows v0.2.8:**
> - **Real Windows installer:** `OpenUsage-Setup-x64.exe` installs per user (no admin) with a Start menu entry, an uninstaller in Settings → Apps and launch at sign-in. Updates keep your startup choice.
> - **Launch At Sign-In fix:** shows as off when Windows Startup Apps disabled OpenUsage, and turning it on re-enables it.
>
> **Previous — v0.2.7 (Windows & Android):**
> - **Automatic Same-Wi-Fi Connection (`openusage-lan-v1`):** Paired phones automatically discover and sync with the Windows PC on the same Wi-Fi network over port `18737`, authenticated with **HMAC-SHA256** and encrypted with **AES-256-GCM** (tokens never cross the network).
> - **Smart Auto-Transport Priority:** Android `Auto` mode now tries **Same Wi-Fi → Bluetooth LE → Tailscale Serve** seamlessly, falling back to cached SQLite readings when offline.
> - **Windows Lifecycle Hardening:** Added WPF `Dispatcher.UnhandledException` handling, multi-monitor sleep/wake guards in the Mini Widget, and structured lifecycle event logging (`Start`, `Exit`, `ProcessExit`, `SessionEnding`, `WpfDispatcher`) in `%LOCALAPPDATA%\OpenUsage.Windows\errors.log`.
> - See releases: [Windows v0.2.14](https://github.com/playertwo1/openusage/releases/tag/windows-v0.2.14) · [Android v0.2.13](https://github.com/playertwo1/openusage/releases/tag/android-v0.2.13).

---

## Get Started

| | Windows | Android Companion | macOS |
|---|---|---|---|
| **Download** | [Installer x64 · v0.2.14](https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-Setup-x64.exe) · [Portable](https://github.com/playertwo1/openusage/releases/download/windows-v0.2.14/OpenUsage-windows-x64-v0.2.14.exe) | [Signed APK · v0.2.13](https://github.com/playertwo1/openusage/releases/download/android-v0.2.13/OpenUsage-android-0.2.13.apk) | [Universal DMG](https://github.com/robinebers/openusage/releases/latest) |
| **Requirements** | Windows 10 or 11 (x64) | Android 10+ (API 29+) | macOS 15 Sequoia or later (Apple Silicon / Intel) |
| **Install** | Run `OpenUsage-Setup-x64.exe`: installs for your user (no admin), adds a Start menu entry, an uninstaller in Apps and launch at sign-in. The portable `.exe` also runs without installing. No separate .NET runtime needed. | Install the signed APK and pair with OpenUsage Windows via QR Code, Bluetooth, or pairing code. | Open the DMG and drag OpenUsage to Applications (or `brew install --cask openusage`). |
| **Updates** | Automatic and manual GitHub Releases checks with SHA-256 verification and silent Inno Setup upgrades (portable `.exe` links to the release page). | Install the newer signed APK over the existing app (preserves keystore & paired hosts). | Signed, notarized in-app Sparkle updates. |
| **Guide** | [Windows documentation](docs/windows.md) | [Android Companion contract](docs/android-companion/contract/) | [macOS documentation](docs/README.md) |

> **Windows Firewall note (Same-Wi-Fi):** The first time you run v0.2.7 with companion sharing enabled, allow `OpenUsage.exe` on **Private networks** when Windows Defender Firewall prompts so paired phones can discover the PC on UDP/TCP port `18737`.

---

## Architecture & Companion Protocols

OpenUsage Windows acts as the single credential vault and poller. Paired Android devices never store provider credentials — they only receive a read-only `SnapshotV1` projection over encrypted transports.

### Ecosystem Overview

```mermaid
flowchart LR
    subgraph Providers["AI Provider APIs"]
        P1["Claude · Codex · Cursor"]
        P2["Antigravity · Copilot · Grok"]
        P3["Ollama · OpenCode · OpenRouter · Z.ai"]
        P4["Amp · Capy"]
    end

    subgraph Windows["OpenUsage Windows (.NET 10)"]
        Vault["AccountStore (DPAPI Encrypted)"]
        Poller["UsageService + AlertTracker"]
        UI["Main Panel + Mini Widget + Tray"]
        Proj["CompanionSnapshotProjector (SnapshotV1)"]
        LAN["LanCompanionServer (UDP/TCP :18737)"]
        BLE["BluetoothCompanionServer (WinRT GATT)"]
        HTTP["CompanionBridgeServer (127.0.0.1:18736)"]
    end

    subgraph Android["OpenUsage Android Companion"]
        Repo["LiveCompanionRepository (AUTO Selector)"]
        DB["SQLite Cache + Keystore Vault"]
        AppUI["Compose UI + 4x2 Glance Widget + Alerts"]
    end

    Providers --> Poller
    Vault <--> Poller
    Poller --> UI
    Poller --> Proj
    Proj --> LAN
    Proj --> BLE
    Proj --> HTTP

    LAN -- "Same Wi-Fi (HMAC + AES-256-GCM)" --> Repo
    BLE -- "Nearby (Encrypted BLE GATT)" --> Repo
    HTTP -- "Remote (Tailscale Serve HTTPS)" --> Repo
    Repo <--> DB
    Repo --> AppUI
```

### Same-Wi-Fi Auto-Connect Protocol (`openusage-lan-v1`)

Once a phone is paired (via QR Code / Tailscale or Bluetooth), both sides already share the pairing token hash `K = SHA-256(token)` and the PC's stable `hostId`. On the same Wi-Fi network, the token **never leaves the phone**:

```mermaid
sequenceDiagram
    participant Phone as Android Companion
    participant PC as OpenUsage Windows (:18737)

    Phone->>PC: UDP Broadcast (255.255.255.255 + subnet broadcast)<br/>{"op":"discover","v":1,"hostId":"..."}
    PC-->>Phone: UDP Unicast Reply<br/>{"op":"here","v":1,"hostId":"...","port":18737}

    Note over Phone: Generates 16B nonce + UTC timestamp<br/>mac = HMAC-SHA256(K, "openusage-lan-v1|snapshot|hostId|ts|nonce")
    Phone->>PC: TCP Length-Prefixed JSON Request (hostId, ts, nonce, mac)

    Note over PC: Verifies hostId, |now - ts| <= 2m,<br/>HMAC against PairedDevices, and replay cache
    Note over PC: Seals SnapshotV1 JSON with AES-256-GCM(K, iv, AAD=nonce)
    PC-->>Phone: TCP Response {"ok":true,"iv":"...","data":"..."}

    Note over Phone: Authenticates GCM tag & decrypts SnapshotV1<br/>Caches PC IP for instant next refresh
```

### Android Automatic Channel Selection (`TransportMode.AUTO`)

In `TransportMode.AUTO`, the companion remembers the last reachable channel (`Wi-Fi local`, `Bluetooth`, or `Tailscale`) and tries it first on subsequent foreground and 15-minute background refreshes. When the device has no active Wi-Fi transport (`NetworkCapabilities.TRANSPORT_WIFI`), local LAN discovery is skipped automatically. If the primary channel fails early or does not respond within a short head-start window (default 350 ms), the fetcher launches the remaining eligible channels concurrently in `Wi-Fi → Bluetooth → Tailscale` order, accepts the first successful snapshot, and cancels losing channel probes.

```mermaid
flowchart TD
    Start["Refresh Triggered (App / Pull / 15m Worker)"] --> Mode{"Transport Mode"}
    Mode -- "AUTO" --> Pref["Try Last Reachable Channel First<br/>(skip LAN when off Wi-Fi)"]
    Pref -- "Success" --> DonePref["Connected & Persist Channel"]
    Pref -- "Fallback" --> Wifi["1. Try Same Wi-Fi (openusage-lan-v1 :18737)"]
    Wifi -- "Success" --> DoneWifi["Connected: Wi-Fi local conectado"]
    Wifi -- "Not found / timeout" --> Ble["2. Try Bluetooth LE GATT (MTU 517)"]
    Ble -- "Success" --> DoneBle["Connected: Bluetooth conectado"]
    Ble -- "Unavailable / out of range" --> Ts["3. Try Tailscale Serve HTTPS"]
    Ts -- "Success" --> DoneTs["Connected: Tailscale conectado"]
    Ts -- "Offline / unreachable" --> Cache["4. Show Last Reading (SQLite Cache)"]

    Mode -- "Wi-Fi local" --> Wifi
    Mode -- "Bluetooth" --> Ble
    Mode -- "Tailscale" --> Ts
```

---

## OpenUsage for Windows

A fast, compact native desktop app with three ways to keep an eye on your limits without cluttering your screen:

| View | When to use it |
|---|---|
| **Main panel** | Inspect all accounts, switch between **Used** and **Remaining**, expand weekly pace charts, and manage settings. Open/hide anytime with **Ctrl+Alt+U**. |
| **Compact mini widget** | Keep providers and labelled **5h (purple)** / **Weekly (green)** bars docked on the desktop. |
| **Provider icon notch** | Collapse the widget into a slim pill of provider icons snapped flush to any screen edge (auto-rotates vertically on left/right edges). |

### Main Dashboard (AMOLED Dark & Light)

- **Room for every account.** Multiple accounts per provider stay in your exact saved order.
- **Content-driven height.** The window grows and shrinks with visible accounts and expanded charts — scrolling appears only if content exceeds your monitor's work area.
- **Weekly pace projections.** Click any account to compare observed usage against an even weekly pace. Projections rely strictly on provider-reported percentages and reset times (never dollar or token guesses).
- **Priority Limits & Alerts.** Configure custom **Warning** (20–70%, default 30% remaining) and **Critical** (5–25%, default 15% remaining) thresholds, with alerts at **50% / 40% / 30% / 20% / 10% remaining** shown as mini-widget bubbles or tray notifications.
- **Localization (PT-BR & English).** Switch between **Automatic (System)**, **Português (Brasil)**, and **English** in **Settings → General**.
- **Privacy & Appearance.** Choose Light, AMOLED Dark, or System theme, adjustable text size, reset format (relative or clock time), optional soft transparency, and **Hide Account Names** (also masks names in tray tooltips and notifications).

<p align="center">
  <a href="docs/images/windows/overview-dark.png"><img src="docs/images/windows/overview-dark.png" alt="AMOLED dark main panel" width="320"></a>
  &nbsp;&nbsp;
  <a href="docs/images/windows/overview.png"><img src="docs/images/windows/overview.png" alt="Light-theme main panel with separate account headings and session/weekly limits" width="320"></a>
</p>

### Floating Mini Widget, Icon Notch & Hover Flyout

**Hover → pick an account → inspect its weekly chart.** The flyout stays open while your pointer is over it.

<p align="center">
  <img src="docs/images/windows/mini-widget-icons.png" alt="Collapsed OpenUsage provider icon notch" height="42">
  &nbsp;&nbsp;&nbsp;
  <img src="docs/images/windows/mini-widget.png" alt="Compact mini widget: provider labels with purple 5h and green weekly bars" width="360">
  &nbsp;&nbsp;&nbsp;
  <img src="docs/images/windows/mini-widget-vertical.png" alt="Vertical side-docked mini widget" height="120">
</p>

<p align="center">
  <a href="docs/images/windows/mini-widget-flyout.png"><img src="docs/images/windows/mini-widget-flyout.png" alt="Hover flyout showing demo accounts, both usage windows and weekly pace verdicts" width="560"></a>
</p>

- **Click the icon notch** to expand into the compact mini widget; click **−** to collapse back to icons.
- **Drag near any screen edge or corner** for magnetic snapping; position, monitor, and orientation are saved across restarts and DPI changes.
- **Right-click** for *Always on Top*, *Lock Position*, *Orientation*, *Refresh Now*, or *Hide Mini Widget*.
- **Launch at Sign-In:** Enable **Settings → General → Launch at Sign-In** (`Iniciar com o Windows`) to start silently in the tray.

<details>
<summary><strong>Windows Accounts, Settings, Companion Pairing & Add Account</strong></summary>

<p align="center">
  <img src="docs/images/windows/accounts.png" alt="Windows Accounts screen with favorite stars and metric visibility controls" width="270">
  &nbsp;
  <img src="docs/images/windows/settings.png" alt="Windows Settings screen with language, appearance, priority limits and companion toggles" width="270">
  &nbsp;
  <img src="docs/images/windows/add-account.png" alt="Windows Add Account screen with provider selector and custom label" width="270">
</p>

- **Accounts:** Rename, remove, and reorder accounts/providers, star up to two metrics per account for the tray & mini widget, and hide unused metrics.
- **Companion Settings:**
  - **Share with Android (Tailscale / Loopback):** Loopback HTTP bridge (`127.0.0.1:18736`), automatic Tailscale Serve HTTPS detection/setup, one-click **Copy URL**, and built-in **QR Code** generator.
  - **Share via Bluetooth:** Opt-in WinRT BLE GATT peripheral with encrypted/authenticated pairing and per-device revocation.
  - **Share on Same Wi-Fi (Port 18737):** Enabled by default for paired phones so your phone syncs instantaneously whenever both devices are on the same Wi-Fi.

</details>

---

## OpenUsage Android Companion

Monitor all your PC accounts from your phone — at home over **Same Wi-Fi** or **Bluetooth**, or away over **Tailscale Serve** — with zero provider credentials stored on the phone.

<p align="center">
  <a href="Android/app/screenshots/01-cotas-galaxy-s25.png"><img src="Android/app/screenshots/01-cotas-galaxy-s25.png" alt="Android Cotas screen" width="175"></a>
  &nbsp;
  <a href="Android/app/screenshots/02-detalhe-antigravity-conta2.png"><img src="Android/app/screenshots/02-detalhe-antigravity-conta2.png" alt="Android Account Detail screen" width="175"></a>
  &nbsp;
  <a href="Android/app/screenshots/03-alertas.png"><img src="Android/app/screenshots/03-alertas.png" alt="Android Alerts screen" width="175"></a>
  &nbsp;
  <a href="Android/app/screenshots/04-favoritos.png"><img src="Android/app/screenshots/04-favoritos.png" alt="Android Favorites screen" width="175"></a>
  &nbsp;
  <a href="Android/app/screenshots/06-pc-indisponivel.png"><img src="Android/app/screenshots/06-pc-indisponivel.png" alt="Android Offline Last Reading state" width="175"></a>
</p>

### Key Android Features

- **3 Transports + Automatic Switching:**
  - **Wi-Fi local (`openusage-lan-v1`):** Zero-config discovery on the same Wi-Fi with HMAC-SHA256 + AES-256-GCM.
  - **Bluetooth LE GATT:** Works even without Wi-Fi or internet when near your PC.
  - **Tailscale Serve HTTPS:** Secure remote access from anywhere, paired in seconds with the built-in **QR Code scanner** (`CameraX` + `ZXing`) or deep link `openusage://pair`.
- **Remaining Quota Alerts (50% / 40% / 30% / 20% / 10%):** Parity with Windows `UsageAlertTracker` across canonical 5-hour and weekly windows plus Antigravity quota groups (`gemini-5h`, `gemini-weekly`, `3p-5h`, `3p-weekly`), with atomic SQLite deduplication and `VISIBILITY_PRIVATE` lockscreen privacy.
- **4×2 Home Screen Glance Widget:** Shows your favorite/starred metrics right on the Android home screen with deep links straight to each account.
- **Background Sync & Offline Cache:** `WorkManager` refreshes every 15 minutes; when the PC is asleep or unreachable, the app cleanly displays the last cached reading from SQLite.

---

## OpenUsage Mobile (Standalone Android)

[Download OpenUsage Mobile 0.1.9 for Android](https://github.com/playertwo1/openusage/releases/download/android-mobile-v0.1.9/OpenUsage-Mobile-0.1.9-release.apk).

Codex and Grok start with a device code. Return to the app to finish sign-in. In Firefox, keep localhost redirects in the browser. Use **Voltar ao OpenUsage Mobile** after authorization or Android Back after approving a device code.

A separate Android app that needs no PC: you sign in to each provider on the phone and it reads usage straight from the provider. It lives in [`AndroidStandalone/`](AndroidStandalone/) and installs beside the Companion (`com.openusage.mobile`).

| Provider | Sign-in on the phone | Shows |
|---|---|---|
| **ChatGPT / Codex** | OpenAI in the browser, or a device code | Session, Weekly, Spark, Extra Usage, Limit Resets |
| **Claude** | claude.ai in the browser (or paste the code the page shows) | Session, Weekly, Sonnet, Fable, Extra Usage |
| **Antigravity** | Google in the browser | Gemini 5h, Gemini, Argon, Claude 5h, Claude Weekly |
| **Grok** | xAI device code | Weekly, Extra Usage |

Read-only: it asks for the same minimal scopes as the desktop app and never sends prompts. It notifies you when 50%, 40%, 30%, 20% or 10% of a 5-hour or weekly window remains, and one or two days before a weekly renewal; the gear button opens Settings to grant notification permission, choose which alerts to get, and reorder the providers. Sign-ins are encrypted with an Android Keystore key and excluded from backups. See [docs/android-mobile.md](docs/android-mobile.md).

---

## Supported Providers

| Sign-In Method | Providers |
|---|---|
| **Browser OAuth or Device Code** | **Claude** (5h, Weekly, Reset Grants) · **ChatGPT / Codex** · **Cursor** (Plan + Extra Usage) · **Antigravity** (Gemini & 3P quota groups) · **GitHub Copilot** · **Grok** · **Amp** (Device Code) |
| **API Key** | **Ollama** · **OpenCode** · **OpenRouter** (Management key) · **Z.ai** · **Capy** |

Multiple accounts from the same provider are fully supported. Available metrics reflect exactly what each provider API returns for your plan. See [Provider details](docs/providers.md).

---

## Your Accounts, Your Credentials

You add every account explicitly inside OpenUsage. The app **never** discovers accounts or reads credentials, auth files, logs, SQLite databases, or environment variables belonging to other tools.

| Platform | Credential Storage | Network & Privacy |
|---|---|---|
| **Windows** | Windows **DPAPI** (`DataProtectionScope.CurrentUser`) in `%LOCALAPPDATA%\OpenUsage.Windows\accounts.dat`. | Direct provider API calls only. Zero telemetry. Tokens and response bodies are never written to `errors.log`. |
| **Android Companion** | **Android Keystore** (`AES-256-GCM`) stores only the pairing token — never provider credentials. | Read-only `SnapshotV1` over encrypted LAN (`AES-256-GCM`), encrypted BLE GATT, or strict HTTPS (Tailscale). |
| **Android Mobile (standalone)** | Account list and sign-ins in one **Android Keystore** (`AES-256-GCM`) blob in no-backup storage. | Direct HTTPS calls to each provider only, no redirects followed. Tokens and response bodies are never logged. |
| **macOS** | App-scoped **macOS Keychain** service; metadata in app preferences. | See [macOS privacy documentation](docs/privacy.md). |

---

## OpenUsage for macOS

<p align="center">
  <a href="assets/screenshot.jpg"><img src="assets/screenshot.jpg" alt="OpenUsage macOS menu-bar popover" width="480"></a>
</p>

The native Swift 6 menu-bar edition for macOS 15+ lives in `Sources/OpenUsage/`. Install via [Universal DMG](https://github.com/robinebers/openusage/releases/latest) or Homebrew:

```sh
brew install --cask openusage
```

---

## Build from Source

### Windows (.NET 10 SDK)

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and run from PowerShell:

```powershell
./script/windows.ps1 run       # Build and launch
./script/windows.ps1 test      # Storage, OAuth, LAN/BLE/HTTP Companion, Localization & UI regression checks
./script/windows.ps1 publish   # Self-contained single-file portable executable -> dist/windows/win-x64/OpenUsage.exe
```

### Android Companion (JDK 17 + Android SDK)

```powershell
cd Android
.\gradlew.bat :app:testDebugUnitTest   # Unit + Robolectric + cross-platform crypto tests
.\gradlew.bat :app:assembleDebug       # Debug APK
.\gradlew.bat :app:assembleRelease     # Signed Release APK (requires Android/keystore.properties)
```

### Android Mobile, standalone (JDK 17 + Android SDK)

```sh
cd AndroidStandalone
./gradlew :core:test          # OAuth, loopback, usage mapping and account storage tests (plain JVM)
./gradlew :app:assembleDebug  # Debug APK
```

### macOS (SwiftPM)

```sh
swift build
script/test_quiet.sh
./script/build_and_run.sh
```

> Use `script/test_quiet.sh` on a Mac in active use: UI tests host real windows. The dev bundle uses `com.robinebers.openusage.dev`, isolated from the installed app.

---

## Documentation & Credits

- **Windows:** [Windows guide](docs/windows.md) · [Visual product tour](docs/windows-tour.md) · [Windows changelog](Windows/CHANGELOG.md)
- **macOS & Core:** [macOS behavior guides](docs/README.md) · [Architecture](docs/architecture.md) · [Adding a provider](docs/adding-a-provider.md) · [Provider details](docs/providers.md)
- **Project:** [Engineering conventions](AGENTS.md) · [Contributing](CONTRIBUTING.md) · [Security reporting](SECURITY.md)

The original macOS application was created by [Robin Ebers](https://github.com/robinebers/openusage). This fork adds the native Windows edition, Android Companion app, and multi-transport local/remote sync. Licensed under the [MIT License](LICENSE). The OpenUsage name and logo are covered by the [trademark policy](TRADEMARK.md).

<sub>All screenshots show real application renders with demonstration accounts. [Windows screenshot source](docs/images/windows/README.md).</sub>
