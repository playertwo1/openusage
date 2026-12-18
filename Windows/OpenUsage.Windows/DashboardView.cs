using W = System.Windows;
using C = System.Windows.Controls;
using S = System.Windows.Shapes;
using A = System.Windows.Automation;

namespace OpenUsage.Windows;

public sealed class AccountStatus
{
    public UsageSnapshot? Snapshot { get; set; }
    public DateTimeOffset? FetchedAt { get; set; }
    public string? Error { get; set; }
    public bool NeedsReauth { get; set; }
    public DateTimeOffset? RetryAfter { get; set; }
}

public sealed partial class DashboardView : C.UserControl
{
    public event Action<Account>? RenameRequested;
    public event Action<Account>? SignInAgainRequested;
    public event Action<Account>? RemoveRequested;
    public event Action? LayoutChanged;
    public event Action? AddRequested;
    public event Action? ShowAllRequested;
    public event Action? ManageRequested;
    private readonly bool manage;
    private readonly C.StackPanel groups = new();
    private readonly C.ScrollViewer scroll;
    private AccountStore store = null!;
    private DisplayPreferences display = new();
    private IReadOnlyDictionary<ProviderKind, ProviderStatusSnapshot> providerStatuses = new Dictionary<ProviderKind, ProviderStatusSnapshot>();
    internal static Action<string> StatusUrlOpener { get; set; } = WindowsIntegration.OpenUrl;
    internal int MeasureContentHeightCount { get; private set; }
    public double MeasureContentHeight(double width)
    {
        MeasureContentHeightCount++;
        groups.Measure(new W.Size(Math.Max(1, width - 44), double.PositiveInfinity));
        return groups.DesiredSize.Height + 22;
    }
    public DashboardView(bool manage = false)
    {
        this.manage = manage;
        scroll = new C.ScrollViewer { Content = groups, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled, Padding = new W.Thickness(22, 4, 22, 18), CanContentScroll = false };
        Content = scroll;
        SetResourceReference(BackgroundProperty, "Background");
    }
    public void Render(
        AccountStore store,
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        IReadOnlyDictionary<ProviderKind, ProviderStatusSnapshot>? providerStatuses = null)
    {
        this.store = store;
        display = store.State.Display;
        if (providerStatuses is not null) this.providerStatuses = providerStatuses;
        var offset = scroll.VerticalOffset;
        groups.Children.Clear();
        if (!manage) { RenderList(statuses); scroll.ScrollToVerticalOffset(offset); return; }
        RenderManage(statuses);
        scroll.ScrollToVerticalOffset(offset);
    }
    private C.Button Favorite(Account account, UsageSnapshot snapshot, Metric metric)
    {
        var pinned = store.IsPinned(account, metric);
        var a11y = AppStrings.Format(pinned ? "Dashboard.UnstarMetric" : "Dashboard.StarMetric", display, metric.Label);
        var button = IconButton(pinned ? "StarFilled" : "Star", a11y, () => Save(() =>
        {
            if (!pinned && snapshot.Metrics.Count(m => store.IsPinned(account, m)) >= 2)
                throw new ProviderException(AppStrings.Get("Dashboard.MaxStarsError", display));
            store.Edit(state => state.Pins[AccountStore.MetricKey(account.Id, metric.Label)] = !pinned);
        }));
        button.SetResourceReference(ForegroundProperty, pinned ? "Accent" : "Muted"); return button;
    }
    private static string ReauthActionLabel(ProviderKind kind, DisplayPreferences display)
        => AppStrings.Get(kind.UsesApiKey() ? "Dashboard.Menu.UpdateApiKey" : "Dashboard.Menu.SignInAgain", display);

