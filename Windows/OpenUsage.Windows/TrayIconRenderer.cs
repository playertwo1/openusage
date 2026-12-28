using Microsoft.Win32;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text;

namespace OpenUsage.Windows;

internal readonly record struct TrayBar(double FillPercent, int FillPixels, string Severity, string BaseTone);

internal readonly record struct TrayQuotaModel(TrayBar? Top, TrayBar? Bottom);

internal readonly record struct TrayIconPalette(
    Color S5h,
    Color Swk,
    Color Accent,
    Color Warning,
    Color Danger,
    Color Track,
    Color Border);

internal static class TrayIconRenderer
{
    private static readonly Lock ThemeLock = new();
    private static bool? cachedLightTaskbar;
    private static int cachedThemeVersion = -1;

    internal static Func<bool> SystemLightTaskbarReader { get; set; } = ReadSystemLightTaskbarFromRegistry;
    internal static Func<bool> HighContrastReader { get; set; } = () => SystemInformation.HighContrast;

    internal static void InvalidateThemeCache()
    {
        lock (ThemeLock)
        {
            cachedLightTaskbar = null;
            cachedThemeVersion = -1;
        }
    }

    internal static bool IsLightTaskbar()
    {
        var version = PresentationTheme.SystemThemeVersion;
        lock (ThemeLock)
        {
            if (cachedLightTaskbar is bool cached && cachedThemeVersion == version)
                return cached;
            var light = SystemLightTaskbarReader();
            cachedLightTaskbar = light;
            cachedThemeVersion = version;
            return light;
        }
    }

    internal static bool IsHighContrast() => HighContrastReader();

