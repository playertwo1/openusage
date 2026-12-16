using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using C = System.Windows.Controls;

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

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