    private C.ContextMenu AccountMenu(Account account)
    {
        var menu = Menu();
        Item(menu, AppStrings.Get("Dashboard.Menu.RenameAccount", display), () => RenameRequested?.Invoke(account));
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveAccountUp", display), () => Save(() => store.MoveAccount(account.Id, -1)));
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveAccountDown", display), () => Save(() => store.MoveAccount(account.Id, 1)));
        Item(menu, ReauthActionLabel(account.Kind, display), () => SignInAgainRequested?.Invoke(account));
        menu.Items.Add(new C.Separator());
        Item(menu, AppStrings.Get("Dashboard.Menu.RemoveAccount", display), () => RemoveRequested?.Invoke(account));
        return menu;
    }

    private W.UIElement ErrorNotice(Account account, string error, bool needsReauth, W.Thickness margin)
    {
        if (!needsReauth)
        {
            var plain = Text(error, 11, "Danger");
            plain.TextWrapping = W.TextWrapping.Wrap;
            plain.Margin = margin;
            return plain;
        }
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        var message = Text(error, 11, "Danger");
        message.TextWrapping = W.TextWrapping.Wrap;
        message.Margin = new W.Thickness(0, 0, 10, 0);
        row.Children.Add(message);

        var actionLabel = ReauthActionLabel(account.Kind, display);
        var recover = new C.Button
        {
            Content = actionLabel,
            FontSize = 11,
            Padding = new W.Thickness(10, 5, 10, 5),
            MinHeight = 26,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        recover.SetResourceReference(StyleProperty, "PrimaryButton");
        A.AutomationProperties.SetName(recover, AppStrings.Format("Dashboard.ReauthActionA11y", display, actionLabel, account.Label));
        recover.Click += (_, _) => SignInAgainRequested?.Invoke(account);
        Put(row, recover, 1);

        var banner = new C.Border
        {
            CornerRadius = new W.CornerRadius(8),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(10, 8, 10, 8),
            Margin = margin,
            Child = row
        };
        banner.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        banner.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        return banner;
    }

    private ProviderStatusSnapshot? ActiveProviderStatus(ProviderKind kind)
    {
        if (!display.CheckProviderStatus) return null;
        return providerStatuses.TryGetValue(kind, out var status) && !status.IsOperational ? status : null;
    }

    internal static string ProviderStatusSeverityLabel(ProviderHealthLevel level, DisplayPreferences display) => level switch
    {
        ProviderHealthLevel.Degraded => AppStrings.Get("ProviderStatus.Severity.Degraded", display),
        ProviderHealthLevel.PartialOutage => AppStrings.Get("ProviderStatus.Severity.PartialOutage", display),
        ProviderHealthLevel.MajorOutage => AppStrings.Get("ProviderStatus.Severity.MajorOutage", display),
        ProviderHealthLevel.Maintenance => AppStrings.Get("ProviderStatus.Severity.Maintenance", display),
        _ => AppStrings.Get("ProviderStatus.Severity.Operational", display)
    };

    private static string ProviderStatusSeverityBrush(ProviderHealthLevel level) => level switch
    {
        ProviderHealthLevel.MajorOutage => "Danger",
        ProviderHealthLevel.Degraded or ProviderHealthLevel.PartialOutage => "Warning",
        ProviderHealthLevel.Maintenance => "Accent",
        _ => "Success"
    };

    private C.Border ProviderStatusBadge(ProviderKind kind, ProviderStatusSnapshot status)
    {
        var severityLabel = ProviderStatusSeverityLabel(status.Level, display);
        var tone = ProviderStatusSeverityBrush(status.Level);
        var content = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        var dot = new S.Ellipse { Width = 6, Height = 6, VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(0, 0, 5, 0) };
        dot.SetResourceReference(S.Shape.FillProperty, tone);
        content.Children.Add(dot);
        content.Children.Add(Text(severityLabel, 9, tone, true));
        var badge = new C.Border
        {
            CornerRadius = new W.CornerRadius(4),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(6, 2, 6, 2),
            VerticalAlignment = W.VerticalAlignment.Center,
            Child = content
        };
        badge.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        badge.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        A.AutomationProperties.SetName(badge, AppStrings.Format("ProviderStatus.BadgeA11y", display, kind.Name(), severityLabel));
        return badge;
    }

    private W.UIElement ProviderStatusBanner(ProviderKind kind, ProviderStatusSnapshot status, W.Thickness margin)
    {
        var severityLabel = ProviderStatusSeverityLabel(status.Level, display);
        var tone = ProviderStatusSeverityBrush(status.Level);
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);

        var copy = new C.StackPanel { Margin = new W.Thickness(0, 0, 10, 0), VerticalAlignment = W.VerticalAlignment.Center };
        var headerText = status.UpdatedAt is DateTimeOffset updated
            ? $"{severityLabel} · {updated.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display))}"
            : severityLabel;
        var title = Text(headerText, 11, tone, true);
        title.TextWrapping = W.TextWrapping.Wrap;
        copy.Children.Add(title);

        var summaryText = string.IsNullOrWhiteSpace(status.Summary)
            ? AppStrings.Get("ProviderStatus.DefaultSummary", display)
            : status.Summary;
        if (!string.Equals(summaryText, severityLabel, StringComparison.OrdinalIgnoreCase))
        {
            var summary = Text(summaryText, 11, "Muted");
            summary.TextWrapping = W.TextWrapping.Wrap;
            summary.TextTrimming = W.TextTrimming.None;
            summary.Margin = new W.Thickness(0, 2, 0, 0);
            copy.Children.Add(summary);
        }
        row.Children.Add(copy);

        var action = new C.Button
        {
            Content = AppStrings.Get("ProviderStatus.OpenStatusPage", display),
            FontSize = 11,
            Padding = new W.Thickness(10, 5, 10, 5),
            MinHeight = 26,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        action.SetResourceReference(StyleProperty, "QuietButton");
        A.AutomationProperties.SetName(action, AppStrings.Format("ProviderStatus.OpenStatusPageA11y", display, kind.Name()));
        action.Click += (_, _) => OpenStatusUrl(status.StatusPageUrl);
        Put(row, action, 1);

        var banner = new C.Border
        {
            CornerRadius = new W.CornerRadius(8),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(10, 8, 10, 8),
            Margin = margin,
            Child = row
        };
        banner.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        banner.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        A.AutomationProperties.SetName(banner, AppStrings.Format("ProviderStatus.BannerA11y", display, kind.Name(), severityLabel));
        return banner;
    }

    private void OpenStatusUrl(string url)
    {
        try { StatusUrlOpener(url); }
        catch (Exception error)
        {
            AppLog.Error("OpenStatusPage", error);
            W.MessageBox.Show(AppLog.Friendly(error, display), "OpenUsage", W.MessageBoxButton.OK, W.MessageBoxImage.Error);
        }
    }
    private C.ContextMenu MetricMenu(Account account, UsageSnapshot snapshot, Metric metric)
    {
        var menu = Menu();
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveMetricUp", display), () => Save(() => store.MoveMetric(account, snapshot, metric.Label, -1)));
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveMetricDown", display), () => Save(() => store.MoveMetric(account, snapshot, metric.Label, 1)));
        Item(menu, AppStrings.Get(store.IsHidden(account, metric) ? "Dashboard.Menu.ShowMetric" : "Dashboard.Menu.HideMetric", display),
            () => SetVisible(account, metric, store.IsHidden(account, metric)));
        return menu;
    }
    private C.ContextMenu Menu()
    {
        var menu = new C.ContextMenu(); PresentationTheme.Apply(menu, display); menu.SetResourceReference(C.Control.BackgroundProperty, "Surface"); menu.SetResourceReference(C.Control.ForegroundProperty, "Foreground"); return menu;
    }
    private static void Item(C.ContextMenu menu, string title, Action action) { var item = new C.MenuItem { Header = title }; item.Click += (_, _) => action(); menu.Items.Add(item); }
    private void SetVisible(Account account, Metric metric, bool shown) => Save(() => store.Edit(state => { var key = AccountStore.MetricKey(account.Id, metric.Label); if (shown) state.Hidden.Remove(key); else state.Hidden.Add(key); }));
    private void Empty(bool first)
    {
        var empty = new C.StackPanel { Margin = new W.Thickness(5, 40, 5, 20) };
        var logos = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Center, Margin = new W.Thickness(0, 0, 0, 20) };
        foreach (var kind in new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor }) { var icon = PresentationTheme.ProviderIcon(kind, 30); icon.Margin = new W.Thickness(10, 0, 10, 0); logos.Children.Add(icon); }
        empty.Children.Add(logos);
        var title = Text(AppStrings.Get(first ? "Dashboard.Empty.TitleFirst" : "Dashboard.Empty.TitleFavorites", display), 18, "Foreground", true); title.TextAlignment = W.TextAlignment.Center; empty.Children.Add(title);
        var detail = Text(AppStrings.Get(first ? "Dashboard.Empty.DetailFirst" : "Dashboard.Empty.DetailFavorites", display), 12, "Muted"); detail.TextWrapping = W.TextWrapping.Wrap; detail.TextAlignment = W.TextAlignment.Center; detail.Margin = new W.Thickness(5, 10, 5, 20); empty.Children.Add(detail);
        if (first) { var add = new C.Button { Content = AppStrings.Get("Footer.AddAccount", display), HorizontalAlignment = W.HorizontalAlignment.Center }; add.SetResourceReference(StyleProperty, "PrimaryButton"); add.Click += (_, _) => AddRequested?.Invoke(); empty.Children.Add(add); }
        else
        {
            var actions = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Center };
            var showAllLabel = AppStrings.Get("Dashboard.Empty.ShowAll", display);
            var showAll = new C.Button { Content = showAllLabel, Margin = new W.Thickness(0, 0, 8, 0) };
            showAll.SetResourceReference(StyleProperty, "PrimaryButton");
            A.AutomationProperties.SetName(showAll, showAllLabel);
            showAll.Click += (_, _) => ShowAllRequested?.Invoke();
            var manageLabel = AppStrings.Get("Dashboard.Empty.OpenAccounts", display);
            var manageButton = new C.Button { Content = manageLabel };
            manageButton.SetResourceReference(StyleProperty, "QuietButton");
            A.AutomationProperties.SetName(manageButton, manageLabel);
            manageButton.Click += (_, _) => ManageRequested?.Invoke();
            actions.Children.Add(showAll);
            actions.Children.Add(manageButton);
            empty.Children.Add(actions);
        }
        groups.Children.Add(empty);
    }
    private static C.TextBlock Text(string value, double size, string brush, bool bold = false)
    {
        var text = new C.TextBlock { Text = value, FontSize = size, FontWeight = bold ? W.FontWeights.SemiBold : W.FontWeights.Normal, VerticalAlignment = W.VerticalAlignment.Center, TextTrimming = W.TextTrimming.CharacterEllipsis };
        text.SetResourceReference(C.TextBlock.ForegroundProperty, brush); return text;
    }
    private static C.Button IconButton(string icon, string name, Action action)
    {
        var button = new C.Button { Content = PresentationTheme.Icon(icon, 14), Width = 26, Height = 24, MinHeight = 0, Padding = new W.Thickness(4), VerticalAlignment = W.VerticalAlignment.Center, ToolTip = name };
        button.SetResourceReference(StyleProperty, "IconButton"); A.AutomationProperties.SetName(button, name); button.Click += (_, _) => action(); return button;
    }
    private static C.Grid Columns(params W.GridLength[] widths) { var grid = new C.Grid(); foreach (var width in widths) grid.ColumnDefinitions.Add(new() { Width = width }); return grid; }
    private static void Put(C.Grid grid, W.UIElement child, int column) { C.Grid.SetColumn(child, column); grid.Children.Add(child); }
    private void Save(Action change)
    {
        try { change(); LayoutChanged?.Invoke(); }
        catch (Exception error) { AppLog.Error("SaveLayout", error); W.MessageBox.Show(AppLog.Friendly(error, display), "OpenUsage", W.MessageBoxButton.OK, W.MessageBoxImage.Error); LayoutChanged?.Invoke(); }
    }
}
