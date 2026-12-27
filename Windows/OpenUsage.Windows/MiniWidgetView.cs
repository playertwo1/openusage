using W = System.Windows;
using C = System.Windows.Controls;
using S = System.Windows.Shapes;
using A = System.Windows.Automation;

namespace OpenUsage.Windows;

// One account of the mini widget: its Session and Weekly windows exactly as the provider reports them.
public sealed record MiniRow(Account Account, string Short, Metric? Session, Metric? Weekly, WeeklyPace? Pace, DisplayPreferences? Display = null, string? Error = null, bool NeedsReauth = false)
{
    public bool HasError => !string.IsNullOrWhiteSpace(Error) || NeedsReauth;

    public string Alert
    {
        get
        {
            var prefs = Display ?? new DisplayPreferences();
            var session = MetricPresentation.Severity(Session?.Percent, prefs);
            var weekly = MetricPresentation.Severity(Weekly?.Percent, prefs, Pace);
            if (session == "Danger" || weekly == "Danger" || (!NeedsReauth && !string.IsNullOrWhiteSpace(Error))) return "Danger";
            if (session == "Warning" || weekly == "Warning" || NeedsReauth) return "Warning";
            return "";
        }
    }

    public static List<MiniRow> Build(AccountStore store, IReadOnlyDictionary<Guid, AccountStatus> statuses)
    {
        var rows = new List<MiniRow>();
        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;
            var status = statuses.GetValueOrDefault(account.Id);
            var hasError = status is not null && (!string.IsNullOrWhiteSpace(status.Error) || status.NeedsReauth);
            if (status?.Snapshot is UsageSnapshot snapshot)
            {
                var session = MetricPresentation.Window(snapshot.Metrics, false, m => !store.IsHidden(account, m));
                var weekly = MetricPresentation.Window(snapshot.Metrics, true, m => !store.IsHidden(account, m));
                if (session is null && weekly is null)
                {
                    if (hasError)
                        rows.Add(new MiniRow(account, ShortName(account, store.State.Accounts), null, null, null, store.State.Display, status!.Error, status.NeedsReauth));
                    continue;
                }
                var pace = weekly is null ? null : WeeklyPace.From(weekly, store.State.History.GetValueOrDefault(account.Id) ?? [], DateTimeOffset.UtcNow, store.State.Display);
                rows.Add(new MiniRow(account, ShortName(account, store.State.Accounts), session, weekly, pace, store.State.Display, status.Error, status.NeedsReauth));
                continue;
            }
            if (hasError)
                rows.Add(new MiniRow(account, ShortName(account, store.State.Accounts), null, null, null, store.State.Display, status!.Error, status.NeedsReauth));
        }
        return rows;
    }

    public static string ShortName(Account account, IReadOnlyList<Account> all)
    {
        var same = all.Where(a => a.Kind == account.Kind).ToList();
        var letters = account.Kind switch { ProviderKind.Claude => "C", ProviderKind.Codex => "Cx", ProviderKind.Cursor => "Cu", ProviderKind.Copilot => "Cp", ProviderKind.Antigravity => "AG", ProviderKind.Grok => "Gk", ProviderKind.Ollama => "Ol", ProviderKind.OpenCode => "OC", ProviderKind.OpenRouter => "OR", ProviderKind.Amp => "Am", ProviderKind.Capy => "Cy", _ => "Z" };
        return same.Count > 1 ? letters + (same.FindIndex(a => a.Id == account.Id) + 1) : letters;
    }
}

