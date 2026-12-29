using System.Globalization;
using System.Text;
using W = System.Windows;
using C = System.Windows.Controls;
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
    public event Action<Account>? ResetsRequested;
    public event Action<Account>? RemoveRequested;
    public event Action? LayoutChanged;
    public event Action<Account, bool>? AccountEnabledChanged;
    public event Action? AddRequested;
    public event Action? ShowAllRequested;
    public event Action? ManageRequested;
    public event Action<IReadOnlySet<Guid>>? RefreshAccountsRequested;
    private readonly bool manage;
    private readonly C.StackPanel groups = new();
    private readonly C.ScrollViewer scroll;
    private AccountStore store = null!;
    private DisplayPreferences display = new();
    private string? renderSignature;
    internal int RenderCount { get; private set; }
    internal int RebuildCount { get; private set; }
    internal int MeasureContentHeightCount { get; private set; }
    internal void InvalidateSignature() => renderSignature = null;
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
    public bool Render(AccountStore store, IReadOnlyDictionary<Guid, AccountStatus> statuses, TimeSpan? effectiveInterval = null)
        => Render(store, statuses, DateTimeOffset.UtcNow, effectiveInterval);

    internal bool Render(AccountStore store, IReadOnlyDictionary<Guid, AccountStatus> statuses, DateTimeOffset now, TimeSpan? effectiveInterval = null)
    {
        RenderCount++;
        this.store = store; display = store.State.Display;
        if (!manage) EnsureExpansionInitialized(statuses);
        var signature = BuildRenderSignature(statuses, now, effectiveInterval, out var overviewPaces, out var managePaces);
        if (renderSignature == signature) return false;
        renderSignature = signature;
        RebuildCount++;
        var offset = scroll.VerticalOffset;
        groups.Children.Clear();
        if (!manage) { RenderList(statuses, now, overviewPaces, effectiveInterval); scroll.ScrollToVerticalOffset(offset); return true; }
        RenderManage(statuses, now, managePaces, effectiveInterval);
        scroll.ScrollToVerticalOffset(offset);
        return true;
    }

    private string BuildRenderSignature(
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DateTimeOffset now,
        TimeSpan? effectiveInterval,
        out Dictionary<Guid, WeeklyPace?> overviewPaces,
        out Dictionary<(Guid AccountId, string MetricLabel), WeeklyPace?> managePaces)
    {
        overviewPaces = [];
        managePaces = [];
        const char field = '\u001f';
        const char record = '\u001e';
        var culture = AppStrings.CultureFor(display);
        var sb = new StringBuilder(512);
        sb.Append(manage ? 'M' : 'O').Append(field)
          .Append((int)PresentationTheme.ResolveMode(display)).Append(field)
          .Append(PresentationTheme.SystemThemeVersion).Append(field)
          .Append(AppStrings.ResolveLanguage(display.Language)).Append(field)
          .Append((int)display.Usage).Append(field)
          .Append((int)display.Reset).Append(field)
          .Append(display.FavoritesOnly ? '1' : '0').Append(field)
          .Append(display.HideAccountNames ? '1' : '0').Append(field)
          .Append(display.UnifyAccounts ? '1' : '0').Append(field)
          .Append(display.WarningLeft).Append(field)
          .Append(display.CriticalLeft).Append(field)
          .Append(display.WorkScheduleEnabled ? '1' : '0').Append(field)
          .Append(display.ExcludeWeekends ? '1' : '0').Append(field)
          .Append(display.WorkStartHour).Append(field)
          .Append(display.WorkEndHour).Append(field)
          .Append((int)display.RefreshInterval).Append(field)
          .Append(effectiveInterval?.Ticks ?? -1);
        if (!manage) sb.Append(field).Append(expanded?.ToString("N") ?? "");

        foreach (var account in store.State.Accounts)
        {
            sb.Append(record)
              .Append(account.Id.ToString("N")).Append(field)
              .Append((int)account.Kind).Append(field)
              .Append(account.Label).Append(field)
              .Append(store.IsEnabled(account.Id) ? '1' : '0').Append(field);

            var status = statuses.GetValueOrDefault(account.Id);
            sb.Append(status?.Error ?? "").Append(field)
              .Append(status?.NeedsReauth == true ? '1' : '0').Append(field)
              .Append(status?.RetryAfter > now ? '1' : '0').Append(field);

            if (status?.FetchedAt is DateTimeOffset fetched)
            {
                sb.Append(fetched.ToLocalTime().ToString("HH:mm", culture)).Append(field)
                  .Append(display.IsStale(fetched, now, effectiveInterval) ? '1' : '0');
            }
            sb.Append(field);

            if (status?.Snapshot is UsageSnapshot snapshot)
            {
                sb.Append('S').Append(field).Append(snapshot.Plan ?? "");
                foreach (var metric in store.Ordered(account, snapshot))
                {
                    sb.Append(field)
                      .Append(metric.Label).Append('|')
                      .Append(metric.Value.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                      .Append(metric.Limit?.ToString("R", CultureInfo.InvariantCulture) ?? "").Append('|')
                      .Append(metric.Unit).Append('|')
                      .Append(metric.Text ?? "").Append('|')
                      .Append(store.IsPinned(account, metric) ? '1' : '0').Append('|')
                      .Append(store.IsHidden(account, metric) ? '1' : '0').Append('|')
                      .Append(metric.ResetsAt is DateTimeOffset at ? FormatReset(at, display, now) : "");

                    if (manage && MetricPresentation.IsWeekly(metric))
                    {
                        var pace = WeeklyPace.From(metric, store.State.History.GetValueOrDefault(account.Id) ?? [], now, display);
                        managePaces[(account.Id, metric.Label)] = pace;
                        sb.Append('|').Append(pace?.RunsOut == true ? '1' : '0')
                          .Append('|').Append(pace is not null ? ((int)Math.Round(pace.Expected)).ToString(CultureInfo.InvariantCulture) : "");
                    }
                }

                if (!manage)
                {
                    var weekly = MetricPresentation.Window(snapshot.Metrics, true, m => IsOverviewVisible(account, m), m => store.IsPinned(account, m));
                    var pace = weekly is null ? null : WeeklyPace.From(weekly, store.State.History.GetValueOrDefault(account.Id) ?? [], now, display);
                    overviewPaces[account.Id] = pace;
                    if (pace is not null)
                    {
                        sb.Append(field).Append('P').Append(pace.RunsOut ? '1' : '0')
                          .Append('|').Append(((int)Math.Round(pace.Expected)).ToString(CultureInfo.InvariantCulture));
                        if (expanded == account.Id)
                        {
                            sb.Append('|').Append(pace.Start.UtcTicks)
                              .Append('|').Append(pace.Used.ToString("0", CultureInfo.InvariantCulture))
                              .Append('|').Append(pace.Projection.ToString("0", CultureInfo.InvariantCulture))
                              .Append('|').Append((int)Math.Round(pace.ElapsedHours * 60))
                              .Append('|').Append(pace.RunOutHours is double runOut ? Math.Round(runOut, 2).ToString("R", CultureInfo.InvariantCulture) : "")
                              .Append('|').Append(pace.Points.Count);
                            // The last point is "now": ElapsedHours and Used above already cover it at visible precision.
                            foreach (var point in pace.Points.SkipLast(1))
                            {
                                sb.Append(';').Append(Math.Round(point.Day, 4).ToString("R", CultureInfo.InvariantCulture))
                                  .Append(',').Append(Math.Round(point.Percent, 2).ToString("R", CultureInfo.InvariantCulture));
                            }
                        }
                    }
                }
            }
            else
            {
                sb.Append('N');
            }
        }
        return sb.ToString();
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
    private C.ContextMenu AccountMenu(Account account)
    {
        var menu = Menu();
        Item(menu, AppStrings.Get("Dashboard.Menu.RenameAccount", display), () => RenameRequested?.Invoke(account));
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveAccountUp", display), () => Save(() => store.MoveAccount(account.Id, -1)));
        Item(menu, AppStrings.Get("Dashboard.Menu.MoveAccountDown", display), () => Save(() => store.MoveAccount(account.Id, 1)));
        var enabled = store.IsEnabled(account.Id);
        Item(menu, AppStrings.Get(enabled ? "Dashboard.Menu.PauseAccount" : "Dashboard.Menu.ResumeAccount", display), () => Save(() => { store.SetEnabled(account.Id, !enabled); AccountEnabledChanged?.Invoke(account, !enabled); }));
        Item(menu, AmbientProjection.ReauthActionLabel(account, display), () => SignInAgainRequested?.Invoke(account));
        if (account.Kind is ProviderKind.Claude or ProviderKind.Codex)
            Item(menu, AppStrings.Get("Resets.Title", display), () => ResetsRequested?.Invoke(account));
        menu.Items.Add(new C.Separator());
        Item(menu, AppStrings.Get("Dashboard.Menu.RemoveAccount", display), () => RemoveRequested?.Invoke(account));
        return menu;
    }

    private W.UIElement ErrorNotice(Account account, string error, bool needsReauth, W.Thickness margin)
    {
        var actionLabel = needsReauth
            ? AmbientProjection.ReauthActionLabel(account, display)
            : AppStrings.Get("Dashboard.RetryAction", display);
        var a11yName = needsReauth
            ? AppStrings.Format("Dashboard.ReauthActionA11y", display, actionLabel, account.Label)
            : AppStrings.Format("Dashboard.RetryActionA11y", display, account.Label);
        Action onAction = needsReauth
            ? () => SignInAgainRequested?.Invoke(account)
            : () => RefreshAccountsRequested?.Invoke(new HashSet<Guid> { account.Id });
        return NoticeBanner(error, actionLabel, a11yName, primary: needsReauth, onAction, margin);
    }

    private static W.UIElement NoticeBanner(string messageText, string actionLabel, string a11yName, bool primary, Action onAction, W.Thickness margin)
    {
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        var message = Text(messageText, 11, "Danger");
        message.TextWrapping = W.TextWrapping.Wrap;
        message.Margin = new W.Thickness(0, 0, 10, 0);
        row.Children.Add(message);

        var action = new C.Button
        {
            Content = actionLabel,
            FontSize = 11,
            Padding = new W.Thickness(10, 5, 10, 5),
            MinHeight = 26,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        action.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "QuietButton");
        A.AutomationProperties.SetName(action, a11yName);
        action.Click += (_, _) => onAction();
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
        return banner;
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
    private enum EmptyKind { First, AllPaused, Favorites }

    private void Empty(EmptyKind kind)
    {
        var empty = new C.StackPanel { Margin = new W.Thickness(5, 40, 5, 20) };
        var logos = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Center, Margin = new W.Thickness(0, 0, 0, 20) };
        foreach (var kindLogo in new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor }) { var icon = PresentationTheme.ProviderIcon(kindLogo, 30); icon.Margin = new W.Thickness(10, 0, 10, 0); logos.Children.Add(icon); }
        empty.Children.Add(logos);
        var (titleKey, detailKey) = kind switch
        {
            EmptyKind.First => ("Dashboard.Empty.TitleFirst", "Dashboard.Empty.DetailFirst"),
            EmptyKind.AllPaused => ("Dashboard.Empty.TitlePaused", "Dashboard.Empty.DetailPaused"),
            _ => ("Dashboard.Empty.TitleFavorites", "Dashboard.Empty.DetailFavorites")
        };
        var title = Text(AppStrings.Get(titleKey, display), 18, "Foreground", true); title.TextAlignment = W.TextAlignment.Center; empty.Children.Add(title);
        var detail = Text(AppStrings.Get(detailKey, display), 12, "Muted"); detail.TextWrapping = W.TextWrapping.Wrap; detail.TextAlignment = W.TextAlignment.Center; detail.Margin = new W.Thickness(5, 10, 5, 20); empty.Children.Add(detail);
        if (kind == EmptyKind.First)
        {
            var addLabel = AppStrings.Get("Footer.AddAccount", display);
            var add = new C.Button { Content = addLabel, HorizontalAlignment = W.HorizontalAlignment.Center };
            add.SetResourceReference(StyleProperty, "PrimaryButton");
            A.AutomationProperties.SetName(add, addLabel);
            add.Click += (_, _) => AddRequested?.Invoke();
            empty.Children.Add(add);
        }
        else if (kind == EmptyKind.AllPaused)
        {
            var manageLabel = AppStrings.Get("Dashboard.Empty.OpenAccounts", display);
            var manageButton = new C.Button { Content = manageLabel, HorizontalAlignment = W.HorizontalAlignment.Center };
            manageButton.SetResourceReference(StyleProperty, "PrimaryButton");
            A.AutomationProperties.SetName(manageButton, manageLabel);
            manageButton.Click += (_, _) => ManageRequested?.Invoke();
            empty.Children.Add(manageButton);
        }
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
