using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using C = System.Windows.Controls;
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
        CheckThemeResourceCache();
        CheckIconCache();
        CheckHiddenRenderGating(directory);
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
        using var store = new AccountStore(Path.Combine(directory, "hidden-render"));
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

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