    private static bool ReadSystemLightTaskbarFromRegistry()
    {
        try
        {
            using var settings = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return settings?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    internal static Size NormalizeSize(Size iconSize)
        => new(Math.Max(16, iconSize.Width), Math.Max(16, iconSize.Height));

    internal static int ComputeInnerWidth(Size iconSize)
    {
        var size = NormalizeSize(iconSize);
        var padX = Math.Max(1, size.Width / 16);
        var barWidth = Math.Max(4, size.Width - padX * 2);
        var border = Math.Max(1, size.Height / 16);
        return Math.Max(1, barWidth - border * 2);
    }

    internal static int QuantizeFillPixels(double fillPercent, int innerWidth)
    {
        if (innerWidth <= 0 || !double.IsFinite(fillPercent) || fillPercent <= 0)
            return 0;
        if (fillPercent >= 100)
            return innerWidth;
        return Math.Clamp((int)Math.Round(fillPercent / 100d * innerWidth), 1, innerWidth);
    }

    internal static TrayQuotaModel? BuildModel(
        AccountStore store,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        Size iconSize)
    {
        var display = store.State.Display;
        Metric? tightestSession = null;
        Metric? tightestWeekly = null;
        Metric? tightestPinnedFallback = null;

        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;
            if (statuses.GetValueOrDefault(account.Id)?.Snapshot is not UsageSnapshot snapshot) continue;

            var session = MetricPresentation.Window(snapshot.Metrics, weekly: false, usable: m => !store.IsHidden(account, m));
            if (session?.Percent is double sessionUsed && (tightestSession?.Percent is not double bestSession || sessionUsed > bestSession))
                tightestSession = session;

            var weekly = MetricPresentation.Window(snapshot.Metrics, weekly: true, usable: m => !store.IsHidden(account, m));
            if (weekly?.Percent is double weeklyUsed && (tightestWeekly?.Percent is not double bestWeekly || weeklyUsed > bestWeekly))
                tightestWeekly = weekly;

            foreach (var metric in store.Ordered(account, snapshot))
            {
                if (store.IsHidden(account, metric) || !store.IsPinned(account, metric)) continue;
                if (metric.Text is not null || metric.Percent is not double used) continue;
                if (tightestPinnedFallback?.Percent is not double bestFallback || used > bestFallback)
                    tightestPinnedFallback = metric;
            }
        }

        var innerWidth = ComputeInnerWidth(iconSize);
        if (tightestSession is not null || tightestWeekly is not null)
        {
            return new TrayQuotaModel(
                tightestSession is null ? null : CreateBar(tightestSession, display, innerWidth),
                tightestWeekly is null ? null : CreateBar(tightestWeekly, display, innerWidth));
        }

        if (tightestPinnedFallback is not null)
            return new TrayQuotaModel(CreateBar(tightestPinnedFallback, display, innerWidth), null);

        return null;
    }

    private static TrayBar CreateBar(Metric metric, DisplayPreferences display, int innerWidth)
    {
        var fill = Math.Clamp(MetricPresentation.Fill(metric, display) ?? 0, 0, 100);
        var severity = MetricPresentation.Severity(metric.Percent, display);
        var baseTone = MetricPresentation.BaseTone(metric.Label);
        return new TrayBar(fill, QuantizeFillPixels(fill, innerWidth), severity, baseTone);
    }

    internal static string BuildSignature(
        TrayQuotaModel? model,
        UsageDisplay usage,
        Size iconSize,
        bool lightTaskbar,
        bool highContrast)
    {
        var size = NormalizeSize(iconSize);
        var sb = new StringBuilder(64);
        sb.Append(usage).Append('|')
          .Append(size.Width).Append('x').Append(size.Height).Append('|')
          .Append(highContrast ? 'H' : lightTaskbar ? 'L' : 'D');
        if (model is not { } value)
        {
            sb.Append("|static");
            return sb.ToString();
        }
        AppendBar(sb, value.Top);
        AppendBar(sb, value.Bottom);
        return sb.ToString();
    }

    private static void AppendBar(StringBuilder sb, TrayBar? bar)
    {
        sb.Append('|');
        if (bar is not { } value)
        {
            sb.Append('-');
            return;
        }
        sb.Append(value.FillPixels).Append(':').Append(value.Severity).Append(':').Append(value.BaseTone);
    }

    internal static TrayIconPalette ResolvePalette(bool lightTaskbar, bool highContrast)
    {
        if (highContrast)
        {
            return new TrayIconPalette(
                S5h: SystemColors.Highlight,
                Swk: SystemColors.Highlight,
                Accent: SystemColors.Highlight,
                Warning: SystemColors.Highlight,
                Danger: SystemColors.Highlight,
                Track: SystemColors.Window,
                Border: SystemColors.WindowText);
        }

        if (lightTaskbar)
        {
            return new TrayIconPalette(
                S5h: Color.FromArgb(0x9B, 0x30, 0xD0),
                Swk: Color.FromArgb(0x08, 0x7F, 0x48),
                Accent: Color.FromArgb(0x9B, 0x30, 0xD0),
                Warning: Color.FromArgb(0x94, 0x57, 0x00),
                Danger: Color.FromArgb(0xC7, 0x3A, 0x33),
                Track: Color.FromArgb(0xDD, 0xE0, 0xE5),
                Border: Color.FromArgb(0x9E, 0xA2, 0xAC));
        }

        return new TrayIconPalette(
            S5h: Color.FromArgb(0x9A, 0x78, 0xFF),
            Swk: Color.FromArgb(0x36, 0xD9, 0x8B),
            Accent: Color.FromArgb(0x9A, 0x78, 0xFF),
            Warning: Color.FromArgb(0xFF, 0x98, 0x5A),
            Danger: Color.FromArgb(0xFF, 0x45, 0x3A),
            Track: Color.FromArgb(0x24, 0x24, 0x24),
            Border: Color.FromArgb(0x5C, 0x5E, 0x68));
    }

    internal static Color ResolveBarColor(TrayBar bar, TrayIconPalette palette) => bar.Severity switch
    {
        "Danger" => palette.Danger,
        "Warning" => palette.Warning,
        _ => bar.BaseTone switch
        {
            "S5h" => palette.S5h,
            "Swk" => palette.Swk,
            _ => palette.Accent
        }
    };

    internal static Bitmap RenderBitmap(TrayQuotaModel model, Size iconSize, bool lightTaskbar, bool highContrast)
    {
        var size = NormalizeSize(iconSize);
        var palette = ResolvePalette(lightTaskbar, highContrast);
        var bitmap = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.None;
        g.PixelOffsetMode = PixelOffsetMode.Default;

        var padX = Math.Max(1, size.Width / 16);
        var barWidth = Math.Max(4, size.Width - padX * 2);
        var border = Math.Max(1, size.Height / 16);

        if (model.Top is { } top && model.Bottom is { } bottom)
        {
            var gap = Math.Max(2, size.Height / 8);
            var barHeight = Math.Max(4, (size.Height - gap - padX * 2) / 2);
            var totalHeight = barHeight * 2 + gap;
            var topY = Math.Max(0, (size.Height - totalHeight) / 2);
            var bottomY = topY + barHeight + gap;
            DrawBar(g, top, padX, topY, barWidth, barHeight, border, palette);
            DrawBar(g, bottom, padX, bottomY, barWidth, barHeight, border, palette);
        }
        else if ((model.Top ?? model.Bottom) is { } single)
        {
            var barHeight = Math.Max(5, size.Height * 7 / 16);
            var y = Math.Max(0, (size.Height - barHeight) / 2);
            DrawBar(g, single, padX, y, barWidth, barHeight, border, palette);
        }

        return bitmap;
    }

    private static void DrawBar(
        Graphics g,
        TrayBar bar,
        int x,
        int y,
        int width,
        int height,
        int border,
        TrayIconPalette palette)
    {
        using var borderBrush = new SolidBrush(palette.Border);
        using var trackBrush = new SolidBrush(palette.Track);
        g.FillRectangle(borderBrush, x, y, width, height);

        var innerX = x + border;
        var innerY = y + border;
        var innerW = Math.Max(1, width - border * 2);
        var innerH = Math.Max(1, height - border * 2);
        g.FillRectangle(trackBrush, innerX, innerY, innerW, innerH);

        var fillW = Math.Clamp(bar.FillPixels, 0, innerW);
        if (fillW <= 0) return;

        using var fillBrush = new SolidBrush(ResolveBarColor(bar, palette));
        g.FillRectangle(fillBrush, innerX, innerY, fillW, innerH);
    }

    internal static Icon RenderIcon(
        TrayQuotaModel model,
        Size iconSize,
        bool lightTaskbar,
        bool highContrast,
        Func<IntPtr, bool>? destroyIcon = null)
    {
        using var bitmap = RenderBitmap(model, iconSize, lightTaskbar, highContrast);
        return CreateIconFromBitmap(bitmap, destroyIcon);
    }

    internal static Icon CreateIconFromBitmap(Bitmap bitmap, Func<IntPtr, bool>? destroyIcon = null)
    {
        var hIcon = bitmap.GetHicon();
        return CreateIconFromHandle(
            hIcon,
            static handle =>
            {
                using var temp = Icon.FromHandle(handle);
                return (Icon)temp.Clone();
            },
            destroyIcon ?? WindowsIntegration.DestroyIcon);
    }

    internal static Icon CreateIconFromHandle(IntPtr hIcon, Func<IntPtr, Icon> cloneFromHandle, Func<IntPtr, bool> destroyIcon)
    {
        try
        {
            return cloneFromHandle(hIcon);
        }
        finally
        {
            destroyIcon(hIcon);
        }
    }
}