internal static class MiniParts
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<W.FrameworkElement, string> AppliedSignatures = [];
    internal static int ApplyCount { get; private set; }

    public static C.TextBlock Text(string value, double size, string brush, bool bold = false)
    {
        var text = new C.TextBlock { Text = value, FontSize = size, FontWeight = bold ? W.FontWeights.SemiBold : W.FontWeights.Normal, VerticalAlignment = W.VerticalAlignment.Center, TextTrimming = W.TextTrimming.CharacterEllipsis };
        text.SetResourceReference(C.TextBlock.ForegroundProperty, brush); return text;
    }
    public static void Dark(W.FrameworkElement root) => PresentationTheme.Apply(root, new DisplayPreferences { Theme = ColorTheme.Dark });
    public static void Apply(W.FrameworkElement root, DisplayPreferences display)
    {
        var signature = $"{display.TextSize}:{W.SystemParameters.HighContrast}:{PresentationTheme.SystemThemeVersion}";
        if (AppliedSignatures.TryGetValue(root, out var previous) && previous == signature) return;
        Dark(root);
        var scale = display.TextSize / 100d;
        root.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
        AppliedSignatures.AddOrUpdate(root, signature);
        ApplyCount++;
    }
    public static string ErrorStatusText(MiniRow row, DisplayPreferences display)
    {
        if (!row.NeedsReauth) return AppStrings.Get("Mini.Status.Error", display);
        return AppStrings.Get(row.Account.Kind.UsesApiKey(row.Account.Credential) ? "Mini.Status.ApiKey" : "Mini.Status.SignIn", display);
    }
}

// The floating pill: a short label and two thin bars per account, horizontal or vertical.
public sealed class MiniWidgetView : C.UserControl
{
    public event Action? PressStarted;
    public event Action? HoverStarted;
    public event Action? CollapseRequested;
    public event Action? FlyoutRequested;
    public event Func<bool>? FlyoutCloseRequested;
    internal int RenderCount { get; private set; }

