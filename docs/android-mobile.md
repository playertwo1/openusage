# OpenUsage Mobile (standalone Android)

A separate Android app in `AndroidStandalone/`. It does not talk to the desktop, Windows, or Companion apps:
each account signs in on the phone and the app reads usage from the provider's own API.

## Accounts

Tap **Adicionar conta**, pick a provider, and finish the sign-in:

| Provider | How you sign in |
|---|---|
| ChatGPT | Approve the device code and return to Mobile. Alternatively, choose **Entrar pelo navegador sem código** for the localhost:1455 flow. |
| Claude | The claude.ai page opens in your browser and returns to the app on a local port. If the page shows a code instead, paste it in the app. |
| Antigravity | The Google page opens in your browser and returns to the app on `localhost:51121`. |
| Grok | You get a code to enter on the xAI page. |

The app opens sign-in links only in apps registered as browsers. The local callback page offers a button
targeting the OpenUsage Mobile package. If the browser blocks that button, use Android Back. For device
codes, return manually after approving. Approval polling resumes when Mobile is in the foreground. If Firefox suggests another app for localhost, choose **Permanecer no Firefox**.

If the browser can't reach the app (it shows "can't connect"), copy the whole address from the address bar
and paste it into the sign-in dialog. The app checks that it belongs to the sign-in you started.

Android Back does not cancel a sign-in in progress; use **Cancelar**. If Android closes the app while the browser is
open, reopening Mobile within 15 minutes continues the same browser sign-in. Its progress is stored encrypted, like
the accounts, and is erased when the sign-in ends.

Signing in to an account that is already in the list replaces its sign-in. New accounts go to the bottom.
**Remover conta** in the card's menu deletes the sign-in from the phone.

## What it reads

The same endpoints and scopes as the desktop app (see [Providers](providers.md)), read-only:

- ChatGPT: `/backend-api/wham/usage`.
- Claude: `/api/oauth/usage`, plus `/api/oauth/profile` once an hour for the plan.
- Antigravity: Cloud Code `loadCodeAssist` (plan, hourly) and `retrieveUserQuotaSummary`.
- Grok: the Grok CLI proxy's billing endpoint, plus settings once an hour for the plan.

Limit resets are counted for ChatGPT only; this app never spends one.

## Refreshing

The app refreshes when you open it (if a value is over a minute old), when you tap refresh, and about every
30 minutes in the background while there is a network. Access tokens are renewed five minutes before they
expire, and once more if the provider rejects one early. A failed refresh keeps the last values and shows the
reason on the card. After a rate limit the account waits before reading again: an hour for Claude, 15 minutes
for the others. An account is never refreshed twice at once, so a single-use refresh token is never spent twice.

A renewed sign-in is saved before usage is read, so closing the app halfway doesn't sign the account out. When the
provider refuses to renew one (`invalid_grant`), the card shows **Entrar de novo**, which signs in again and keeps
the account's history. The same action is always in the account's menu.

If the saved accounts can't be decrypted (for example after the Keystore key was reset), the list starts empty
with a message, and you add the accounts again.

## Alerts

When a usage window (Session, Weekly, and the other percentage rows) reaches 50%, 40%, 30%, 20%, or 10% remaining,
the app posts an account-specific notification. Each threshold fires once per reset window. Weekly limits also
get reminders two days and one day before renewal. The first read after adding an account never sends a quota
threshold alert. On Android 13 and later the app asks for notification permission once you have an account;
without it no alerts are shown. The lock screen shows only a generic alert title.

The gear button opens Settings. It shows whether Android allows notifications, asks for the permission (or opens
the system notification screen once Android stops asking), and sends a test notification. It also turns all
alerts, 5-hour alerts, weekly alerts, each remaining-quota threshold, and the two-day and one-day renewal
reminders on or off. Everything starts on. The main screen shows a warning card while notifications are blocked.

## Provider Order and Appearance

Accounts are grouped by provider inside a shared card per provider. When multiple accounts are connected,
the top screen shows a summary strip (account count, lowest remaining quota, and earliest reset) and
provider filter pills when two or more providers are present. By default a provider's group appears where
its first account was added. With two or more providers, Settings shows **Ordem dos Provedores** with up
and down buttons; the order is saved on the phone and new providers go after the ones already ordered.
Settings also includes **Aparência** to switch between **OLED**, **Grafite**, and **Claro** themes.

The expanded account card keeps up to 14 days of usage readings and plots weekly-limit history. After at least two
hours of observations in the same reset window, it estimates daily usage and whether the current pace will last
until renewal. This is an estimate from observed provider percentages, not a provider guarantee.

## Storage

The account list, sign-ins included, is one AES-256-GCM file whose key stays in the Android Keystore. It lives in
no-backup storage and is excluded from cloud backup and device transfer, so a new phone needs a new sign-in.
Logs carry the provider name and HTTP status only, never tokens or response bodies.

## Caveats

The app signs in with the same public OAuth clients the desktop app uses (Claude Code, Codex CLI, Antigravity,
Grok CLI). If a provider stops accepting those clients outside their own tools, sign-in or refresh fails with
the provider's error.
