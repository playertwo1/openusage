using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Xml;
using System.Xml.Linq;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Path = System.Windows.Shapes.Path;

namespace OpenUsage.Windows;

public static partial class PresentationTheme
{
    private readonly record struct CachedGlyph(Geometry Geometry, bool Filled);
    private readonly record struct CachedSvgPath(Geometry Geometry, Brush? Fill, bool UsesCurrentColor);
    private sealed record CachedSvg(double OffsetX, double OffsetY, double Width, double Height, CachedSvgPath[] Paths);

    private static readonly Dictionary<string, CachedGlyph> GlyphCache = [];
    private static readonly Dictionary<string, CachedSvg> SvgCache = [];
    private static readonly PropertyPath ForegroundPropertyPath = new("(0)", TextElement.ForegroundProperty);

    internal static int IconParseCount { get; private set; }
    internal static int SvgIconParseCount { get; private set; }

    public static FrameworkElement Icon(string name, double size = 18)
    {
        var glyph = GetGlyph(name);
        var path = new Path { Data = glyph.Geometry, StrokeThickness = 1.65, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
        BindForeground(path, glyph.Filled ? Path.FillProperty : Path.StrokeProperty);
        return new Viewbox { Width = size, Height = size, Child = new Canvas { Width = 24, Height = 24, Children = { path } }, IsHitTestVisible = false };
    }

    public static FrameworkElement ProviderIcon(ProviderKind kind, double size = 22)
        => SvgIcon(kind switch { ProviderKind.Codex => "codex", ProviderKind.OpenCode => "opencode", ProviderKind.OpenRouter => "openrouter", _ => kind.ToString().ToLowerInvariant() }, size);

    public static FrameworkElement AppIcon(double size = 22)
        => SvgIcon("openusage", size);

    private static CachedGlyph GetGlyph(string name)
    {
        var key = name.ToLowerInvariant();
        lock (CacheLock)
        {
            if (GlyphCache.TryGetValue(key, out var cached)) return cached;
            var (data, filled) = key switch
            {
                "add" => ("M12,5 L12,19 M5,12 L19,12", false),
                "refresh" => ("M20,10 A8,8 0 1 0 19,17 M20,4 L20,10 L14,10", false),
                "settings" => ("M4,7 L20,7 M4,17 L20,17 M8,4 L8,10 M16,14 L16,20", false),
                "star" => ("M12,3 L14.7,8.5 L21,9.4 L16.5,13.8 L17.6,20 L12,17.1 L6.4,20 L7.5,13.8 L3,9.4 L9.3,8.5 Z", false),
                "starfilled" => ("M12,3 L14.7,8.5 L21,9.4 L16.5,13.8 L17.6,20 L12,17.1 L6.4,20 L7.5,13.8 L3,9.4 L9.3,8.5 Z", true),
                "down" => ("M6,9 L12,15 L18,9", false),
                "up" => ("M6,15 L12,9 L18,15", false),
                "minus" => ("M5,12 L19,12", false),
                "more" => ("M5,12 L5.01,12 M12,12 L12.01,12 M19,12 L19.01,12", false),
                "lock" => ("M7,10 L7,7 A5,5 0 0 1 17,7 L17,10 M5,10 L19,10 L19,21 L5,21 Z M12,14 L12,17", false),
                "eye" => ("M2,12 C4.5,7 8,5 12,5 C16,5 19.5,7 22,12 C19.5,17 16,19 12,19 C8,19 4.5,17 2,12 Z M12,9 A3,3 0 1 0 12,15 A3,3 0 1 0 12,9", false),
                "eye-off" => ("M3,3 L21,21 M10.6,10.6 A3,3 0 0 0 13.4,13.4 M9.9,5.2 A10.5,10.5 0 0 1 12,5 C16,5 19.5,7 22,12 C21.1,13.9 20,15.4 18.7,16.5 M6.5,6.5 C4.6,7.8 3.1,9.7 2,12 C4.5,17 8,19 12,19 C13.5,19 14.9,18.7 16.2,18.1", false),
                _ => throw new ArgumentException($"Unknown Icon: {name}", nameof(name))
            };
            var geometry = Geometry.Parse(data);
            if (geometry.CanFreeze) geometry.Freeze();
            IconParseCount++;
            var glyph = new CachedGlyph(geometry, filled);
            GlyphCache[key] = glyph;
            return glyph;
        }
    }

    private static CachedSvg GetSvg(string name)
    {
        lock (CacheLock)
        {
            if (SvgCache.TryGetValue(name, out var cached)) return cached;
            using var stream = typeof(PresentationTheme).Assembly.GetManifestResourceStream($"ProviderIcons.{name}.svg")
                ?? throw new InvalidOperationException($"Missing Provider Icon: {name}");
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var root = XDocument.Load(reader).Root ?? throw new InvalidOperationException("Invalid Provider Icon.");
            SvgIconParseCount++;
            var box = ((string?)root.Attribute("viewBox") ?? "0 0 100 100").Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            if (box.Length != 4 || box[2] <= 0 || box[3] <= 0) throw new InvalidOperationException("Invalid Icon View Box.");
            var paths = new List<CachedSvgPath>();
            foreach (var element in root.Descendants().Where(e => e.Name.LocalName == "path"))
            {
                var geometry = Geometry.Parse((string?)element.Attribute("d") ?? "");
                if ((string?)element.Attribute("fill-rule") == "evenodd")
                {
                    var pathGeometry = PathGeometry.CreateFromGeometry(geometry);
                    pathGeometry.FillRule = FillRule.EvenOdd;
                    geometry = pathGeometry;
                }
                if (geometry.CanFreeze) geometry.Freeze();
                var fill = (string?)element.Attribute("fill") ?? (string?)root.Attribute("fill") ?? "currentColor";
                var usesCurrentColor = fill == "currentColor";
                Brush? brush = null;
                if (!usesCurrentColor && fill != "none")
                {
                    var solidBrush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(fill));
                    if (solidBrush.CanFreeze) solidBrush.Freeze();
                    brush = solidBrush;
                }
                paths.Add(new CachedSvgPath(geometry, brush, usesCurrentColor));
            }
            var spec = new CachedSvg(box[0], box[1], box[2], box[3], paths.ToArray());
            SvgCache[name] = spec;
            return spec;
        }
    }

    private static FrameworkElement SvgIcon(string name, double size)
    {
        var spec = GetSvg(name);
        var canvas = new Canvas { Width = spec.Width, Height = spec.Height };
        foreach (var entry in spec.Paths)
        {
            var path = new Path { Data = entry.Geometry, Stretch = Stretch.None };
            if (entry.UsesCurrentColor) BindForeground(path, Path.FillProperty);
            else if (entry.Fill is not null) path.Fill = entry.Fill;
            Canvas.SetLeft(path, -spec.OffsetX); Canvas.SetTop(path, -spec.OffsetY);
            canvas.Children.Add(path);
        }
        return new Viewbox { Width = size, Height = size, Child = canvas, IsHitTestVisible = false };
    }

    private static void BindForeground(Path path, DependencyProperty property) => path.SetBinding(property,
        new System.Windows.Data.Binding { RelativeSource = RelativeSource.Self, Path = ForegroundPropertyPath });
}