    public MiniWidgetView()
    {
        MiniParts.Dark(this);
        Focusable = true;
        SetResourceReference(FocusVisualStyleProperty, "FocusRing");
        KeyDown += OnKeyDown;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void OnKeyDown(object sender, W.Input.KeyEventArgs e)
    {
        if (e.Key is not (W.Input.Key.Enter or W.Input.Key.Space)) return;
        if (e.OriginalSource is W.DependencyObject source && IsInsideButton(source)) return;
        FlyoutRequested?.Invoke();
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, W.Input.KeyEventArgs e)
    {
        if (e.Key != W.Input.Key.Escape) return;
        if (FlyoutCloseRequested?.Invoke() == true) e.Handled = true;
    }

    private static bool IsInsideButton(W.DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is C.Primitives.ButtonBase) return true;
            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }
        return false;
    }

    public void Render(IReadOnlyList<MiniRow> rows, DisplayPreferences display, MiniDockEdges dockedEdges = MiniDockEdges.None)
    {
        RenderCount++;
        MiniParts.Apply(this, display);
        IsTabStop = !display.MiniCollapsed;
        A.AutomationProperties.SetName(this, AppStrings.Get("Mini.WidgetA11y", display));
        if (display.MiniCollapsed)
        {
            var iconPillVertical = VerticalFor(display, dockedEdges);
            var providers = rows.Select(r => r.Account.Kind).Distinct().ToArray();
            var icons = new C.StackPanel { Orientation = iconPillVertical ? C.Orientation.Vertical : C.Orientation.Horizontal };
            if (providers.Length == 0) icons.Children.Add(PresentationTheme.AppIcon(20));
            for (var i = 0; i < providers.Length; i++)
            {
                var icon = PresentationTheme.ProviderIcon(providers[i], 20);
                icon.Margin = iconPillVertical ? new W.Thickness(0, 0, 0, i + 1 < providers.Length ? 10 : 0)
                    : new W.Thickness(0, 0, i + 1 < providers.Length ? 10 : 0, 0);
                icons.Children.Add(icon);
            }
            var pillAlert = HighestAlert(rows, display);
            var iconPill = new C.Button
            {
                Tag = DockRadius(dockedEdges),
                BorderThickness = DockBorder(dockedEdges),
                Padding = iconPillVertical ? new W.Thickness(8, 12, 8, 12) : new W.Thickness(12, 8, 12, 8),
                Content = icons
            };
            iconPill.SetResourceReference(StyleProperty, "PillButton");
            iconPill.PreviewMouseLeftButtonDown += (_, e) => { if (PressStarted is not null) { PressStarted.Invoke(); e.Handled = true; } };
            iconPill.Click += (_, _) => CollapseRequested?.Invoke();
            iconPill.MouseEnter += (_, _) => HoverStarted?.Invoke();
            var iconPillName = providers.Length == 0 ? AppStrings.Get("Mini.ExpandA11y", display)
                : AppStrings.Format("Mini.ExpandWithProvidersA11y", display, string.Join(", ", providers.Select(kind => kind.Name())));
            if (AlertLabel(pillAlert, display) is string pillAlertLabel) iconPillName = $"{iconPillName}. {pillAlertLabel}";
            A.AutomationProperties.SetName(iconPill, iconPillName);
            iconPill.ToolTip = iconPillName;
            Content = iconPill; return;
        }
        var vertical = display.MiniVertical;
        var panel = new C.StackPanel { Orientation = vertical ? C.Orientation.Vertical : C.Orientation.Horizontal };
        var grip = new C.Button { Content = PresentationTheme.Icon("Minus", 12), Width = 18, Height = 24, MinHeight = 0, Padding = new W.Thickness(0) };
        grip.SetResourceReference(StyleProperty, "IconButton");
        var collapseName = AppStrings.Get("Mini.CollapseA11y", display);
        A.AutomationProperties.SetName(grip, collapseName);
        grip.ToolTip = collapseName;
        grip.Click += (_, _) => CollapseRequested?.Invoke();
        grip.Margin = vertical ? new W.Thickness(0, 0, 0, 3) : new W.Thickness(0, 0, 5, 0); panel.Children.Add(grip);
        foreach (var row in rows) panel.Children.Add(Cell(row, display, vertical));
        if (rows.Count == 0) panel.Children.Add(MiniParts.Text(AppStrings.Get("Mini.NoUsageYet", display), 11, "Muted"));
        var pill = new C.Border
        {
            CornerRadius = new W.CornerRadius(14),
            BorderThickness = new W.Thickness(1),
            Cursor = W.Input.Cursors.Arrow,
            Padding = new W.Thickness(8, 5, 8, 5),
            Child = panel
        };
        pill.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        pill.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        pill.MouseLeftButtonDown += (_, e) => { if (e.ChangedButton == W.Input.MouseButton.Left) PressStarted?.Invoke(); };
        pill.MouseEnter += (_, _) => HoverStarted?.Invoke();
        Content = pill; A.AutomationProperties.SetName(pill, AppStrings.Get("Mini.WidgetA11y", display));
    }

    internal static bool VerticalFor(DisplayPreferences display, MiniDockEdges dockedEdges)
    {
        if ((dockedEdges & (MiniDockEdges.Top | MiniDockEdges.Bottom)) != 0) return false;
        if ((dockedEdges & (MiniDockEdges.Left | MiniDockEdges.Right)) != 0) return true;
        return display.MiniVertical;
    }

    private static W.CornerRadius DockRadius(MiniDockEdges edges)
    {
        double topLeft = 14, topRight = 14, bottomRight = 14, bottomLeft = 14;
        if ((edges & MiniDockEdges.Top) != 0) topLeft = topRight = 0;
        if ((edges & MiniDockEdges.Bottom) != 0) bottomLeft = bottomRight = 0;
        if ((edges & MiniDockEdges.Left) != 0) topLeft = bottomLeft = 0;
        if ((edges & MiniDockEdges.Right) != 0) topRight = bottomRight = 0;
        return new W.CornerRadius(topLeft, topRight, bottomRight, bottomLeft);
    }

    private static W.Thickness DockBorder(MiniDockEdges edges) => new(
        (edges & MiniDockEdges.Left) == 0 ? 1 : 0,
        (edges & MiniDockEdges.Top) == 0 ? 1 : 0,
        (edges & MiniDockEdges.Right) == 0 ? 1 : 0,
        (edges & MiniDockEdges.Bottom) == 0 ? 1 : 0);

    internal static string RowAlert(MiniRow row, DisplayPreferences display)
        => (ReferenceEquals(row.Display, display) ? row : row with { Display = display }).Alert;

    internal static string HighestAlert(IReadOnlyList<MiniRow> rows, DisplayPreferences display)
    {
        var highest = "";
        foreach (var row in rows)
        {
            var alert = RowAlert(row, display);
            if (alert == "Danger") return "Danger";
            if (alert == "Warning") highest = "Warning";
        }
        return highest;
    }

    private static string? AlertLabel(string alert, DisplayPreferences display) => alert switch
    {
        "Danger" => AppStrings.Get("Mini.Alert.Critical", display),
        "Warning" => AppStrings.Get("Mini.Alert.Warning", display),
        _ => null
    };

    private static W.UIElement Cell(MiniRow row, DisplayPreferences display, bool vertical)
    {
        var cell = new C.Grid { Width = 140, Margin = vertical ? new W.Thickness(0, 0, 0, 5) : new W.Thickness(0, 0, 7, 0) };
        var stack = new C.StackPanel();
        var ordinal = new string(row.Short.Where(char.IsDigit).ToArray());
        var heading = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        var icon = PresentationTheme.ProviderIcon(row.Account.Kind, 14); icon.Margin = new W.Thickness(0, 0, 5, 0); heading.Children.Add(icon);
        heading.Children.Add(MiniParts.Text(row.Account.Kind.Name() + (ordinal.Length == 0 ? "" : " " + ordinal), 10, "Foreground", true));
        stack.Children.Add(heading);
        string cellName;
        if (row.Session is null && row.Weekly is null && row.HasError)
        {
            var tone = row.NeedsReauth ? "Warning" : "Danger";
            var statusLabel = MiniParts.ErrorStatusText(row, display);
            var statusText = MiniParts.Text(statusLabel, 10, tone, true);
            statusText.Margin = new W.Thickness(0, 5, 0, 0);
            stack.Children.Add(statusText);
            cellName = $"{row.Account.Kind.Name()}: {statusLabel}";
        }
        else
        {
            stack.Children.Add(Window(row.Session, display, AppStrings.Get("Metric.Window.5hShort", display), "S5h", MetricPresentation.Severity(row.Session?.Percent, display)));
            stack.Children.Add(Window(row.Weekly, display, AppStrings.Get("Metric.Window.WeekShort", display), "Swk", MetricPresentation.Severity(row.Weekly?.Percent, display, row.Pace)));
            cellName = $"{row.Account.Kind.Name()}: " + string.Join(", ", new[] { row.Session, row.Weekly }.OfType<Metric>().Select(m => $"{m.Label} {MetricPresentation.Value(m, display)}"));
        }
        cell.Children.Add(stack);
        if (AlertLabel(RowAlert(row, display), display) is string cellAlert) cellName = $"{cellName}. {cellAlert}";
        A.AutomationProperties.SetName(cell, cellName);
        return cell;
    }

    private static W.UIElement Window(Metric? metric, DisplayPreferences display, string caption, string tone, string severity)
    {
        var row = new C.Grid { Margin = new W.Thickness(0, 3, 0, 0) };
        row.ColumnDefinitions.Add(new() { Width = new W.GridLength(37) });
        row.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new W.GridLength(34) });
        var fill = metric is null ? null : MetricPresentation.Fill(metric, display);
        row.Children.Add(MiniParts.Text(caption, 9, "Muted"));
        var bar = Bar(fill, tone); C.Grid.SetColumn(bar, 1); row.Children.Add(bar);
        var alerted = fill is not null && severity is "Danger" or "Warning";
        var value = MiniParts.Text(fill is double percent ? $"{percent:0.#}%" : "—", 10, alerted ? severity : "Foreground", alerted);
        value.HorizontalAlignment = W.HorizontalAlignment.Right; C.Grid.SetColumn(value, 2); row.Children.Add(value); return row;
    }

    private static W.UIElement Bar(double? fill, string tone)
    {
        var bar = new C.Grid { Height = 4, Margin = new W.Thickness(0, 3, 0, 0) };
        var track = new C.Border { CornerRadius = new W.CornerRadius(2), Opacity = fill is null ? .65 : 1 }; track.SetResourceReference(C.Border.BackgroundProperty, "Track"); bar.Children.Add(track);
        if (fill is double percent)
        {
            var inner = new C.Border { CornerRadius = new W.CornerRadius(2), HorizontalAlignment = W.HorizontalAlignment.Left }; inner.SetResourceReference(C.Border.BackgroundProperty, tone); bar.Children.Add(inner);
            bar.SizeChanged += (_, e) => inner.Width = e.NewSize.Width * Math.Clamp(percent, 0, 100) / 100;
        }
        return bar;
    }
}

