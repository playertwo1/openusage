using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using C = System.Windows.Controls;

namespace OpenUsage.Windows;

public static class LocalizationChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("Localization: " + message);
    }

    public static void Run(string directory)
    {
        // 1. Key parity between en and pt-BR dictionaries.
        var enKeys = AppStrings.EnglishKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var ptKeys = AppStrings.PortugueseKeys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var missingInPt = enKeys.Except(ptKeys, StringComparer.Ordinal).ToArray();
        var extraInPt = ptKeys.Except(enKeys, StringComparer.Ordinal).ToArray();
        Check(missingInPt.Length == 0, $"Missing pt-BR keys: {string.Join(", ", missingInPt)}");
        Check(extraInPt.Length == 0, $"Extra pt-BR keys: {string.Join(", ", extraInPt)}");
        foreach (var key in enKeys)
        {
            Check(!string.IsNullOrWhiteSpace(AppStrings.Get(key, AppLanguage.En)), $"Empty en value for {key}");
            Check(!string.IsNullOrWhiteSpace(AppStrings.Get(key, AppLanguage.PtBr)), $"Empty pt-BR value for {key}");
        }

        // 1b. English error, loopback, and confirmation strings use sentence case.
        Check(AppStrings.Get("Error.HttpRequest", AppLanguage.En) == "Could not reach the provider. Check your internet connection and try again.", "Error.HttpRequest must use sentence case");
        Check(AppStrings.Get("Error.Timeout", AppLanguage.En) == "The request timed out or was cancelled. Try again.", "Error.Timeout must use sentence case");
        Check(AppStrings.Get("Error.Storage", AppLanguage.En) == "Could not save your accounts. Check disk space and folder permissions.", "Error.Storage must use sentence case");
        Check(AppStrings.Get("Error.Crypto", AppLanguage.En) == "Windows could not unlock this app's credentials. Use the Windows account that added them.", "Error.Crypto must use sentence case");
        Check(AppStrings.Get("Error.Generic", AppLanguage.En) == "The operation failed. See the app's error log for the error type.", "Error.Generic must use sentence case");
        Check(AppStrings.Get("Main.Remove.Confirm", AppLanguage.En) == "Remove {0} and its saved credential?", "Main.Remove.Confirm must use sentence case");
        Check(AppStrings.Get("Main.RateLimitWaiting", AppLanguage.En) == "The provider is rate limiting this account. Waiting until {0}.", "Main.RateLimitWaiting must use sentence case");
        Check(AppStrings.Get("Loopback.Complete", AppLanguage.En) == "Sign-in complete. You may close this page.", "Loopback.Complete must use sentence case");

        // 2. Auto culture resolution and fallback.
        Check(AppStrings.ResolveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("pt-BR")) == AppStrings.PtBrCode, "Auto must resolve pt-BR for pt-BR culture");
        Check(AppStrings.ResolveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("pt-PT")) == AppStrings.PtBrCode, "Auto must resolve pt-BR for Portuguese culture");
        Check(AppStrings.ResolveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("en-US")) == AppStrings.EnCode, "Auto must fall back to en for en-US culture");
        Check(AppStrings.ResolveLanguage(AppLanguage.Auto, CultureInfo.GetCultureInfo("fr-FR")) == AppStrings.EnCode, "Auto must fall back to en for non-Portuguese culture");
        Check(AppStrings.ResolveLanguage(AppLanguage.PtBr, CultureInfo.GetCultureInfo("en-US")) == AppStrings.PtBrCode, "Explicit pt-BR must override non-Portuguese OS culture");
        Check(AppStrings.ResolveLanguage(AppLanguage.En, CultureInfo.GetCultureInfo("pt-BR")) == AppStrings.EnCode, "Explicit en must override pt-BR OS culture");

        // 3. Readable missing-key fallback.
        Check(AppStrings.Get("NonExistent.SampleKey", AppLanguage.PtBr) == "NonExistent.SampleKey", "Missing key in pt-BR must fall back to readable key");
        Check(AppStrings.Get("NonExistent.SampleKey", AppLanguage.En) == "NonExistent.SampleKey", "Missing key in en must fall back to readable key");

        // 4. Persistence across AccountStore restarts.
        var locDir = Path.Combine(directory, "localization");
        var store = new AccountStore(locDir);
        Check(store.State.Display.Language == AppLanguage.Auto, "Default language must be Auto");
        store.Edit(s => s.Display.Language = AppLanguage.PtBr);
        Check(new AccountStore(locDir).State.Display.Language == AppLanguage.PtBr, "pt-BR language preference must persist");
        store.Edit(s => s.Display.Language = AppLanguage.En);
        Check(new AccountStore(locDir).State.Display.Language == AppLanguage.En, "en language preference must persist");
        store.Edit(s => s.Display.Language = AppLanguage.Auto);
        Check(new AccountStore(locDir).State.Display.Language == AppLanguage.Auto, "Auto language preference must persist");

        // 5. Quota & alert labels in pt-BR.
        var ptDisplay = new DisplayPreferences { Language = AppLanguage.PtBr, Usage = UsageDisplay.Remaining };
        var usedDisplay = new DisplayPreferences { Language = AppLanguage.PtBr, Usage = UsageDisplay.Used };
        Check(MetricPresentation.Value(new Metric("Session", 70), ptDisplay) == "restam 30%", "Remaining percent must render as 'restam 30%'");
        Check(MetricPresentation.Value(new Metric("Session", 70), usedDisplay) == "70% usado", "Used percent must render as '70% usado'");
        Check(MetricPresentation.Reset(DateTimeOffset.UtcNow.AddMinutes(25), ptDisplay, DateTimeOffset.UtcNow).StartsWith("Reinicia em "), "Countdown reset must localize in pt-BR");

        var fixedReset = new DateTimeOffset(2026, 12, 18, 15, 30, 0, TimeSpan.Zero);
        var enExact = new DisplayPreferences { Language = AppLanguage.En, Reset = ResetDisplay.Exact };
        var ptExact = new DisplayPreferences { Language = AppLanguage.PtBr, Reset = ResetDisplay.Exact };
        Check(DashboardView.FormatReset(fixedReset, enExact) == fixedReset.ToLocalTime().ToString("ddd HH:mm", AppStrings.CultureFor(enExact)),
            "FormatReset must format exact day and time using en-US culture");
        Check(DashboardView.FormatReset(fixedReset, ptExact) == fixedReset.ToLocalTime().ToString("ddd HH:mm", AppStrings.CultureFor(ptExact)),
            "FormatReset must format exact day and time using pt-BR culture");
        var pastReset = DateTimeOffset.UtcNow.AddMinutes(-5);
        Check(DashboardView.FormatReset(pastReset, new DisplayPreferences { Language = AppLanguage.En, Reset = ResetDisplay.Countdown }) == "due",
            "FormatReset must render English due text in countdown mode");
        Check(DashboardView.FormatReset(pastReset, new DisplayPreferences { Language = AppLanguage.PtBr, Reset = ResetDisplay.Countdown }) == "agora",
            "FormatReset must render Portuguese 'agora' due text in countdown mode");

        var alertStore = new AccountStore(Path.Combine(directory, "localization-alerts"));
        var acc = new Account(Guid.NewGuid(), ProviderKind.Claude, "Trabalho", new Credential("token-fixture"));
        alertStore.Add(acc);
        alertStore.Edit(s => { s.Notifications = true; s.Display.Language = AppLanguage.PtBr; });
        var tracker = new UsageAlertTracker();
        var now = DateTimeOffset.UtcNow;
        var alerts = tracker.Evaluate(alertStore, acc, new UsageSnapshot("Max", [new("Session", 70, ResetsAt: now.AddHours(2)), new("Weekly", 70, ResetsAt: now.AddDays(3))]), now);
        Check(alerts.Count == 2, "Alert tracker must evaluate both 5h and weekly windows");
        Check(alerts[0].Body == "5 horas: restam 30%", $"5h alert body mismatch: {alerts[0].Body}");
        Check(alerts[1].Body.Contains("Semanal: restam 30%", StringComparison.Ordinal), $"Weekly alert body mismatch: {alerts[1].Body}");
        Check(alerts[0].Title == "Claude · Trabalho", "Provider and user account alias must remain preserved in alerts");
        alertStore.Edit(s => s.ResetNotifications = true);
        var afterBothResets = now.AddDays(3).AddMinutes(1);
        var ptResetAlerts = tracker.Evaluate(alertStore, acc, new UsageSnapshot("Max", [new("Session", 0, ResetsAt: now.AddHours(7)), new("Weekly", 0, ResetsAt: now.AddDays(10))]), afterBothResets);
        Check(ptResetAlerts.Count == 2 && ptResetAlerts.All(a => !a.Critical && a.Severity == UsageAlertSeverity.Success), "pt-BR reset alerts must emit Success severity for both 5h and weekly windows");
        Check(ptResetAlerts[0].Body == "5 horas reiniciou · restam 100%", $"pt-BR 5h reset body mismatch: {ptResetAlerts[0].Body}");
        Check(ptResetAlerts[1].Body == "Semanal reiniciou · restam 100%", $"pt-BR weekly reset body mismatch: {ptResetAlerts[1].Body}");
        alertStore.Edit(s => { s.Notifications = false; s.ResetNotifications = false; s.UnusedQuotaAlerts = true; });
        var ptUnusedTracker = new UsageAlertTracker();
        var ptUnusedBase = DateTimeOffset.Parse("2026-04-01T12:00:00Z");
        var ptUnusedReset = ptUnusedBase.AddDays(3);
        Check(ptUnusedTracker.Evaluate(alertStore, acc, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: ptUnusedReset), new("Monthly", 20, ResetsAt: ptUnusedReset)]), ptUnusedBase).Count == 0,
            "pt-BR unused-quota alerts must prime silently");
        var ptUnusedAlerts = ptUnusedTracker.Evaluate(alertStore, acc, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: ptUnusedReset), new("Monthly", 20, ResetsAt: ptUnusedReset)]), ptUnusedReset.AddHours(-12));
        Check(ptUnusedAlerts.Count == 2 && ptUnusedAlerts.All(a => a.Severity == UsageAlertSeverity.Warning),
            "pt-BR unused-quota alerts must emit Warning severity for eligible multi-day windows");
        Check(ptUnusedAlerts[0].Body == "Semanal reinicia em 12h · restam 75%", $"pt-BR weekly unused-quota body mismatch: {ptUnusedAlerts[0].Body}");
        Check(ptUnusedAlerts[1].Body == "Mensal reinicia em 12h · restam 80%", $"pt-BR monthly unused-quota body mismatch: {ptUnusedAlerts[1].Body}");
        Check(AppStrings.MetricWindowLabel("Monthly", new DisplayPreferences { Language = AppLanguage.En }) == "Monthly", "English Monthly window label mismatch");
        Check(AppStrings.MetricWindowLabel("Monthly", ptDisplay) == "Mensal", "Portuguese Monthly window label mismatch");

        // 5a0. Credential expiry alert copy in EN and pt-BR (privacy-safe: provider name only).
        alertStore.Edit(s => { s.UnusedQuotaAlerts = false; s.CredentialExpiryAlerts = true; s.Display.Language = AppLanguage.PtBr; });
        var ptExpiryAlert = new UsageAlertTracker().EvaluateCredentialExpiry(alertStore, acc);
        Check(ptExpiryAlert is not null && ptExpiryAlert.Title == "Claude"
            && ptExpiryAlert.Body == "Seu login expirou. Entre novamente no OpenUsage."
            && !ptExpiryAlert.Title.Contains("Trabalho", StringComparison.Ordinal),
            $"pt-BR OAuth credential expiry alert mismatch: {ptExpiryAlert?.Title} | {ptExpiryAlert?.Body}");
        var apiAcc = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Chave Privada", new Credential("sk-or-fixture"));
        alertStore.Add(apiAcc);
        var ptApiExpiryAlert = new UsageAlertTracker().EvaluateCredentialExpiry(alertStore, apiAcc);
        Check(ptApiExpiryAlert is not null && ptApiExpiryAlert.Title == "OpenRouter"
            && ptApiExpiryAlert.Body == "Sua chave de API foi rejeitada. Atualize sua chave de API no OpenUsage."
            && !ptApiExpiryAlert.Title.Contains("Chave Privada", StringComparison.Ordinal),
            $"pt-BR API key credential expiry alert mismatch: {ptApiExpiryAlert?.Title} | {ptApiExpiryAlert?.Body}");
        alertStore.Edit(s => s.Display.Language = AppLanguage.En);
        var enExpiryAlert = new UsageAlertTracker().EvaluateCredentialExpiry(alertStore, acc);
        Check(enExpiryAlert is not null && enExpiryAlert.Title == "Claude"
            && enExpiryAlert.Body == "Your sign-in has expired. Sign in again in OpenUsage.",
            $"EN OAuth credential expiry alert mismatch: {enExpiryAlert?.Title} | {enExpiryAlert?.Body}");
        alertStore.Edit(s => { s.CredentialExpiryAlerts = false; s.Display.Language = AppLanguage.PtBr; });

        // 5a. Paused-account empty state, badge, and inline Resume strings in EN and pt-BR.
        var enPausedDisplay = new DisplayPreferences { Language = AppLanguage.En };
        Check(AppStrings.Get("Dashboard.Empty.TitlePaused", enPausedDisplay) == "All Accounts Are Paused", "English all-paused title mismatch");
        Check(AppStrings.Get("Dashboard.Empty.TitlePaused", ptDisplay) == "Todas as contas estão pausadas", "Portuguese all-paused title mismatch");
        Check(AppStrings.Get("Dashboard.PausedBadge", enPausedDisplay) == "Paused", "English Paused badge mismatch");
        Check(AppStrings.Get("Dashboard.PausedBadge", ptDisplay) == "Pausada", "Portuguese Paused badge mismatch");
        Check(AppStrings.Get("Dashboard.ResumeAction", enPausedDisplay) == "Resume", "English Resume action mismatch");
        Check(AppStrings.Get("Dashboard.ResumeAction", ptDisplay) == "Reativar", "Portuguese Resume action mismatch");
        Check(AppStrings.Format("Dashboard.ResumeActionA11y", enPausedDisplay, "Work") == "Resume Work", "English Resume a11y mismatch");
        Check(AppStrings.Format("Dashboard.ResumeActionA11y", ptDisplay, "Trabalho") == "Reativar Trabalho", "Portuguese Resume a11y mismatch");

        // 5b. Parameterized re-authentication strings in English and Brazilian Portuguese.
        var enDisplay = new DisplayPreferences { Language = AppLanguage.En };
        Check(AppStrings.Format("Reauth.HeadingOAuth", enDisplay, ProviderKind.Codex.Name()) == "Sign In Again to ChatGPT", "English OAuth reauth heading must format provider name");
        Check(AppStrings.Format("Reauth.HeadingApiKey", enDisplay, ProviderKind.OpenRouter.Name()) == "Update OpenRouter API Key", "English API-key reauth heading must format provider name");
        Check(AppStrings.Format("Reauth.HeadingOAuth", ptDisplay, ProviderKind.Codex.Name()) == "Entrar novamente em ChatGPT", "Portuguese OAuth reauth heading must format provider name");
        Check(AppStrings.Format("Reauth.HeadingApiKey", ptDisplay, ProviderKind.OpenRouter.Name()) == "Atualizar chave de API de OpenRouter", "Portuguese API-key reauth heading must format provider name");
        Check(AppStrings.Format("Reauth.DuplicateAccount", enDisplay, ProviderKind.Cursor.Name()).Contains("Cursor"), "English duplicate account error must format provider name");
        Check(AppStrings.Format("Reauth.DuplicateAccount", ptDisplay, ProviderKind.Cursor.Name()).Contains("Cursor"), "Portuguese duplicate account error must format provider name");
        Check(AppStrings.Format("Dashboard.MetricActionsA11y", enDisplay, "Session") == "Session Metric Actions", "English metric actions a11y label must format metric name");
        Check(AppStrings.Format("Dashboard.MetricActionsA11y", ptDisplay, "Session") == "Ações da métrica Session", "Portuguese metric actions a11y label must format metric name");
        Check(AppStrings.Get("Common.Copied", enDisplay) == "Copied", "English copy confirmation must be Copied");
        Check(AppStrings.Get("Common.Copied", ptDisplay) == "Copiado", "Portuguese copy confirmation must be Copiado");
        Check(!string.IsNullOrWhiteSpace(AppStrings.Get("Error.Clipboard", enDisplay))
            && !string.IsNullOrWhiteSpace(AppStrings.Get("Error.Clipboard", ptDisplay))
            && AppStrings.Get("Error.Clipboard", enDisplay) != AppStrings.Get("Error.Clipboard", ptDisplay),
            "Clipboard error message must be localized in both en and pt-BR");

        // 5c. Refresh interval status strings and option labels in English and Brazilian Portuguese.
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.Adaptive }, TimeSpan.FromMinutes(2)) == "Adaptive · every 2 min", "English adaptive 2m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.Adaptive }, TimeSpan.FromMinutes(30)) == "Adaptive · every 30 min", "English adaptive 30m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.Manual }) == "Manual refresh", "English manual refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.OneMinute }) == "Refreshes every minute", "English 1m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.FiveMinutes }) == "Refreshes every 5 minutes", "English 5m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.En, RefreshInterval = RefreshInterval.ThirtyMinutes }) == "Refreshes every 30 minutes", "English 30m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.Adaptive }, TimeSpan.FromMinutes(2)) == "Adaptativo · a cada 2 min", "Portuguese adaptive 2m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.Adaptive }, TimeSpan.FromMinutes(15)) == "Adaptativo · a cada 15 min", "Portuguese adaptive 15m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.Manual }) == "Atualização manual", "Portuguese manual refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.OneMinute }) == "Atualiza a cada minuto", "Portuguese 1m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.FiveMinutes }) == "Atualiza a cada 5 minutos", "Portuguese 5m refresh status mismatch");
        Check(AppStrings.RefreshStatusText(new DisplayPreferences { Language = AppLanguage.PtBr, RefreshInterval = RefreshInterval.FifteenMinutes }) == "Atualiza a cada 15 minutos", "Portuguese 15m refresh status mismatch");
        Check(DisplayPreferences.RefreshIntervalOptions.Select(v => AppStrings.RefreshIntervalOptionLabel(v, enDisplay)).SequenceEqual(["Adaptive", "Manual", "1 min", "2 min", "5 min", "15 min", "30 min"]),
            "English refresh interval option labels must match spec");
        Check(DisplayPreferences.RefreshIntervalOptions.Select(v => AppStrings.RefreshIntervalOptionLabel(v, ptDisplay)).SequenceEqual(["Adaptativo", "Manual", "1 min", "2 min", "5 min", "15 min", "30 min"]),
            "Portuguese refresh interval option labels must match spec");

        // 5d. Mini Widget hints and Companion accessibility strings in English and Brazilian Portuguese.
        foreach (var key in new[]
        {
            "Settings.Group.WorkSchedule",
            "Settings.WorkSchedule",
            "Settings.WorkSchedule.Hint",
            "Settings.ExcludeWeekends",
            "Settings.WorkStartHour",
            "Settings.WorkEndHour",
            "Settings.Group.MiniWidget",
            "Settings.Orientation.Hint",
            "Settings.AlwaysOnTop.Hint",
            "Settings.LockPosition.Hint",
            "Settings.Companion.PairingQrA11y",
            "Settings.GlobalShortcut.Disabled",
            "Settings.GlobalShortcut.DisabledA11y",
            "Settings.GlobalShortcut.Recording",
            "Settings.GlobalShortcut.RecordingA11y",
            "Settings.GlobalShortcut.Disable",
            "Settings.GlobalShortcut.DisableA11y",
            "Settings.GlobalShortcut.Reset",
            "Settings.GlobalShortcut.ResetA11y",
            "Settings.GlobalShortcut.Invalid"
        })
        {
            var enValue = AppStrings.Get(key, enDisplay);
            var ptValue = AppStrings.Get(key, ptDisplay);
            Check(!string.IsNullOrWhiteSpace(enValue) && !string.IsNullOrWhiteSpace(ptValue) && enValue != ptValue,
                $"{key} must have distinct non-empty en and pt-BR translations");
        }
        Check(AppStrings.Format("Settings.GlobalShortcut.CurrentA11y", enDisplay, "Ctrl Shift K") == "Global Shortcut Ctrl Shift K",
            "English global shortcut accessible label must format key combination");
        Check(AppStrings.Format("Settings.GlobalShortcut.CurrentA11y", ptDisplay, "Ctrl Shift K") == "Atalho global Ctrl Shift K",
            "Portuguese global shortcut accessible label must format key combination");
        Check(AppStrings.Format("Settings.GlobalShortcut.Conflict", enDisplay, "Ctrl+Alt+U").Contains("Ctrl+Alt+U", StringComparison.Ordinal),
            "English global shortcut conflict notice must include formatted shortcut");
        Check(AppStrings.Format("Settings.GlobalShortcut.Conflict", ptDisplay, "Ctrl+Alt+U").Contains("Ctrl+Alt+U", StringComparison.Ordinal),
            "Portuguese global shortcut conflict notice must include formatted shortcut");
        Check(AppStrings.Format("Settings.Companion.RevokeDeviceA11y", enDisplay, "Pixel 9") == "Revoke Pixel 9",
            "English paired-device Revoke accessible name must include device label");
        Check(AppStrings.Format("Settings.Companion.RevokeDeviceA11y", ptDisplay, "Pixel 9") == "Revogar Pixel 9",
            "Portuguese paired-device Revoke accessible name must include device label");
        Check(AppStrings.LanguageOptionLabel(AppLanguage.Auto, enDisplay) == "Automatic (Windows)",
            "English Auto language option must render as Automatic (Windows)");
        Check(AppStrings.LanguageOptionLabel(AppLanguage.Auto, ptDisplay) == "Automático (Windows)",
            "Portuguese Auto language option must render as Automático (Windows)");
        Check(AppStrings.Get("Settings.Companion.BluetoothInstruction", enDisplay).Contains("Add via Bluetooth", StringComparison.Ordinal)
            && !AppStrings.Get("Settings.Companion.BluetoothInstruction", enDisplay).Contains("Adicionar por Bluetooth", StringComparison.Ordinal),
            "English Bluetooth pairing instruction must not leak Portuguese text");

        // 5e. Companion paired-devices and credential expiry strings.
        foreach (var key in new[]
        {
            "Settings.Companion.PairedDevices",
            "Settings.CredentialExpiryAlerts",
            "Settings.CredentialExpiryAlerts.Hint",
            "Alert.CredentialExpiryOAuthBody",
            "Alert.CredentialExpiryApiKeyBody",
            "Settings.LowUsageAlerts.SessionWindow",
            "Settings.LowUsageAlerts.SessionWindow.Hint",
            "Settings.LowUsageAlerts.WeeklyWindow",
            "Settings.LowUsageAlerts.WeeklyWindow.Hint",
            "Settings.LowUsageAlerts.Thresholds",
            "Settings.LowUsageAlerts.Thresholds.Hint",
            "Settings.LowUsageAlerts.CustomThresholds",
            "Settings.LowUsageAlerts.CustomThresholds.Hint",
            "Settings.LowUsageAlerts.CustomInputA11y",
            "Settings.LowUsageAlerts.AddCustom",
            "Settings.LowUsageAlerts.CustomInvalid",
            "Settings.LowUsageAlerts.CustomDuplicate"
        })
        {
            var enVal = AppStrings.Get(key, enDisplay);
            var ptVal = AppStrings.Get(key, ptDisplay);
            Check(!string.IsNullOrWhiteSpace(enVal) && !string.IsNullOrWhiteSpace(ptVal) && enVal != ptVal,
                $"{key} must have distinct non-empty en and pt-BR translations");
        }
        Check(AppStrings.Format("Settings.LowUsageAlerts.ThresholdA11y", enDisplay, 30) == "Alert at 30% remaining",
            "English threshold accessible name must format percentage");
        Check(AppStrings.Format("Settings.LowUsageAlerts.ThresholdA11y", ptDisplay, 30) == "Alertar com 30% restante",
            "Portuguese threshold accessible name must format percentage");
        Check(AppStrings.Format("Settings.LowUsageAlerts.RemoveCustomA11y", enDisplay, 25) == "Remove 25% threshold",
            "English custom threshold remove accessible name must format percentage");
        Check(AppStrings.Format("Settings.LowUsageAlerts.RemoveCustomA11y", ptDisplay, 25) == "Remover limite de 25%",
            "Portuguese custom threshold remove accessible name must format percentage");

        // 6. UI Settings check on STA thread: language options, pt-BR copy, and LaunchAtSignIn untouched.
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckSettingsUi(Path.Combine(directory, "localization-ui")); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    private static void CheckSettingsUi(string directory)
    {
        var store = new AccountStore(directory);
        store.Edit(s => s.Display.Language = AppLanguage.PtBr);
        var launchAtLoginChangedCount = 0;
        var shell = new ShellView(store, launchAtLogin: true);
        shell.LaunchAtLoginChanged += _ => launchAtLoginChangedCount++;
        shell.Navigate("Settings");
        Layout(shell);

        var texts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(shell.CurrentSettingsTab == SettingsTab.General, "Fresh Settings navigation must open the General tab");
        Check(texts.Contains("Configurações"), "Settings title must be Configurações");
        Check(texts.Contains("Geral"), "General group must be Geral");
        Check(texts.Contains("Iniciar com o Windows"), "Launch At Sign-In must be Iniciar com o Windows");
        Check(texts.Contains("Ao entrar na sua conta do Windows, o OpenUsage fica na bandeja"), "Launch At Sign-In description must match spec");
        Check(texts.Contains("Idioma"), "Language row must be Idioma");

        foreach (var expectedPtTip in new[] { "Ocultar OpenUsage", "Atualizar uso", "Configurações" })
        {
            var button = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == expectedPtTip);
            Check(Equals(button.ToolTip, expectedPtTip), $"Header button '{expectedPtTip}' must expose matching pt-BR ToolTip");
        }

        var languageBox = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Idioma");
        var options = languageBox.Items.OfType<C.ComboBoxItem>().Select(i => i.Content?.ToString()).ToArray();
        Check(options.SequenceEqual(["Automático (Windows)", "Português (Brasil)", "English"]), "Language options must match spec");

        var refreshBox = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Intervalo de atualização");
        var refreshOptions = refreshBox.Items.OfType<C.ComboBoxItem>().Select(i => i.Content?.ToString()).ToArray();
        Check(refreshOptions.SequenceEqual(["Adaptativo", "Manual", "1 min", "2 min", "5 min", "15 min", "30 min"]), "Refresh interval options must match spec");
        refreshBox.SelectedIndex = 5; // 15 min
        Check(store.State.Display.RefreshInterval == RefreshInterval.FifteenMinutes, "Selecting 15 min must persist RefreshInterval.FifteenMinutes");

        shell.Navigate("Settings", SettingsTab.Display);
        Layout(shell);
        var ptDisplayTexts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(ptDisplayTexts.Contains(AppStrings.Get("Settings.Group.MiniWidget", AppLanguage.PtBr)), "Mini Widget group must localize in pt-BR");
        Check(ptDisplayTexts.Contains(AppStrings.Get("Settings.Orientation.Hint", AppLanguage.PtBr)), "Orientation hint must render in pt-BR");
        Check(ptDisplayTexts.Contains(AppStrings.Get("Settings.AlwaysOnTop.Hint", AppLanguage.PtBr)), "Always On Top hint must render in pt-BR");
        Check(ptDisplayTexts.Contains(AppStrings.Get("Settings.LockPosition.Hint", AppLanguage.PtBr)), "Lock Position hint must render in pt-BR");

        shell.Navigate("Settings", SettingsTab.Updates);
        Layout(shell);
        var ptUpdateTexts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(ptUpdateTexts.Contains(AppStrings.Get("Settings.Group.Updates", AppLanguage.PtBr)), "Updates group must localize in pt-BR");

        // Switch back to General, change to English via UI ComboBox, and verify General reloads in place without firing LaunchAtLoginChanged.
        shell.Navigate("Settings", SettingsTab.General);
        Layout(shell);
        languageBox = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Idioma");
        languageBox.SelectedIndex = 2; // English
        Layout(shell);
        Check(store.State.Display.Language == AppLanguage.En, "Selecting English in Idioma must persist AppLanguage.En");
        Check(shell.CurrentSettingsTab == SettingsTab.General, "Switching language must reload General tab in place");
        Check(launchAtLoginChangedCount == 0, "Changing language must never toggle or alter LaunchAtSignIn");
        var enTexts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(enTexts.Contains("Settings") && enTexts.Contains("Launch At Sign-In") && enTexts.Contains("Refresh Interval"), "Settings must update live to English");
        var enLanguageBox = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Language");
        var enOptions = enLanguageBox.Items.OfType<C.ComboBoxItem>().Select(i => i.Content?.ToString()).ToArray();
        Check(enOptions.SequenceEqual(["Automatic (Windows)", "Português (Brasil)", "English"]), "English language options must display Automatic (Windows)");

        shell.Navigate("Settings", SettingsTab.Display);
        Layout(shell);
        var enDisplayTexts = Descendants(shell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(enDisplayTexts.Contains(AppStrings.Get("Settings.Group.MiniWidget", AppLanguage.En)), "Mini Widget group must update live to English");
        Check(enDisplayTexts.Contains(AppStrings.Get("Settings.Orientation.Hint", AppLanguage.En)), "Orientation hint must update live to English");
        Check(enDisplayTexts.Contains(AppStrings.Get("Settings.AlwaysOnTop.Hint", AppLanguage.En)), "Always On Top hint must update live to English");
        Check(enDisplayTexts.Contains(AppStrings.Get("Settings.LockPosition.Hint", AppLanguage.En)), "Lock Position hint must update live to English");
        foreach (var expectedEnTip in new[] { "Hide OpenUsage", "Refresh Usage", "Settings" })
        {
            var button = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == expectedEnTip);
            Check(Equals(button.ToolTip, expectedEnTip), $"Header button '{expectedEnTip}' must update ToolTip to English");
        }
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new System.Windows.Size(440, 800));
        element.Arrange(new Rect(0, 0, 440, 800));
        element.UpdateLayout();
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
