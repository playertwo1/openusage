using System.Drawing;

namespace OpenUsage.Windows;

public static class TrayIconChecks
{
    public static void Run(string directory)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckAll(directory); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception("Windows Tray Icon Regression Checks Failed", failure);
    }

    private static void CheckAll(string directory)
    {
        CheckTightestWindowSelection(directory);
        CheckFallbackPinnedMetric(directory);
        CheckSeverityAndPaletteRendering();
        CheckSignatureGatingAndStaticFallback(directory);
        CheckRepeatedIconLifecycleAndDestroyIcon();
    }

    private static void CheckTightestWindowSelection(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "tray-selection"));
        var a1 = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work", new Credential("token-1"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Personal", new Credential("token-2"));
        var disabled = new Account(Guid.NewGuid(), ProviderKind.Codex, "Paused", new Credential("token-3"));
        store.Add(a1);
        store.Add(a2);
        store.Add(disabled);
        store.SetEnabled(disabled.Id, false);
        store.Edit(s =>
        {
            s.Display.Usage = UsageDisplay.Remaining;
            s.Display.SetWarningLeft(30);
            s.Display.SetCriticalLeft(15);
        });

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Snapshot = new("Pro", [new("Session", 40), new("Weekly", 80)]) },
            [a2.Id] = new() { Snapshot = new("Max", [new("Session", 88), new("Weekly", 25)]) },
            [disabled.Id] = new() { Snapshot = new("Pro", [new("Session", 99), new("Weekly", 99)]) }
        };

        var model = TrayIconRenderer.BuildModel(store, statuses, new Size(16, 16));
        Check(model is not null, "Enabled Accounts With Session And Weekly Must Produce A Tray Model");
        Check(model!.Value.Top is { } top && Math.Abs(top.FillPercent - 12) < 0.01 && top.Severity == "Danger" && top.BaseTone == "S5h",
            "Tightest Session Window Must Pick Account 2 (88% Used / 12% Left -> Danger) And Ignore Disabled Account");
        Check(model.Value.Bottom is { } bottom && Math.Abs(bottom.FillPercent - 20) < 0.01 && bottom.Severity == "Warning" && bottom.BaseTone == "Swk",
            "Tightest Weekly Window Must Pick Account 1 (80% Used / 20% Left -> Warning) And Ignore Disabled Account");

        // Hidden metric must be ignored when selecting tightest window.
        store.Edit(s => s.Hidden.Add(AccountStore.MetricKey(a2.Id, "Session")));
        var afterHide = TrayIconRenderer.BuildModel(store, statuses, new Size(16, 16));
        Check(afterHide?.Top is { } unhiddenTop && Math.Abs(unhiddenTop.FillPercent - 60) < 0.01 && unhiddenTop.Severity == "Foreground",
            "Hidden Session Metric Must Be Ignored When Selecting Tightest Window");

        // UsageDisplay.Used must flip fill percentage from remaining to used without changing severity.
        store.Edit(s => s.Display.Usage = UsageDisplay.Used);
        var usedMode = TrayIconRenderer.BuildModel(store, statuses, new Size(16, 16));
        Check(usedMode?.Top is { } usedTop && Math.Abs(usedTop.FillPercent - 40) < 0.01 && usedTop.Severity == "Foreground",
            "UsageDisplay.Used Must Report Used Percentage For Bar Fill");
        Check(usedMode?.Bottom is { } usedBottom && Math.Abs(usedBottom.FillPercent - 80) < 0.01 && usedBottom.Severity == "Warning",
            "UsageDisplay.Used Must Keep Severity Thresholds Based On Remaining Quota");
    }

    private static void CheckFallbackPinnedMetric(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "tray-fallback"));
        var cursor = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Cursor", new Credential("token-cursor"));
        var openRouter = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Router", new Credential("token-router"));
        store.Add(cursor);
        store.Add(openRouter);
        store.Edit(s => s.Display.Usage = UsageDisplay.Remaining);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [cursor.Id] = new()
            {
                Snapshot = new("Pro", [new("Cursor Models", 35), new("Other Models", 75), new("Plan", 0, Text: "Pro")])
            },
            [openRouter.Id] = new()
            {
                Snapshot = new("Standard", [new("Balance", 20, 100, "usd")])
            }
        };

        var model = TrayIconRenderer.BuildModel(store, statuses, new Size(16, 16));
        Check(model is not null, "Pinned Numeric Metrics Must Act As Fallback When No Session Or Weekly Exists");
        Check(model!.Value.Top is { } fallback && Math.Abs(fallback.FillPercent - 25) < 0.01 && fallback.Severity == "Warning" && fallback.BaseTone == "Accent",
            "Fallback Must Select Tightest Pinned Numeric Metric (Other Models 75% Used / 25% Left)");
        Check(model.Value.Bottom is null, "Fallback Without Session Or Weekly Must Render A Single Bar");

        // Text-only metrics must return null so the static icon is restored.
        var textOnlyStatuses = new Dictionary<Guid, AccountStatus>
        {
            [cursor.Id] = new() { Snapshot = new("Pro", [new("Status", 0, Text: "Active")]) }
        };
        Check(TrayIconRenderer.BuildModel(store, textOnlyStatuses, new Size(16, 16)) is null,
            "Text-Only Metrics Must Fall Back To Static Tray Icon");
    }

    private static void CheckSeverityAndPaletteRendering()
    {
        var darkPalette = TrayIconRenderer.ResolvePalette(lightTaskbar: false, highContrast: false);
        var lightPalette = TrayIconRenderer.ResolvePalette(lightTaskbar: true, highContrast: false);
        var highContrastPalette = TrayIconRenderer.ResolvePalette(lightTaskbar: false, highContrast: true);

        Check(darkPalette.S5h == Color.FromArgb(0x9A, 0x78, 0xFF) && darkPalette.Swk == Color.FromArgb(0x36, 0xD9, 0x8B),
            "Dark Taskbar Palette Must Match PresentationTheme DarkColors");
        Check(lightPalette.S5h == Color.FromArgb(0x9B, 0x30, 0xD0) && lightPalette.Swk == Color.FromArgb(0x08, 0x7F, 0x48),
            "Light Taskbar Palette Must Match PresentationTheme LightColors");
        Check(highContrastPalette.Track == SystemColors.Window && highContrastPalette.Border == SystemColors.WindowText && highContrastPalette.S5h == SystemColors.Highlight,
            "HighContrast Palette Must Use SystemColors");

        var warnBar = new TrayBar(25, 4, "Warning", "S5h");
        var dangerBar = new TrayBar(10, 2, "Danger", "Swk");
        var normalSession = new TrayBar(70, 8, "Foreground", "S5h");
        var normalWeekly = new TrayBar(60, 7, "Foreground", "Swk");

        Check(TrayIconRenderer.ResolveBarColor(warnBar, darkPalette) == darkPalette.Warning, "Warning Severity Must Use Warning Color");
        Check(TrayIconRenderer.ResolveBarColor(dangerBar, darkPalette) == darkPalette.Danger, "Danger Severity Must Use Danger Color");
        Check(TrayIconRenderer.ResolveBarColor(normalSession, darkPalette) == darkPalette.S5h, "Normal Session Must Use S5h Color");
        Check(TrayIconRenderer.ResolveBarColor(normalWeekly, lightPalette) == lightPalette.Swk, "Normal Weekly Must Use Swk Color");

        // Verify DPI-aware bitmap rendering and expected bar pixel colors.
        foreach (var dimension in new[] { 16, 24, 32 })
        {
            var size = new Size(dimension, dimension);
            var innerWidth = TrayIconRenderer.ComputeInnerWidth(size);
            var model = new TrayQuotaModel(
                new TrayBar(100, innerWidth, "Foreground", "S5h"),
                new TrayBar(100, innerWidth, "Danger", "Swk"));

            using var bmp = TrayIconRenderer.RenderBitmap(model, size, lightTaskbar: false, highContrast: false);
            Check(bmp.Width == dimension && bmp.Height == dimension, $"Rendered Bitmap Must Match {dimension}x{dimension}");
            var topSample = bmp.GetPixel(dimension / 2, dimension / 4);
            var bottomSample = bmp.GetPixel(dimension / 2, dimension * 3 / 4);
            Check(topSample.ToArgb() == darkPalette.S5h.ToArgb(), $"Top Bar Center Pixel Must Match S5h At {dimension}x{dimension}");
            Check(bottomSample.ToArgb() == darkPalette.Danger.ToArgb(), $"Bottom Bar Center Pixel Must Match Danger At {dimension}x{dimension}");
        }
    }

    private static void CheckSignatureGatingAndStaticFallback(string directory)
    {
        var originalTaskbarReader = TrayIconRenderer.SystemLightTaskbarReader;
        var originalHighContrastReader = TrayIconRenderer.HighContrastReader;
        var simulatedLightTaskbar = false;
        try
        {
            TrayIconRenderer.SystemLightTaskbarReader = () => simulatedLightTaskbar;
            TrayIconRenderer.HighContrastReader = () => false;
            TrayIconRenderer.InvalidateThemeCache();

            var store = new AccountStore(Path.Combine(directory, "tray-gating-icon"));
            var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work", new Credential("fixture-token"));
            store.Add(account);
            store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.MiniWidget = false; s.Display.Usage = UsageDisplay.Remaining; });

            using var api = new Api();
            using var form = new MainForm(store, api, background: true);

            // Loading state (no snapshot): must use static form icon.
            Check(ReferenceEquals(form.CurrentTrayIcon, form.Icon), "Loading State Must Use Static App Icon");
            var updatesWhileLoading = form.TrayIconUpdateCount;
            form.Render();
            Check(form.TrayIconUpdateCount == updatesWhileLoading, "Repeated Loading Renders Must Skip Tray Icon Updates");

            // Errored state (no snapshot): must keep static form icon.
            form.Statuses[account.Id] = new() { Error = "Network failed" };
            form.Render();
            Check(ReferenceEquals(form.CurrentTrayIcon, form.Icon), "Errored Account Without Snapshot Must Keep Static App Icon");

            // Valid snapshot: must switch to dynamic icon.
            form.Statuses[account.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 40), new("Weekly", 50)]),
                FetchedAt = DateTimeOffset.UtcNow
            };
            form.Render();
            Check(form.CurrentTrayIcon is not null && !ReferenceEquals(form.CurrentTrayIcon, form.Icon),
                "Valid Numeric Snapshot Must Render Dynamic Tray Icon");
            var updatesAfterLive = form.TrayIconUpdateCount;
            var iconInstanceBeforeNoOp = form.CurrentTrayIcon;

            // Unchanged render must skip regeneration.
            for (var i = 0; i < 4; i++) form.Render();
            Check(form.TrayIconUpdateCount == updatesAfterLive && ReferenceEquals(form.CurrentTrayIcon, iconInstanceBeforeNoOp),
                "Unchanged Renders Must Not Regenerate Dynamic Tray Icon");

            // Tiny sub-pixel change must keep quantized signature and skip regeneration.
            form.Statuses[account.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 40.05), new("Weekly", 50)]),
                FetchedAt = DateTimeOffset.UtcNow
            };
            form.Render();
            Check(form.TrayIconUpdateCount == updatesAfterLive,
                "Sub-Quantization Quota Delta Must Skip Tray Icon Regeneration");

            // Material change must regenerate icon.
            form.Statuses[account.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 88), new("Weekly", 50)]),
                FetchedAt = DateTimeOffset.UtcNow
            };
            form.Render();
            Check(form.TrayIconUpdateCount == updatesAfterLive + 1 && !ReferenceEquals(form.CurrentTrayIcon, iconInstanceBeforeNoOp),
                "Quota Change Crossing Quantized Bar Width Or Severity Must Regenerate Tray Icon");

            // Taskbar theme change + invalidation must regenerate icon.
            var updatesBeforeTheme = form.TrayIconUpdateCount;
            simulatedLightTaskbar = true;
            TrayIconRenderer.InvalidateThemeCache();
            form.InvalidateSignatures();
            form.Render();
            Check(form.TrayIconUpdateCount == updatesBeforeTheme + 1,
                "Taskbar Theme Change And InvalidateSignatures Must Regenerate Tray Icon");

            // Disabling all accounts must restore static icon.
            store.SetEnabled(account.Id, false);
            form.Render();
            Check(ReferenceEquals(form.CurrentTrayIcon, form.Icon),
                "Disabling All Accounts Must Restore Static App Icon");
        }
        finally
        {
            TrayIconRenderer.SystemLightTaskbarReader = originalTaskbarReader;
            TrayIconRenderer.HighContrastReader = originalHighContrastReader;
            TrayIconRenderer.InvalidateThemeCache();
        }
    }

    private static void CheckRepeatedIconLifecycleAndDestroyIcon()
    {
        var destroyedHandles = new List<IntPtr>();
        var model = new TrayQuotaModel(
            new TrayBar(65, 8, "Foreground", "S5h"),
            new TrayBar(20, 3, "Warning", "Swk"));

        for (var i = 0; i < 200; i++)
        {
            using var icon = TrayIconRenderer.RenderIcon(
                model,
                new Size(16, 16),
                lightTaskbar: i % 2 == 0,
                highContrast: false,
                destroyIcon: handle =>
                {
                    destroyedHandles.Add(handle);
                    return WindowsIntegration.DestroyIcon(handle);
                });
            Check(icon.Width == 16 && icon.Height == 16, "Generated Icon Must Have Expected Dimensions");
        }
        Check(destroyedHandles.Count == 200 && destroyedHandles.All(h => h != IntPtr.Zero),
            "Every Rendered Tray Icon Must Free Its Temporary Native HICON Via DestroyIcon");

        // Verify DestroyIcon still executes in finally when Clone throws.
        var cleanedUpAfterThrow = false;
        var threw = false;
        try
        {
            _ = TrayIconRenderer.CreateIconFromHandle(
                new IntPtr(0x1234),
                _ => throw new InvalidOperationException("Simulated clone failure"),
                handle =>
                {
                    cleanedUpAfterThrow = handle == new IntPtr(0x1234);
                    return true;
                });
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Check(threw && cleanedUpAfterThrow, "DestroyIcon Must Still Run In Finally When Icon Cloning Throws");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