// Hover flyout: one row per account with both windows, reset times and the pace verdict.
public sealed class MiniFlyoutView : C.UserControl
{
    public event Action? OpenRequested;
    public event Action? RefreshRequested;
    public event Action? ContentChanged;
    public event Action? CloseRequested;
    private Guid? expanded;

    public MiniFlyoutView()
    {
        MiniParts.Dark(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != W.Input.Key.Escape) return;
            CloseRequested?.Invoke();
            e.Handled = true;
        };
    }

    public void FocusFirst()
    {
        UpdateLayout();
        if (!MoveFocus(new W.Input.TraversalRequest(W.Input.FocusNavigationDirection.First)))
            Focus();
    }

    public void Render(AccountStore store, IReadOnlyList<MiniRow> rows, DateTimeOffset? updated, string status)
    {
        var display = store.State.Display;
        MiniParts.Apply(this, display);
        var panel = new C.StackPanel { Width = 400, Margin = new W.Thickness(0, 8, 0, 8) };
        var head = new C.Grid { Margin = new W.Thickness(14, 4, 14, 8) };
        head.Children.Add(MiniParts.Text("OpenUsage", 12, "Foreground", true));
        var legend = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Right };
        var weekText = updated is DateTimeOffset at
            ? AppStrings.Format("Mini.Flyout.WeekUpdated", display, at.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display)))
            : AppStrings.Get("Metric.Window.Week", display);
        legend.Children.Add(Dot("S5h")); legend.Children.Add(MiniParts.Text(AppStrings.Get("Metric.Window.5hShort", display), 10, "Muted")); legend.Children.Add(Dot("Swk")); legend.Children.Add(MiniParts.Text(weekText, 10, "Muted"));
        head.Children.Add(legend); panel.Children.Add(head);
        if (rows.Count == 0)
        {
            panel.Children.Add(Rule());
            var empty = MiniParts.Text(AppStrings.Get("Mini.NoUsageYet", display), 11, "Muted");
            empty.Margin = new W.Thickness(14, 12, 14, 10);
            panel.Children.Add(empty);
        }
        else
        {
            foreach (var row in rows) panel.Children.Add(Row(store, row, display, () =>
            {
                expanded = expanded == row.Account.Id ? null : row.Account.Id;
                Render(store, rows, updated, status); ContentChanged?.Invoke();
            }));
        }
        var foot = new C.Grid { Margin = new W.Thickness(14, 8, 14, 2) };
        foot.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        foot.Children.Add(MiniParts.Text(status, 10, "Muted"));
        var open = new C.Button
        {
            Content = MiniParts.Text(AppStrings.Get("Mini.Flyout.OpenApp", display), 10, "Accent"),
            Padding = new W.Thickness(4, 1, 4, 1),
            MinHeight = 0,
            HorizontalAlignment = W.HorizontalAlignment.Right,
            VerticalAlignment = W.VerticalAlignment.Center,
        };
        open.SetResourceReference(StyleProperty, "QuietButton");
        open.SetResourceReference(C.Control.ForegroundProperty, "Accent");
        A.AutomationProperties.SetName(open, AppStrings.Get("Mini.Menu.OpenApp", display));
        open.Click += (_, _) => OpenRequested?.Invoke();
        C.Grid.SetColumn(open, 1);
        foot.Children.Add(open);
        panel.Children.Add(Rule()); panel.Children.Add(foot);
        var surface = new C.Border { CornerRadius = new W.CornerRadius(8), BorderThickness = new W.Thickness(1), Child = panel };
        surface.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        surface.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        Content = new C.ScrollViewer { Content = surface, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled };
        A.AutomationProperties.SetName(surface, AppStrings.Get("Mini.Flyout.A11y", display));
    }

    private static W.UIElement Dot(string tone)
    {
        var dot = new S.Ellipse { Width = 7, Height = 7, StrokeThickness = 2, Margin = new W.Thickness(8, 0, 4, 0) }; dot.SetResourceReference(S.Shape.StrokeProperty, tone); return dot;
    }
    private static W.UIElement Rule() { var line = new C.Border { Height = 1, Margin = new W.Thickness(0, 4, 0, 0) }; line.SetResourceReference(C.Border.BackgroundProperty, "Border"); return line; }

    private W.UIElement Row(AccountStore store, MiniRow row, DisplayPreferences display, Action toggle)
    {
        var accountName = MetricPresentation.AccountName(row.Account, store.State.Accounts, display.HideAccountNames, display);
        var host = new C.StackPanel(); host.Children.Add(Rule());
        if (row.Session is null && row.Weekly is null && row.HasError)
        {
            var errorGrid = new C.Grid { Margin = new W.Thickness(14, 7, 14, 7) };
            errorGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(22) });
            errorGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
            errorGrid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
            var icon = PresentationTheme.ProviderIcon(row.Account.Kind, 18);
            icon.VerticalAlignment = W.VerticalAlignment.Center;
            errorGrid.Children.Add(icon);
            var textStack = new C.StackPanel { Margin = new W.Thickness(8, 0, 8, 0), VerticalAlignment = W.VerticalAlignment.Center };
            textStack.Children.Add(MiniParts.Text(accountName, 12, "Foreground", true));
            var tone = row.NeedsReauth ? "Warning" : "Danger";
            var detail = !string.IsNullOrWhiteSpace(row.Error) ? row.Error : MiniParts.ErrorStatusText(row, display);
            var statusBlock = MiniParts.Text(detail, 10, tone);
            statusBlock.TextTrimming = W.TextTrimming.None;
            statusBlock.TextWrapping = W.TextWrapping.Wrap;
            statusBlock.Margin = new W.Thickness(0, 2, 0, 0);
            textStack.Children.Add(statusBlock);
            Put(errorGrid, textStack, 1);
            Put(errorGrid, ErrorActionButton(row, accountName, display), 2);
            host.Children.Add(errorGrid);
            A.AutomationProperties.SetName(host, $"{row.Account.Kind.Name()} {row.Short}");
            return host;
        }
        var grid = new C.Grid { Height = 34, Margin = new W.Thickness(14, 0, 14, 0) };
        foreach (var width in new[] { 22d, 0, 86, 86, 84 }) grid.ColumnDefinitions.Add(new() { Width = width == 0 ? new W.GridLength(1, W.GridUnitType.Star) : new W.GridLength(width) });
        var ring = new C.Grid { Width = 22, Height = 22 };
        var first = row.Session ?? row.Weekly; var single = row.Session is null || row.Weekly is null;
        ring.Children.Add(DashboardView.Track(9, 2.5));
        if (first is not null && MetricPresentation.Fill(first, display) is double outer && outer > 0) ring.Children.Add(DashboardView.Arc(22, 9, 2.5, outer, MetricPresentation.BaseTone(first.Label)));
        if (!single) { ring.Children.Add(DashboardView.Track(5, 2.5)); if (MetricPresentation.Fill(row.Weekly!, display) is double inner && inner > 0) ring.Children.Add(DashboardView.Arc(22, 5, 2.5, inner, "Swk")); }
        grid.Children.Add(ring);
        var name = MiniParts.Text(accountName, 12, "Foreground", true); name.Margin = new W.Thickness(8, 0, 4, 0); Put(grid, name, 1);
        Put(grid, Value(row.Session, display, MetricPresentation.Severity(row.Session?.Percent, display)), 2);
        Put(grid, Value(row.Weekly, display, MetricPresentation.Severity(row.Weekly?.Percent, display, row.Pace)), 3);
        var verdict = MiniParts.Text(row.Pace is null ? (row.Session is not null ? AppStrings.Get("Metric.Window.5hLabel", display) : "") : row.Pace.FormatVerdict(display), 11, row.Pace is null ? "Muted" : row.Pace.RunsOut ? "Warning" : "Success"); verdict.HorizontalAlignment = W.HorizontalAlignment.Right; Put(grid, verdict, 4);
        var button = new C.Button { Content = grid, Padding = new W.Thickness(0), MinHeight = 34, HorizontalContentAlignment = W.HorizontalAlignment.Stretch };
        button.SetResourceReference(StyleProperty, "QuietButton");
        A.AutomationProperties.SetName(button, AppStrings.Format("Mini.Flyout.WeeklyChartA11y", display, accountName));
        A.AutomationProperties.SetItemStatus(button, AppStrings.Get(expanded == row.Account.Id ? "Mini.Flyout.Expanded" : "Mini.Flyout.Collapsed", display));
        button.Click += (_, _) => toggle(); host.Children.Add(button);
        if (row.HasError)
        {
            var noticeGrid = new C.Grid();
            noticeGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
            noticeGrid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
            var tone = row.NeedsReauth ? "Warning" : "Danger";
            var detail = !string.IsNullOrWhiteSpace(row.Error) ? row.Error : MiniParts.ErrorStatusText(row, display);
            var statusBlock = MiniParts.Text(detail, 10, tone);
            statusBlock.TextTrimming = W.TextTrimming.None;
            statusBlock.TextWrapping = W.TextWrapping.Wrap;
            statusBlock.Margin = new W.Thickness(0, 0, 8, 0);
            noticeGrid.Children.Add(statusBlock);
            Put(noticeGrid, ErrorActionButton(row, accountName, display), 1);
            var banner = new C.Border
            {
                CornerRadius = new W.CornerRadius(6),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(8, 5, 8, 5),
                Margin = new W.Thickness(14, 0, 14, 6),
                Child = noticeGrid
            };
            banner.SetResourceReference(C.Border.BackgroundProperty, "Surface");
            banner.SetResourceReference(C.Border.BorderBrushProperty, "Border");
            host.Children.Add(banner);
        }
        if (expanded == row.Account.Id)
        {
            var details = new C.StackPanel { Margin = new W.Thickness(18, 8, 18, 12) };
            details.Children.Add(MiniParts.Text(AppStrings.Get("Dashboard.WeeklyPace", display), 12, "Foreground", true));
            if (row.Pace is WeeklyPace pace)
            {
                details.Children.Add(new C.Viewbox { Child = DashboardView.Chart(pace, display), Margin = new W.Thickness(0, 10, 0, 8) });
                details.Children.Add(MiniParts.Text(AppStrings.Format("Mini.Flyout.Projected", display, $"{pace.Used:0}", $"{pace.Projection:0}"), 11, "Muted"));
            }
            else details.Children.Add(MiniParts.Text(AppStrings.Get("Mini.Flyout.NoWeeklyReset", display), 11, "Muted"));
            host.Children.Add(details);
        }
        A.AutomationProperties.SetName(host, $"{row.Account.Kind.Name()} {row.Short}");
        return host;
    }

    private C.Button ErrorActionButton(MiniRow row, string accountName, DisplayPreferences display)
    {
        var isReauth = row.NeedsReauth;
        var label = AppStrings.Get(isReauth ? "Mini.Flyout.OpenToSignIn" : "Mini.Flyout.Retry", display);
        var tone = isReauth ? "Warning" : "Foreground";
        var action = new C.Button
        {
            Content = MiniParts.Text(label, 10, tone, true),
            Padding = new W.Thickness(8, 3, 8, 3),
            MinHeight = 24,
            HorizontalAlignment = W.HorizontalAlignment.Right,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        action.SetResourceReference(StyleProperty, "QuietButton");
        action.SetResourceReference(C.Control.BorderBrushProperty, "Border");
        action.SetResourceReference(C.Control.BackgroundProperty, "Surface");
        A.AutomationProperties.SetName(action, AppStrings.Format(isReauth ? "Mini.Flyout.OpenAppA11y" : "Mini.Flyout.RetryA11y", display, accountName));
        action.Click += (_, _) => { if (isReauth) OpenRequested?.Invoke(); else RefreshRequested?.Invoke(); };
        return action;
    }

    private static W.UIElement Value(Metric? metric, DisplayPreferences display, string tone)
    {
        if (metric is null || MetricPresentation.Fill(metric, display) is not double fill) return MiniParts.Text("-", 12, "Muted");
        var line = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        line.Children.Add(MiniParts.Text($"{fill:0}%", 12, tone, true));
        if (metric.ResetsAt is DateTimeOffset reset) { var time = MiniParts.Text(DashboardView.FormatReset(reset, display), 10, "Muted"); time.Margin = new W.Thickness(4, 0, 0, 0); line.Children.Add(time); }
        return line;
    }
    private static void Put(C.Grid grid, W.UIElement child, int column) { C.Grid.SetColumn(child, column); grid.Children.Add(child); }
}
