# OpenUsage Mobile (standalone Android)

A separate Android app in `AndroidStandalone/`. It does not talk to the desktop, Windows, or Companion apps:
each account signs in on the phone and the app reads usage from the provider's own API.

## Accounts

Tap **Adicionar conta**, pick a provider, and finish the sign-in:

| Provider | How you sign in |
|---|---|
| ChatGPT | The OpenAI page opens in your browser and returns to the app on `localhost:1455`. If that port is taken, or you tap **Entrar com código de dispositivo**, you get a code to enter at auth.openai.com instead. |
| Claude | The claude.ai page opens in your browser and returns to the app on a local port. If the page shows a code instead, paste it in the app. |
| Antigravity | The Google page opens in your browser and returns to the app on `localhost:51121`. |
| Grok | You get a code to enter on the xAI page. |

If the browser can't reach the app (it shows "can't connect"), copy the whole address from the address bar
and paste it into the sign-in dialog. The app checks that it belongs to the sign-in you started.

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
reason on the card.

## Storage

The account list, sign-ins included, is one AES-256-GCM file whose key stays in the Android Keystore. It lives in
no-backup storage and is excluded from cloud backup and device transfer, so a new phone needs a new sign-in.
Logs carry the provider name and HTTP status only, never tokens or response bodies.

## Caveats

The app signs in with the same public OAuth clients the desktop app uses (Claude Code, Codex CLI, Antigravity,
Grok CLI). If a provider stops accepting those clients outside their own tools, sign-in or refresh fails with
the provider's error.
