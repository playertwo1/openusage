using System.Windows;
using System.Windows.Automation;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using C = System.Windows.Controls;
using P = System.Windows.Controls.Primitives;
using S = System.Windows.Shapes;

namespace OpenUsage.Windows;

public static class PerformanceChecks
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
        if (failure is not null) throw new Exception("Windows Performance Regression Checks Failed", failure);
    }

    private static void CheckAll(string directory)
    {
        CheckRegistryCache();
        CheckPreferenceEventCategoryFiltering();
        CheckThemeResourceCache();
        CheckIconCache();
        CheckHiddenRenderGating(directory);
        CheckDashboardAndMainFormRenderGating(directory);
        CheckEditDisplaySingleRender(directory);
        CheckTrayMenuSignatureGating(directory);
        CheckMiniWidgetAndRegionGating(directory);
    }

    private static void CheckPreferenceEventCategoryFiltering()
    {
        var originalReader = PresentationTheme.SystemDarkReader;
        var simulatedDark = true;
        var raised = 0;
        void OnChanged() => raised++;
        PresentationTheme.SystemThemeChanged += OnChanged;
        try
        {
            PresentationTheme.SystemDarkReader = () => simulatedDark;
            PresentationTheme.InvalidateSystemThemeCache();
            var systemPrefs = new DisplayPreferences { Theme = ColorTheme.System };

            if (!SystemParameters.HighContrast)
            {
                Check(PresentationTheme.IsDark(systemPrefs), "Initial System Dark Mode Must Be True");
                var readsAfterPrime = PresentationTheme.RegistryReadCount;
                simulatedDark = false;

                foreach (var nonTheme in new[]
                {
                    Microsoft.Win32.UserPreferenceCategory.Desktop,
                    Microsoft.Win32.UserPreferenceCategory.Icon,
                    Microsoft.Win32.UserPreferenceCategory.Keyboard,
                    Microsoft.Win32.UserPreferenceCategory.Locale,
                    Microsoft.Win32.UserPreferenceCategory.Menu,
                    Microsoft.Win32.UserPreferenceCategory.Mouse,
                    Microsoft.Win32.UserPreferenceCategory.Power,
                    Microsoft.Win32.UserPreferenceCategory.Screensaver,
                    Microsoft.Win32.UserPreferenceCategory.Window
                })
                {
                    Check(!PresentationTheme.IsThemePreferenceCategory(nonTheme), $"Non-theme category {nonTheme} must be filtered out");
                    PresentationTheme.HandleUserPreferenceChanged(nonTheme);
                }

                Check(raised == 0, "Non-theme UserPreferenceCategory events must not raise SystemThemeChanged");
                Check(PresentationTheme.IsDark(systemPrefs) && PresentationTheme.RegistryReadCount == readsAfterPrime,
                    "Non-theme UserPreferenceCategory events must not invalidate cached system theme");

                foreach (var themeCategory in new[]
                {
                    Microsoft.Win32.UserPreferenceCategory.General,
                    Microsoft.Win32.UserPreferenceCategory.Color,
                    Microsoft.Win32.UserPreferenceCategory.Accessibility,
                    Microsoft.Win32.UserPreferenceCategory.VisualStyle
                })
                {
                    Check(PresentationTheme.IsThemePreferenceCategory(themeCategory), $"Theme category {themeCategory} must be accepted");
                    var before = raised;
                    PresentationTheme.HandleUserPreferenceChanged(themeCategory);
                    Check(raised == before + 1, $"Theme category {themeCategory} must raise SystemThemeChanged once");
                }

                Check(!PresentationTheme.IsDark(systemPrefs) && PresentationTheme.RegistryReadCount == readsAfterPrime + 1,
                    "Theme UserPreferenceCategory event must invalidate cache and re-read system theme");
            }
        }
        finally
        {
            PresentationTheme.SystemThemeChanged -= OnChanged;
            PresentationTheme.SystemDarkReader = originalReader;
            PresentationTheme.InvalidateSystemThemeCache();
        }
    }

    private static void CheckRegistryCache()
    {
        var originalReader = PresentationTheme.SystemDarkReader;
        var simulatedDark = true;
        try
        {
            PresentationTheme.SystemDarkReader = () => simulatedDark;
            PresentationTheme.InvalidateSystemThemeCache();
            var systemPrefs = new DisplayPreferences { Theme = ColorTheme.System };

            var readsBefore = PresentationTheme.RegistryReadCount;
            if (!SystemParameters.HighContrast)
            {
                Check(PresentationTheme.IsDark(systemPrefs), "System Dark Mode Must Read Initial Value");
                var readsAfterFirst = PresentationTheme.RegistryReadCount;
                Check(readsAfterFirst == readsBefore + 1, "Initial System Theme Check Must Perform One Registry Read");

                simulatedDark = false;
                for (var i = 0; i < 4; i++)
                    Check(PresentationTheme.IsDark(systemPrefs), "Cached System Theme Must Avoid Repeated Registry Reads");
                Check(PresentationTheme.RegistryReadCount == readsAfterFirst, "Repeated System Theme Checks Must Perform Zero Additional Registry Reads");

                PresentationTheme.InvalidateSystemThemeCache();
                Check(!PresentationTheme.IsDark(systemPrefs), "Invalidating System Theme Cache Must Pick Up Updated System Theme");
                Check(PresentationTheme.RegistryReadCount == readsAfterFirst + 1, "System Theme Cache Must Re-Read Exactly Once After Invalidation");
                Check(!PresentationTheme.IsDark(systemPrefs), "Re-Cached System Theme Must Remain Stable");
                Check(PresentationTheme.RegistryReadCount == readsAfterFirst + 1, "Subsequent Checks After Invalidation Must Reuse Cached Value");
            }
        }
        finally
        {
            PresentationTheme.SystemDarkReader = originalReader;
            PresentationTheme.InvalidateSystemThemeCache();
        }
    }

    private static void CheckThemeResourceCache()
    {
        var light = new DisplayPreferences { Theme = ColorTheme.Light };
        var dark = new DisplayPreferences { Theme = ColorTheme.Dark };
        var first = new C.Border();
        var second = new C.Border();

        PresentationTheme.Apply(first, light);
        var parsesAfterLight = PresentationTheme.XamlParseCount;
        PresentationTheme.Apply(second, light);
        PresentationTheme.Apply(first, light);
        Check(PresentationTheme.XamlParseCount == parsesAfterLight, "Repeated PresentationTheme.Apply For Light Must Not Reparse XAML");
        Check(first.Resources.MergedDictionaries.Count == 1 && second.Resources.MergedDictionaries.Count == 1,
            "Cached Theme Dictionary Must Be Attached Via MergedDictionaries");
        Check(!ReferenceEquals(first.Resources, second.Resources) && ReferenceEquals(first.Resources.MergedDictionaries[0], second.Resources.MergedDictionaries[0]),
            "Different Roots Must Share The Cached Theme Dictionary Through Separate Wrapper Dictionaries");
        Check(ReferenceEquals(TextElement.GetFontFamily(first), TextElement.GetFontFamily(second)),
            "PresentationTheme.Apply Must Reuse A Static FontFamily Instance");

        PresentationTheme.Apply(first, dark);
        var parsesAfterDark = PresentationTheme.XamlParseCount;
        PresentationTheme.Apply(second, dark);
        PresentationTheme.Apply(first, dark);
        Check(PresentationTheme.XamlParseCount == parsesAfterDark, "Repeated PresentationTheme.Apply For Dark Must Not Reparse XAML");
        Check(ReferenceEquals(first.Resources.MergedDictionaries[0], second.Resources.MergedDictionaries[0]),
            "Dark Theme Roots Must Share The Cached Dark Dictionary");

        if (!SystemParameters.HighContrast)
        {
            Check(((SolidColorBrush)PresentationTheme.Brush(first, "Background")).Color.R < 80, "Dark Theme Background Must Apply");
            PresentationTheme.Apply(first, light);
            Check(PresentationTheme.XamlParseCount == parsesAfterDark, "Switching Back To Cached Light Theme Must Not Reparse XAML");
            Check(((SolidColorBrush)PresentationTheme.Brush(first, "Background")).Color.R > 200, "Light Theme Background Must Apply");
        }
    }

    private static void CheckIconCache()
    {
        var firstGlyph = (C.Viewbox)PresentationTheme.Icon("Up", 16);
        var glyphParsesAfterFirst = PresentationTheme.IconParseCount;
        Check(glyphParsesAfterFirst > 0, "Icon Must Parse Geometry On First Use");

        var secondGlyph = (C.Viewbox)PresentationTheme.Icon("up", 20);
        Check(PresentationTheme.IconParseCount == glyphParsesAfterFirst, "Repeated Icon Calls Must Reuse Cached Geometry Regardless Of Case");
        Check(!ReferenceEquals(firstGlyph, secondGlyph), "Each Icon Call Must Return A Distinct Viewbox");
        Check(firstGlyph.Width == 16 && secondGlyph.Width == 20, "Icon Must Preserve Per-Call Sizing");

        var firstGlyphPath = ((C.Canvas)firstGlyph.Child).Children.OfType<S.Path>().Single();
        var secondGlyphPath = ((C.Canvas)secondGlyph.Child).Children.OfType<S.Path>().Single();
        Check(!ReferenceEquals(firstGlyphPath, secondGlyphPath), "Each Icon Call Must Create A Distinct Path");
        Check(ReferenceEquals(firstGlyphPath.Data, secondGlyphPath.Data) && firstGlyphPath.Data.IsFrozen,
            "Repeated Icon Calls Must Share A Frozen Geometry Instance");

        var firstStrokeBinding = BindingOperations.GetBinding(firstGlyphPath, S.Path.StrokeProperty);
        var secondStrokeBinding = BindingOperations.GetBinding(secondGlyphPath, S.Path.StrokeProperty);
        if (firstStrokeBinding is null || secondStrokeBinding is null || !ReferenceEquals(firstStrokeBinding.Path, secondStrokeBinding.Path))
            throw new Exception("Stroked Icon Must Bind Foreground Using A Shared PropertyPath");
        var sharedForegroundPath = firstStrokeBinding.Path;

        var filledGlyph = (C.Viewbox)PresentationTheme.Icon("StarFilled", 14);
        var filledParsesAfterFirst = PresentationTheme.IconParseCount;
        var filledGlyphAgain = (C.Viewbox)PresentationTheme.Icon("starfilled", 18);
        Check(PresentationTheme.IconParseCount == filledParsesAfterFirst, "Repeated Filled Icon Calls Must Reuse Cached Geometry");
        var filledPath = ((C.Canvas)filledGlyph.Child).Children.OfType<S.Path>().Single();
        var filledPathAgain = ((C.Canvas)filledGlyphAgain.Child).Children.OfType<S.Path>().Single();
        Check(ReferenceEquals(filledPath.Data, filledPathAgain.Data) && filledPath.Data.IsFrozen,
            "Filled Icon Must Share A Frozen Geometry Instance");
        var filledBinding = BindingOperations.GetBinding(filledPath, S.Path.FillProperty);
        Check(filledBinding is not null && ReferenceEquals(filledBinding.Path, sharedForegroundPath),
            "Filled Icon Must Bind FillProperty Using The Shared Foreground PropertyPath");

        var glyphParsesBeforeInvalid = PresentationTheme.IconParseCount;
        try
        {
            PresentationTheme.Icon("unknown-glyph");
            throw new Exception("Unknown Icon Name Must Throw ArgumentException");
        }
        catch (ArgumentException) { }
        Check(PresentationTheme.IconParseCount == glyphParsesBeforeInvalid, "Unknown Icon Name Must Not Increment IconParseCount");

        var firstAppIcon = (C.Viewbox)PresentationTheme.AppIcon(20);
        var svgParsesAfterApp = PresentationTheme.SvgIconParseCount;
        Check(svgParsesAfterApp > 0, "SvgIcon Must Parse SVG On First Use");

        var secondAppIcon = (C.Viewbox)PresentationTheme.AppIcon(24);
        Check(PresentationTheme.SvgIconParseCount == svgParsesAfterApp, "Repeated AppIcon Calls Must Not Reparse SVG");
        Check(!ReferenceEquals(firstAppIcon, secondAppIcon), "Each AppIcon Call Must Return A Distinct Viewbox");

        var firstAppPaths = ((C.Canvas)firstAppIcon.Child).Children.OfType<S.Path>().ToArray();
        var secondAppPaths = ((C.Canvas)secondAppIcon.Child).Children.OfType<S.Path>().ToArray();
        Check(firstAppPaths.Length == 2 && secondAppPaths.Length == 2, "OpenUsage AppIcon Must Produce Both SVG Paths");

        Check(!ReferenceEquals(firstAppPaths[0], secondAppPaths[0]) && ReferenceEquals(firstAppPaths[0].Data, secondAppPaths[0].Data),
            "EvenOdd SVG Path Must Share Cached Geometry Across Calls");
        Check(firstAppPaths[0].Data is PathGeometry { FillRule: FillRule.EvenOdd, IsFrozen: true },
            "EvenOdd SVG Path Must Be A Frozen PathGeometry With FillRule.EvenOdd");
        var appCurrentColorBinding = BindingOperations.GetBinding(firstAppPaths[0], S.Path.FillProperty);
        var appCurrentColorBindingAgain = BindingOperations.GetBinding(secondAppPaths[0], S.Path.FillProperty);
        Check(appCurrentColorBinding is not null && appCurrentColorBindingAgain is not null
            && ReferenceEquals(appCurrentColorBinding.Path, sharedForegroundPath)
            && ReferenceEquals(appCurrentColorBinding.Path, appCurrentColorBindingAgain.Path),
            "currentColor SVG Path Must Bind FillProperty Using The Shared Foreground PropertyPath");

        Check(!ReferenceEquals(firstAppPaths[1], secondAppPaths[1]) && ReferenceEquals(firstAppPaths[1].Data, secondAppPaths[1].Data) && firstAppPaths[1].Data.IsFrozen,
            "Static-Fill SVG Path Must Share Cached Frozen Geometry Across Calls");
        Check(firstAppPaths[1].Fill is SolidColorBrush { IsFrozen: true } firstStaticBrush
            && ReferenceEquals(firstStaticBrush, secondAppPaths[1].Fill)
            && firstStaticBrush.Color == System.Windows.Media.Color.FromRgb(0x20, 0xD6, 0xDE),
            "Static-Fill SVG Path Must Share A Frozen SolidColorBrush Across Calls");

        var firstProvider = (C.Viewbox)PresentationTheme.ProviderIcon(ProviderKind.Antigravity, 22);
        var svgParsesAfterProvider = PresentationTheme.SvgIconParseCount;
        var secondProvider = (C.Viewbox)PresentationTheme.ProviderIcon(ProviderKind.Antigravity, 14);
        Check(PresentationTheme.SvgIconParseCount == svgParsesAfterProvider, "Repeated ProviderIcon Calls Must Not Reparse SVG");
        var firstProviderPath = ((C.Canvas)firstProvider.Child).Children.OfType<S.Path>().Single();
        var secondProviderPath = ((C.Canvas)secondProvider.Child).Children.OfType<S.Path>().Single();
        Check(ReferenceEquals(firstProviderPath.Data, secondProviderPath.Data) && firstProviderPath.Data.IsFrozen,
            "ProviderIcon Must Share Cached Frozen Geometry");
        Check(firstProviderPath.Fill is SolidColorBrush { IsFrozen: true } providerBrush
            && ReferenceEquals(providerBrush, secondProviderPath.Fill)
            && providerBrush.Color == System.Windows.Media.Color.FromRgb(0x42, 0x85, 0xF4),
            "ProviderIcon Static Fill Must Share A Frozen SolidColorBrush");
    }

    private static void CheckHiddenRenderGating(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "hidden-render"));
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Display.MiniWidget = false; });
        using var api = new Api();
        using var form = new MainForm(store, api, background: true);
        var host = form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
        var shell = (ShellView)host.Child;

        Check(!form.Visible && form.HasPendingRender, "Hidden MainForm Constructor Must Defer Shell Render");
        Check(shell.RenderCount == 0 && shell.Dashboard.MeasureContentHeightCount == 0,
            "Hidden MainForm Must Not Call ShellView.Render Or DashboardView.MeasureContentHeight");

        for (var i = 0; i < 3; i++) form.Render();
        Check(shell.RenderCount == 0 && shell.Dashboard.MeasureContentHeightCount == 0 && form.HasPendingRender,
            "Hidden Background Renders Must Skip ShellView.Render And FitContent");

        form.Show();
        Check(form.Visible && !form.HasPendingRender, "Showing MainForm Must Flush Pending Render");
        Check(shell.RenderCount == 1 && shell.Dashboard.MeasureContentHeightCount >= 1,
            "Showing MainForm Must Flush ShellView.Render Once And Fit Bounds");

        var measuresBeforeHide = shell.Dashboard.MeasureContentHeightCount;
        form.Hide();
        for (var i = 0; i < 3; i++) form.Render();
        Check(shell.RenderCount == 1 && shell.Dashboard.MeasureContentHeightCount == measuresBeforeHide && form.HasPendingRender,
            "Renders After Hiding Must Skip ShellView.Render And FitContent");

        form.Show();
        Check(form.Visible && !form.HasPendingRender && shell.RenderCount == 2,
            "Reopening MainForm Must Flush The Pending Render Exactly Once");
    }

    private static void CheckDashboardAndMainFormRenderGating(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "render-gating"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work", new Credential("fixture-token"));
        store.Add(account);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Display.MiniWidget = false; s.Display.RefreshInterval = RefreshInterval.FiveMinutes; });

        var now = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 30, ResetsAt: now.AddHours(2).AddMinutes(15).AddSeconds(30)), new("Weekly", 50, ResetsAt: now.AddDays(3).AddMinutes(30))]),
                FetchedAt = now
            }
        };

        var dashboard = new DashboardView();
        Check(dashboard.Render(store, statuses, now), "Initial DashboardView.Render Must Rebuild Visual Tree");
        var rebuildsAfterFirst = dashboard.RebuildCount;
        Check(!dashboard.Render(store, statuses, now), "Repeated DashboardView.Render With Identical State Must Skip Rebuild");
        Check(dashboard.RebuildCount == rebuildsAfterFirst, "Skipped DashboardView.Render Must Not Increment RebuildCount");

        // Metric value change invalidates signature.
        statuses[account.Id].Snapshot = new("Pro", [new("Session", 35, ResetsAt: now.AddHours(2).AddMinutes(15).AddSeconds(30)), new("Weekly", 50, ResetsAt: now.AddDays(3).AddMinutes(30))]);
        Check(dashboard.Render(store, statuses, now), "Metric Value Change Must Invalidate DashboardView Signature");

        // Plan change invalidates signature.
        statuses[account.Id].Snapshot = new("Plus", [new("Session", 35, ResetsAt: now.AddHours(2).AddMinutes(15).AddSeconds(30)), new("Weekly", 50, ResetsAt: now.AddDays(3).AddMinutes(30))]);
        Check(dashboard.Render(store, statuses, now), "Plan Change Must Invalidate DashboardView Signature");

        // Error and reauth flag changes invalidate signature.
        statuses[account.Id].Error = "Temporary error";
        Check(dashboard.Render(store, statuses, now), "Error Change Must Invalidate DashboardView Signature");
        statuses[account.Id].NeedsReauth = true;
        Check(dashboard.Render(store, statuses, now), "NeedsReauth Change Must Invalidate DashboardView Signature");
        statuses[account.Id].Error = null;
        statuses[account.Id].NeedsReauth = false;
        Check(dashboard.Render(store, statuses, now), "Clearing Error Must Invalidate DashboardView Signature");

        // Pin and hide changes invalidate signature.
        store.Edit(s => s.Pins[AccountStore.MetricKey(account.Id, "Session")] = false);
        Check(dashboard.Render(store, statuses, now), "Pin Change Must Invalidate DashboardView Signature");
        store.Edit(s => s.Hidden.Add(AccountStore.MetricKey(account.Id, "Session")));
        Check(dashboard.Render(store, statuses, now), "Hide Change Must Invalidate DashboardView Signature");
        store.Edit(s => s.Hidden.Remove(AccountStore.MetricKey(account.Id, "Session")));
        Check(dashboard.Render(store, statuses, now), "Unhide Change Must Invalidate DashboardView Signature");

        // Minute-level countdown reset rollover invalidates signature.
        Check(!dashboard.Render(store, statuses, now.AddSeconds(10)), "Sub-Minute Time Advance Without Text Change Must Skip Rebuild");
        Check(dashboard.Render(store, statuses, now.AddMinutes(1)), "Minute-Level Reset Rollover Must Invalidate DashboardView Signature");

        // System theme cache invalidation invalidates signature.
        PresentationTheme.InvalidateSystemThemeCache();
        Check(dashboard.Render(store, statuses, now.AddMinutes(1)), "System Theme Cache Invalidation Must Invalidate DashboardView Signature");

        // Accounts mode stale indicator transition invalidates signature.
        var accountsStatuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new()
            {
                Snapshot = new("Plus", [new("Session", 35), new("Weekly", 50)]),
                FetchedAt = now
            }
        };
        var accountsView = new DashboardView(manage: true);
        Check(accountsView.Render(store, accountsStatuses, now), "Initial Accounts DashboardView.Render Must Rebuild");
        Check(!accountsView.Render(store, accountsStatuses, now.AddMinutes(2)), "Accounts View Within Fresh Window Must Skip Rebuild");
        Check(accountsView.Render(store, accountsStatuses, now.AddMinutes(6)), "Accounts View Stale Indicator Transition Must Invalidate Signature");

        // MainForm repeated visible Render with unchanged state skips Dashboard rebuilds, MeasureContentHeight, LocalizedChrome, and trayMenu rebuilds.
        using var handler = new PendingHttpHandler();
        using var api = new Api(handler);
        using var form = new MainForm(store, api, background: false);
        form.Statuses[account.Id] = accountsStatuses[account.Id];
        form.Show();
        form.Render();

        var host = form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
        var shell = (ShellView)host.Child;
        var trayItemsBefore = form.TrayMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
        var rebuildsBefore = shell.Dashboard.RebuildCount;
        var measuresBefore = shell.Dashboard.MeasureContentHeightCount;
        var chromeBefore = shell.LocalizedChromeUpdateCount;
        var trayRebuildsBefore = form.TrayMenuRebuildCount;

        for (var i = 0; i < 4; i++) form.Render();

        Check(shell.Dashboard.RebuildCount == rebuildsBefore, "Repeated MainForm.Render With Unchanged Data Must Perform Zero DashboardView Rebuilds");
        Check(shell.Dashboard.MeasureContentHeightCount == measuresBefore, "Repeated MainForm.Render With Unchanged Data Must Perform Zero MeasureContentHeight Calls");
        Check(shell.LocalizedChromeUpdateCount == chromeBefore, "Repeated MainForm.Render With Unchanged Language Must Skip ApplyLocalizedChrome");
        Check(form.TrayMenuRebuildCount == trayRebuildsBefore, "Repeated MainForm.Render With Unchanged Data Must Perform Zero TrayMenu Rebuilds");
        var trayItemsAfter = form.TrayMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
        Check(trayItemsBefore.Length == trayItemsAfter.Length && trayItemsBefore.Zip(trayItemsAfter, ReferenceEquals).All(same => same),
            "Repeated MainForm.Render Must Keep Existing TrayMenu ToolStripItem Instances");
    }

    private static void CheckEditDisplaySingleRender(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "edit-display"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Personal", new Credential("fixture-token"));
        store.Add(account);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Display.Usage = UsageDisplay.Remaining; s.Display.MiniWidget = false; });

        using var handler = new PendingHttpHandler();
        using var api = new Api(handler);
        using var form = new MainForm(store, api, background: false);
        form.Statuses[account.Id] = new()
        {
            Snapshot = new("Max", [new("Session", 25, ResetsAt: DateTimeOffset.UtcNow.AddDays(2)), new("Weekly", 60, ResetsAt: DateTimeOffset.UtcNow.AddDays(4))]),
            FetchedAt = DateTimeOffset.UtcNow
        };
        form.Show();
        form.Render();

        var host = form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
        var shell = (ShellView)host.Child;
        LayoutElement(shell);

        // QuickControls: Remaining -> Used must call Dashboard.Render exactly once.
        var rendersBeforeUsage = shell.Dashboard.RenderCount;
        var rebuildsBeforeUsage = shell.Dashboard.RebuildCount;
        Click(Descendants(shell).OfType<C.Button>().First(b => Equals(b.Content, "Used")));
        Check(store.State.Display.Usage == UsageDisplay.Used, "Clicking Used QuickControl Must Persist UsageDisplay.Used");
        Check(shell.Dashboard.RenderCount == rendersBeforeUsage + 1, "QuickControls Usage Edit Must Trigger Dashboard.Render Exactly Once");
        Check(shell.Dashboard.RebuildCount == rebuildsBeforeUsage + 1, "QuickControls Usage Edit Must Rebuild Dashboard Once");

        // QuickControls: All -> Favorites must call Dashboard.Render exactly once.
        var rendersBeforeFilter = shell.Dashboard.RenderCount;
        Click(Descendants(shell).OfType<C.Button>().First(b => Equals(b.Content, "Favorites")));
        Check(store.State.Display.FavoritesOnly, "Clicking Favorites QuickControl Must Persist FavoritesOnly");
        Check(shell.Dashboard.RenderCount == rendersBeforeFilter + 1, "QuickControls Favorites Edit Must Trigger Dashboard.Render Exactly Once");

        // Settings: Theme edit must not call Dashboard.Render more than once (0 times while on Settings page).
        shell.Navigate("Settings");
        LayoutElement(shell);
        var rendersBeforeSettings = shell.Dashboard.RenderCount;
        var accountsRendersBeforeSettings = shell.Accounts.RenderCount;
        Click(Descendants(shell).OfType<C.Button>().First(b => Equals(b.DataContext, ColorTheme.Dark)));
        Check(store.State.Display.Theme == ColorTheme.Dark, "Clicking Dark Theme In Settings Must Persist ColorTheme.Dark");
        Check(shell.Dashboard.RenderCount <= rendersBeforeSettings + 1 && shell.Accounts.RenderCount <= accountsRendersBeforeSettings + 1,
            "Settings Theme Edit Must Trigger Dashboard Or Accounts Render At Most Once");
    }

    private static void CheckTrayMenuSignatureGating(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "tray-gating"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work", new Credential("fixture-token"));
        store.Add(account);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.MiniWidget = false; });

        using var handler = new PendingHttpHandler();
        using var api = new Api(handler);
        using var form = new MainForm(store, api, background: true);
        form.Statuses[account.Id] = new()
        {
            Snapshot = new("Pro", [new("Session", 20), new("Weekly", 40)]),
            FetchedAt = DateTimeOffset.UtcNow
        };
        form.Render();

        var itemsBefore = form.TrayMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
        var rebuildsBefore = form.TrayMenuRebuildCount;
        for (var i = 0; i < 4; i++) form.Render();

        Check(form.TrayMenuRebuildCount == rebuildsBefore, "Hidden Background Refreshes With Unchanged Pinned Metrics Must Perform Zero TrayMenu Rebuilds");
        var itemsAfter = form.TrayMenu.Items.Cast<System.Windows.Forms.ToolStripItem>().ToArray();
        Check(itemsBefore.Length == itemsAfter.Length && itemsBefore.Zip(itemsAfter, ReferenceEquals).All(same => same),
            "Hidden Background Refreshes With Unchanged Pinned Metrics Must Keep TrayMenu Item Instances");

        // Changing a pinned metric value must rebuild trayMenu.
        form.Statuses[account.Id] = new()
        {
            Snapshot = new("Pro", [new("Session", 35), new("Weekly", 40)]),
            FetchedAt = DateTimeOffset.UtcNow
        };
        form.Render();
        Check(form.TrayMenuRebuildCount == rebuildsBefore + 1, "Changing A Pinned Metric Value Must Rebuild TrayMenu");

        // Changing language must rebuild trayMenu.
        store.Edit(s => s.Display.Language = AppLanguage.PtBr);
        form.Render();
        Check(form.TrayMenuRebuildCount == rebuildsBefore + 2, "Changing Language Must Rebuild TrayMenu");

        // Hidden background refreshes with mini widget enabled and unchanged data perform zero trayMenu rebuilds and zero MiniWidgetForm.Fit / ReplaceRegion calls.
        store.Edit(s => s.Display.MiniWidget = true);
        form.Render();
        Check(form.MiniWidget is not null, "Enabling MiniWidget Must Create MiniWidgetForm");
        var miniFitsBefore = form.MiniWidget!.FitCount;
        var miniRegionsBefore = form.MiniWidget.RegionReplaceCount;
        var trayRebuildsWithMini = form.TrayMenuRebuildCount;
        for (var i = 0; i < 4; i++) form.Render();
        Check(form.TrayMenuRebuildCount == trayRebuildsWithMini, "Hidden Refreshes With MiniWidget Enabled Must Skip TrayMenu Rebuilds When Unchanged");
        Check(form.MiniWidget.FitCount == miniFitsBefore && form.MiniWidget.RegionReplaceCount == miniRegionsBefore,
            "Hidden Refreshes With Unchanged MiniWidget Data Must Skip Fit And ReplaceRegion");
    }

    private static void CheckMiniWidgetAndRegionGating(string directory)
    {
        var store = new AccountStore(Path.Combine(directory, "mini-gating"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-token"));
        store.Add(account);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.MiniWidget = true; s.Display.MiniCollapsed = false; s.Display.TextSize = 100; });

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new()
            {
                Snapshot = new("Max", [new("Session", 25, ResetsAt: DateTimeOffset.UtcNow.AddHours(2)), new("Weekly", 50, ResetsAt: DateTimeOffset.UtcNow.AddDays(3))]),
                FetchedAt = DateTimeOffset.UtcNow
            }
        };

        using var widget = new MiniWidgetForm(store);
        var view = (MiniWidgetView)widget.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
        widget.Render(statuses, "Fixture");

        var viewRendersAfterFirst = view.RenderCount;
        var fitAfterFirst = widget.FitCount;
        var regionReplacesAfterFirst = widget.RegionReplaceCount;
        var applyCountAfterFirst = MiniParts.ApplyCount;
        var regionBeforeNoOp = widget.Region;

        for (var i = 0; i < 4; i++) widget.Render(statuses, "Fixture");

        Check(view.RenderCount == viewRendersAfterFirst, "Repeated MiniWidgetForm.Render With Unchanged Data Must Skip MiniWidgetView.Render");
        Check(widget.FitCount == fitAfterFirst, "Repeated MiniWidgetForm.Render With Unchanged Data Must Skip Fit");
        Check(widget.RegionReplaceCount == regionReplacesAfterFirst && ReferenceEquals(regionBeforeNoOp, widget.Region),
            "Repeated MiniWidgetForm.Render With Unchanged Data Must Skip ReplaceRegion");
        Check(MiniParts.ApplyCount == applyCountAfterFirst, "Repeated MiniWidgetForm.Render Must Skip MiniParts.Apply");

        // Changing metric value without changing pill dimensions rebuilds view & fits, but skips MiniParts.Apply and ReplaceRegion.
        statuses[account.Id] = new()
        {
            Snapshot = new("Max", [new("Session", 26, ResetsAt: DateTimeOffset.UtcNow.AddHours(2)), new("Weekly", 50, ResetsAt: DateTimeOffset.UtcNow.AddDays(3))]),
            FetchedAt = DateTimeOffset.UtcNow
        };
        widget.Render(statuses, "Fixture");
        Check(view.RenderCount == viewRendersAfterFirst + 1 && widget.FitCount == fitAfterFirst + 1,
            "Metric Change Must Update MiniWidgetView And Fit");
        Check(MiniParts.ApplyCount == applyCountAfterFirst, "Metric Change Without TextSize Or HighContrast Change Must Skip MiniParts.Apply");
        Check(widget.RegionReplaceCount == regionReplacesAfterFirst, "Metric Change With Identical Pill Dimensions Must Skip ReplaceRegion");

        // Changing MiniCollapsed changes geometry and must replace Region.
        store.Edit(s => s.Display.MiniCollapsed = true);
        widget.Render(statuses, "Fixture");
        Check(widget.RegionReplaceCount == regionReplacesAfterFirst + 1, "Collapsing Mini Widget Must Replace Region");

        // Changing TextSize must re-run MiniParts.Apply and replace Region.
        var applyBeforeTextSize = MiniParts.ApplyCount;
        var regionBeforeTextSize = widget.RegionReplaceCount;
        store.Edit(s => s.Display.TextSize = 125);
        widget.Render(statuses, "Fixture");
        Check(MiniParts.ApplyCount > applyBeforeTextSize, "TextSize Change Must Re-Apply MiniParts");
        Check(widget.RegionReplaceCount == regionBeforeTextSize + 1, "TextSize Change Must Replace Region");
    }

    private static void LayoutElement(FrameworkElement element)
    {
        element.Measure(new System.Windows.Size(500, 700));
        element.Arrange(new Rect(0, 0, 500, 700));
        element.UpdateLayout();
    }

    private static void Click(C.Button button) => button.RaiseEvent(new RoutedEventArgs(P.ButtonBase.ClickEvent));

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private sealed class PendingHttpHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new OperationCanceledException(cancellationToken);
        }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
