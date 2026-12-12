# OpenUsage Mobile (standalone Android)

An Android app that signs in to ChatGPT, Claude, Antigravity and Grok directly on the phone and shows their
usage limits. It is independent of the desktop app, the Windows app and the Android Companion in `Android/`.
Behavior is documented in [docs/android-mobile.md](../docs/android-mobile.md).

## Modules

- `core/` — plain Kotlin (JVM): OAuth sign-in (PKCE + loopback, device codes), token refresh, usage reads and
  mapping, and the account repository. No Android dependency, so its tests run anywhere with a JDK.
- `app/` — Jetpack Compose UI, Android Keystore storage, quota notifications, weekly usage charts, and `WorkManager` background checks.

Quota alerts notify once per account and reset window when 50%, 40%, 30%, 20%, or 10% remains. Weekly limits also get reminders about two days and one day before renewal. The expanded account card plots collected weekly usage and estimates whether the current pace will last until renewal; estimates appear after at least two hours of history. Settings (gear button) grants notification permission, sends a test notification, and turns 5-hour alerts, weekly alerts, each threshold and each renewal reminder on or off.

The provider logic mirrors `Sources/OpenUsage/Services/*ProviderLogins.swift` and
`Windows/OpenUsage.Windows/UsageService.cs` / `UsageMappers*.cs`. When a provider changes there, change it here too.

## Build

```sh
./gradlew :core:test          # JVM tests
./gradlew :app:assembleDebug  # needs the Android SDK (ANDROID_HOME or local.properties)
```

CI builds the debug APK on every pull request that touches this folder (`.github/workflows/android-mobile.yml`)
and uploads it as the `openusage-mobile-debug-apk` artifact. `:app:testDebugUnitTest` also renders the main
screens with demonstration data into `app/screenshots/` (Robolectric + Roborazzi), uploaded as
`openusage-mobile-screenshots`.

Release signing reads `keystore.properties` or the `OPENUSAGE_MOBILE_*` environment variables, like the Companion.
