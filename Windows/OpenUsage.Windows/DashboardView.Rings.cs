using W = System.Windows;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using S = System.Windows.Shapes;
using A = System.Windows.Automation;

namespace OpenUsage.Windows;

// Overview: one grouped list, one 48px row per account, expandable into the weekly pace chart.
public sealed partial class DashboardView
{
    private Guid? expanded;
    private bool expansionInitialized;

    private bool IsOverviewVisible(Account account, Metric metric)
        => !store.IsHidden(account, metric) && (!display.FavoritesOnly || store.IsPinned(account, metric));

    private bool IsAccountVisible(Account account, AccountStatus? status)
        => !display.FavoritesOnly || status?.Snapshot is not UsageSnapshot snap || snap.Metrics.Any(m => IsOverviewVisible(account, m));

    private string FormatSummary(IEnumerable<Metric> metrics)
        => string.Join(" · ", metrics.Select(m => m.Label + " " + MetricPresentation.Value(m, display)));

    private void EnsureExpansionInitialized(IReadOnlyDictionary<Guid, AccountStatus> statuses)
    {
        if (expansionInitialized) return;
        expanded = store.State.Accounts.FirstOrDefault(account =>
        {
            if (!store.IsEnabled(account.Id)) return false;
            var status = statuses.GetValueOrDefault(account.Id);
            return IsAccountVisible(account, status)
                && MetricPresentation.Window(status?.Snapshot?.Metrics, true, m => IsOverviewVisible(account, m), m => store.IsPinned(account, m)) is not null;
        })?.Id;
        expansionInitialized = expanded is not null;
    }

    private void RenderList(IReadOnlyDictionary<Guid, AccountStatus> statuses, DateTimeOffset now, IReadOnlyDictionary<Guid, WeeklyPace?> paces)
    {
        EnsureExpansionInitialized(statuses);
        var rows = new List<W.UIElement>();
        var unified = new HashSet<ProviderKind>();
        var enabledCount = 0;
        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;
            enabledCount++;
            if (display.UnifyAccounts)
            {
                var siblings = store.State.Accounts.Where(a => a.Kind == account.Kind && store.IsEnabled(a.Id)).ToList();
                if (UnifiedAccounts.ShouldUnify(display, siblings.Count))
                {
                    if (!unified.Add(account.Kind)) continue;
                    var group = UnifiedAccounts.Build(siblings, a => statuses.GetValueOrDefault(a.Id), display, IsOverviewVisible, now);
                    if (group is not null && (!display.FavoritesOnly || group.Metrics.Count > 0)) rows.Add(UnifiedItem(group, now));
                    continue;
                }
            }
            var status = statuses.GetValueOrDefault(account.Id);
            if (!IsAccountVisible(account, status)) continue;
            rows.Add(ListItem(account, status, now, paces.GetValueOrDefault(account.Id)));
        }
        if (rows.Count == 0)
        {
            var kind = store.State.Accounts.Count == 0
                ? EmptyKind.First
                : enabledCount == 0
                    ? EmptyKind.AllPaused
                    : EmptyKind.Favorites;
            Empty(kind);
            return;
        }
        var list = new C.StackPanel();
        for (var i = 0; i < rows.Count; i++)
        {
            if (i != 0) { var line = new C.Border { Height = 1 }; line.SetResourceReference(C.Border.BackgroundProperty, "Border"); list.Children.Add(line); }
            list.Children.Add(rows[i]);
        }
        var card = new C.Border { CornerRadius = new W.CornerRadius(10), Child = list, ClipToBounds = true, Margin = new W.Thickness(0, 0, 0, 8) };
        card.SetResourceReference(C.Border.BackgroundProperty, "Surface"); A.AutomationProperties.SetName(card, AppStrings.Get("Dashboard.A11y.AccountsGroup", display)); groups.Children.Add(card);
    }

    private W.UIElement ListItem(Account account, AccountStatus? status, DateTimeOffset now, WeeklyPace? pace)
    {
        var snapshot = status?.Snapshot;
        var session = MetricPresentation.Window(snapshot?.Metrics, false, m => IsOverviewVisible(account, m), m => store.IsPinned(account, m));
        var weekly = MetricPresentation.Window(snapshot?.Metrics, true, m => IsOverviewVisible(account, m), m => store.IsPinned(account, m));
        var open = expanded == account.Id;
        var item = new C.StackPanel(); var shown = AccountName(account);
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto);
        row.Margin = new W.Thickness(0, 12, 0, 10); row.Background = M.Brushes.Transparent;
        var title = Columns(W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star));
        var icon = PresentationTheme.ProviderIcon(account.Kind, 23); icon.Margin = new W.Thickness(0, 0, 10, 0); title.Children.Add(icon);
        var names = new C.StackPanel();
        names.Children.Add(Text(account.Kind.Name(), 15, "Foreground", true));
        var label = Text(shown, 12, "Muted"); label.TextWrapping = W.TextWrapping.Wrap; label.TextTrimming = W.TextTrimming.None;
        names.Children.Add(label); Put(title, names, 1); row.Children.Add(title);
        var badges = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        if (status?.FetchedAt is DateTimeOffset fetched && display.IsStale(fetched, now))
            badges.Children.Add(StaleBadge(fetched));
        if (snapshot?.Plan is string plan)
        {
            var badge = new C.Border { CornerRadius = new W.CornerRadius(4), Padding = new W.Thickness(6, 2, 6, 2), VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(badges.Children.Count > 0 ? 6 : 0, 0, 0, 0), Child = Text(plan, 9, "Accent", true) };
            badge.SetResourceReference(C.Border.BackgroundProperty, "AccentSoft"); badges.Children.Add(badge);
        }
        if (badges.Children.Count > 0) Put(row, badges, 1);
        var chevron = PresentationTheme.Icon(open ? "Up" : "Down", 16); chevron.Margin = new W.Thickness(8, 0, 0, 0); Put(row, chevron, 2);
        var head = new C.Button { Content = row, ContextMenu = RowMenu(account) };
        head.SetResourceReference(StyleProperty, "HeaderButton");
        A.AutomationProperties.SetName(head, $"{account.Kind.Name()} {shown}");
        A.AutomationProperties.SetItemStatus(head, AppStrings.Get(open ? "Mini.Flyout.Expanded" : "Mini.Flyout.Collapsed", display));
        head.Click += (_, _) => { expanded = open ? null : account.Id; LayoutChanged?.Invoke(); };
        item.Margin = new W.Thickness(12, 0, 12, 12);
        item.Children.Add(head);
        foreach (var (metric, caption) in new[] { (session, AppStrings.Get("Metric.Window.5h", display)), (weekly, AppStrings.Get("Metric.Window.Week", display)) })
        {
            if (metric is null) continue;
            var metricRow = Columns(new W.GridLength(68), new W.GridLength(1, W.GridUnitType.Star));
            metricRow.Margin = new W.Thickness(0, 3, 0, 9);
            metricRow.Children.Add(Text(caption, 12, "Muted"));
            Put(metricRow, Cell(metric, now), 1); item.Children.Add(metricRow);
        }
        if (status?.Error is string error)
        {
            item.Children.Add(ErrorNotice(account, error, status.NeedsReauth, new W.Thickness(0, 4, 0, 0)));
        }
        else if (session is null && weekly is null)
        {
            var message = Text(snapshot is null
                ? AppStrings.Get("Dashboard.WaitingProviderData", display)
                : FormatSummary(store.Ordered(account, snapshot).Where(m => IsOverviewVisible(account, m))), 12, "Muted");
            message.TextWrapping = W.TextWrapping.Wrap; item.Children.Add(message);
        }
        else
        {
            if (display.FavoritesOnly && snapshot is not null)
            {
                var extraFavorites = store.Ordered(account, snapshot)
                    .Where(m => IsOverviewVisible(account, m) && !ReferenceEquals(m, session) && !ReferenceEquals(m, weekly))
                    .ToList();
                if (extraFavorites.Count > 0)
                {
                    var extra = Text(FormatSummary(extraFavorites), 11, "Muted");
                    extra.TextWrapping = W.TextWrapping.Wrap;
                    if (pace?.RunsOut == true) extra.Margin = new W.Thickness(0, 0, 0, 4);
                    item.Children.Add(extra);
                }
            }
            if (pace?.RunsOut == true) item.Children.Add(Text(AppStrings.Get("Dashboard.WeeklyAbovePace", display), 11, "Warning"));
        }
        if (open) item.Children.Add(Details(pace));
        return item;
    }

    private W.UIElement UnifiedItem(UnifiedAccountGroup group, DateTimeOffset now)
    {
        var session = MetricPresentation.Window(group.Metrics, false);
        var weekly = MetricPresentation.Window(group.Metrics, true);
        var item = new C.StackPanel { Margin = new W.Thickness(12, 12, 12, 12) };
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        row.Margin = new W.Thickness(0, 0, 0, 10);
        var title = Columns(W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star));
        var icon = PresentationTheme.ProviderIcon(group.Kind, 23); icon.Margin = new W.Thickness(0, 0, 10, 0); title.Children.Add(icon);
        var names = new C.StackPanel();
        names.Children.Add(Text(group.Kind.Name(), 15, "Foreground", true));
        names.Children.Add(Text(AppStrings.Format("Dashboard.UnifiedAccountsCount", display, group.Count), 12, "Muted"));
        Put(title, names, 1); row.Children.Add(title);
        var badges = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        if (group.StaleCount > 0 && group.OldestFetchedAt is DateTimeOffset oldest)
            badges.Children.Add(StaleBadge(oldest));
        if (group.Plan is string plan)
        {
            var badge = new C.Border { CornerRadius = new W.CornerRadius(4), Padding = new W.Thickness(6, 2, 6, 2), VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(badges.Children.Count > 0 ? 6 : 0, 0, 0, 0), Child = Text(plan, 9, "Accent", true) };
            badge.SetResourceReference(C.Border.BackgroundProperty, "AccentSoft"); badges.Children.Add(badge);
        }
        if (badges.Children.Count > 0) Put(row, badges, 1);
        item.Children.Add(row);
        A.AutomationProperties.SetName(item, $"{group.Kind.Name()} {AppStrings.Format("Dashboard.UnifiedAccountsCount", display, group.Count)}");
        foreach (var (metric, caption) in new[] { (session, AppStrings.Get("Metric.Window.5h", display)), (weekly, AppStrings.Get("Metric.Window.Week", display)) })
        {
            if (metric is null) continue;
            var metricRow = Columns(new W.GridLength(68), new W.GridLength(1, W.GridUnitType.Star));
            metricRow.Margin = new W.Thickness(0, 3, 0, 9);
            metricRow.Children.Add(Text(caption, 12, "Muted"));
            Put(metricRow, Cell(metric, now), 1); item.Children.Add(metricRow);
        }
        var others = group.Metrics.Where(m => !ReferenceEquals(m, session) && !ReferenceEquals(m, weekly)).ToList();
        if (others.Count > 0)
        {
            var extra = Text(FormatSummary(others), 11, "Muted"); extra.TextWrapping = W.TextWrapping.Wrap; item.Children.Add(extra);
        }
        var notes = new List<string>();
        if (group.ErrorCount > 0) notes.Add(AppStrings.Format("Dashboard.UnifiedErrors", display, group.ErrorCount));
        if (group.LoadingCount > 0) notes.Add(AppStrings.Format("Dashboard.UnifiedLoading", display, group.LoadingCount));
        if (group.ErrorCount > 0)
        {
            var summary = string.Join(" · ", notes);
            if (group.NeedsReauthCount == 1)
            {
                var reauthAccount = group.NeedsReauthAccounts[0];
                var actionLabel = ReauthActionLabel(reauthAccount, display);
                var a11y = AppStrings.Format("Dashboard.ReauthActionA11y", display, actionLabel, reauthAccount.Label);
                item.Children.Add(NoticeBanner(summary, actionLabel, a11y, primary: true, () => SignInAgainRequested?.Invoke(reauthAccount), new W.Thickness(0, 4, 0, 0)));
            }
            else if (group.NeedsReauthCount > 1)
            {
                var actionLabel = AppStrings.Get("Dashboard.UnifiedOpenAccounts", display);
                var a11y = AppStrings.Format("Dashboard.UnifiedOpenAccountsA11y", display, group.Kind.Name());
                item.Children.Add(NoticeBanner(summary, actionLabel, a11y, primary: true, () => ManageRequested?.Invoke(), new W.Thickness(0, 4, 0, 0)));
            }
            else
            {
                var ids = group.ErroredAccounts.Select(a => a.Id).ToHashSet();
                var actionLabel = AppStrings.Get("Dashboard.RetryAction", display);
                var a11y = AppStrings.Format("Dashboard.UnifiedRetryA11y", display, group.Kind.Name());
                item.Children.Add(NoticeBanner(summary, actionLabel, a11y, primary: false, () => RefreshAccountsRequested?.Invoke(ids), new W.Thickness(0, 4, 0, 0)));
            }
        }
        else if (notes.Count > 0)
        {
            var note = Text(string.Join(" · ", notes), 11, "Muted");
            note.TextWrapping = W.TextWrapping.Wrap; note.Margin = new W.Thickness(0, 4, 0, 0); item.Children.Add(note);
        }
        else if (group.Metrics.Count == 0) item.Children.Add(Text(AppStrings.Get("Dashboard.WaitingProviderData", display), 12, "Muted"));
        return item;
    }

    private C.Border StaleBadge(DateTimeOffset fetchedAt)
    {
        var stamp = fetchedAt.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display));
        var detail = AppStrings.Format("Dashboard.StaleAt", display, stamp);
        var badge = new C.Border
        {
            CornerRadius = new W.CornerRadius(4),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(6, 2, 6, 2),
            VerticalAlignment = W.VerticalAlignment.Center,
            ToolTip = detail,
            Child = Text(AppStrings.Get("Dashboard.StaleBadge", display), 9, "Warning", true)
        };
        badge.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        badge.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        A.AutomationProperties.SetName(badge, detail);
        return badge;
    }

    private string AccountName(Account account) => MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display);

    // Bars keep their window colour; the value carries any usage warning.
    private W.UIElement Cell(Metric? metric, DateTimeOffset now)
    {
        if (metric is null || MetricPresentation.Fill(metric, display) is not double fill) { var none = Text("-", 12, "Muted"); none.HorizontalAlignment = W.HorizontalAlignment.Center; return none; }
        var alert = MetricPresentation.Severity(metric.Percent, display);
        var cell = Columns(new W.GridLength(1, W.GridUnitType.Star), new W.GridLength(88));
        cell.VerticalAlignment = W.VerticalAlignment.Center;
        var bar = new C.Grid { Height = 4, Margin = new W.Thickness(0, 0, 12, 0), VerticalAlignment = W.VerticalAlignment.Center };
        var track = new C.Border { CornerRadius = new W.CornerRadius(2) }; track.SetResourceReference(C.Border.BackgroundProperty, "Track"); bar.Children.Add(track);
        var fillBar = new C.Border { CornerRadius = new W.CornerRadius(2), HorizontalAlignment = W.HorizontalAlignment.Left }; fillBar.SetResourceReference(C.Border.BackgroundProperty, MetricPresentation.BaseTone(metric.Label)); bar.Children.Add(fillBar);
        bar.SizeChanged += (_, e) => fillBar.Width = e.NewSize.Width * Math.Clamp(fill, 0, 100) / 100;
        cell.Children.Add(bar);
        var value = new C.StackPanel { HorizontalAlignment = W.HorizontalAlignment.Right, VerticalAlignment = W.VerticalAlignment.Center };
        value.Children.Add(Text($"{fill:0}%", 14, alert, true));
        if (metric.ResetsAt is DateTimeOffset reset) value.Children.Add(Text(FormatReset(reset, display, now), 10, "Muted"));
        Put(cell, value, 1);
        A.AutomationProperties.SetName(cell, $"{metric.Label}: {MetricPresentation.Value(metric, display)}");
        return cell;
    }

    internal static string FormatReset(DateTimeOffset reset, DisplayPreferences display)
        => FormatReset(reset, display, DateTimeOffset.UtcNow);

    internal static string FormatReset(DateTimeOffset reset, DisplayPreferences display, DateTimeOffset now)
        => display.Reset == ResetDisplay.Exact
            ? reset.ToLocalTime().ToString("ddd HH:mm", AppStrings.CultureFor(display))
            : Compact(reset, display, now);

    internal static string Compact(DateTimeOffset reset, DisplayPreferences? display = null)
        => Compact(reset, display, DateTimeOffset.UtcNow);

    internal static string Compact(DateTimeOffset reset, DisplayPreferences? display, DateTimeOffset now)
    {
        return MetricPresentation.FormatDuration(now, reset) ?? AppStrings.Get("Metric.CompactDue", display);
    }

    private C.ContextMenu RowMenu(Account account)
    {
        var menu = AccountMenu(account);
        menu.Items.Insert(3, new C.Separator()); Item(menu, AppStrings.Get("Dashboard.Menu.MoveProviderUp", display), () => Save(() => store.MoveProvider(account.Kind, -1))); Item(menu, AppStrings.Get("Dashboard.Menu.MoveProviderDown", display), () => Save(() => store.MoveProvider(account.Kind, 1)));
        return menu;
    }

    internal static S.Path Arc(double size, double radius, double thickness, double fill, string tone)
    {
        var angle = Math.Clamp(fill, 0, 99.99) / 100 * 2 * Math.PI; var c = size / 2;
        var figure = new M.PathFigure(new W.Point(c, c - radius), [new M.ArcSegment(new W.Point(c + radius * Math.Sin(angle), c - radius * Math.Cos(angle)), new W.Size(radius, radius), 0, angle > Math.PI, M.SweepDirection.Clockwise, true)], false);
        var arc = new S.Path { Data = new M.PathGeometry([figure]), StrokeThickness = thickness, StrokeStartLineCap = M.PenLineCap.Round, StrokeEndLineCap = M.PenLineCap.Round };
        arc.SetResourceReference(S.Shape.StrokeProperty, tone); return arc;
    }

    internal static S.Ellipse Track(double radius, double thickness)
    {
        var track = new S.Ellipse { Width = radius * 2, Height = radius * 2, StrokeThickness = thickness, HorizontalAlignment = W.HorizontalAlignment.Center, VerticalAlignment = W.VerticalAlignment.Center };
        track.SetResourceReference(S.Shape.StrokeProperty, "Track"); return track;
    }

    private W.UIElement Details(WeeklyPace? pace)
    {
        var panel = new C.Grid { Margin = new W.Thickness(0, 10, 0, 10) };
        panel.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        panel.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        panel.RowDefinitions.Add(new() { Height = W.GridLength.Auto });
        if (pace is not null)
        {
            var title = Text(AppStrings.Get("Dashboard.WeeklyPace", display), 12, "Foreground", true); title.Margin = new W.Thickness(0, 0, 0, 8); panel.Children.Add(title);
            var chart = new C.Viewbox { Stretch = M.Stretch.Uniform, Child = Chart(pace, display), Margin = new W.Thickness(0, 0, 0, 5) };
            C.Grid.SetRow(chart, 1); panel.Children.Add(chart);
            var paceState = AppStrings.Get(pace.RunsOut ? "Dashboard.AbovePace" : "Dashboard.WithinPace", display);
            var state = Text(AppStrings.Format("Dashboard.WeeklyPaceState", display, $"{pace.Used:0}", paceState), 10, pace.RunsOut ? "Warning" : "Success");
            state.Margin = new W.Thickness(0, 0, 0, 4); C.Grid.SetRow(state, 2); panel.Children.Add(state);
        }
        else panel.Children.Add(Text(AppStrings.Get("Dashboard.NoWeeklyWindow", display), 11, "Muted"));
        return panel;
    }

    // Cumulative weekly use against the even-pace diagonal, with the projection to day 7 or to the 100% mark.
    internal static W.UIElement Chart(WeeklyPace pace, DisplayPreferences? display = null)
    {
        const double width = 430, height = 132, left = 34, top = 9, plotWidth = 385, plotHeight = 91;
        double X(double day) => left + day / 7 * plotWidth; double Y(double percent) => top + (100 - Math.Clamp(percent, 0, 100)) / 100 * plotHeight;
        var canvas = new C.Canvas { Width = width, Height = height, Margin = new W.Thickness(0), VerticalAlignment = W.VerticalAlignment.Top };
        S.Shape Stroke(S.Shape shape, string tone, double thickness, double opacity = 1, M.DoubleCollection? dashes = null) { shape.StrokeThickness = thickness; shape.Opacity = opacity; if (dashes is not null) shape.StrokeDashArray = dashes; shape.SetResourceReference(S.Shape.StrokeProperty, tone); canvas.Children.Add(shape); return shape; }
        for (var value = 0; value <= 100; value += 50)
        {
            var y = Y(value);
            Stroke(new S.Line { X1 = left, Y1 = y, X2 = width - 8, Y2 = y }, "Border", 1, .75);
            var label = Text($"{value}%", 9, "Muted"); label.Width = 29; label.TextAlignment = W.TextAlignment.Right;
            C.Canvas.SetLeft(label, 0); C.Canvas.SetTop(label, y - 7); canvas.Children.Add(label);
        }
        for (var day = 0; day <= 7; day++)
            Stroke(new S.Line { X1 = X(day), Y1 = top, X2 = X(day), Y2 = top + plotHeight }, "Border", 1, .45, [1, 3]);
        Stroke(new S.Line { X1 = X(0), Y1 = Y(0), X2 = X(7), Y2 = Y(100) }, "Muted", 1, 1, [3, 3]);
        var now = pace.ElapsedHours / 24; var end = pace.RunOutHours is double h ? h / 24 : 7; var endPercent = pace.RunOutHours is null ? pace.Projection : 100;
        Stroke(new S.Line { X1 = X(now), Y1 = Y(pace.Used), X2 = X(end), Y2 = Y(endPercent) }, "Swk", 1.5, .85, [2, 3]);
        if (pace.RunsOut) { var ring = new S.Ellipse { Width = 5, Height = 5 }; ring.StrokeThickness = 1.5; ring.SetResourceReference(S.Shape.StrokeProperty, "Danger"); C.Canvas.SetLeft(ring, X(end) - 2.5); C.Canvas.SetTop(ring, Y(100) - 2.5); canvas.Children.Add(ring); }
        var line = new S.Polyline { Points = new M.PointCollection(pace.Points.Select(p => new W.Point(X(p.Day), Y(p.Percent)))), StrokeLineJoin = M.PenLineJoin.Round };
        Stroke(line, "Swk", 2);
        var dot = new S.Ellipse { Width = 6, Height = 6 }; dot.SetResourceReference(S.Shape.FillProperty, "Accent"); C.Canvas.SetLeft(dot, X(now) - 3); C.Canvas.SetTop(dot, Y(pace.Used) - 3); canvas.Children.Add(dot);
        var culture = AppStrings.CultureFor(display);
        for (var i = 0; i < 7; i++)
        {
            var day = pace.Start.AddDays(i).ToLocalTime().ToString("ddd", culture);
            var label = Text(day[..Math.Min(3, day.Length)], 9, "Muted");
            label.Width = 42; label.TextAlignment = W.TextAlignment.Center; C.Canvas.SetLeft(label, X(i) - 21); C.Canvas.SetTop(label, top + plotHeight + 4); canvas.Children.Add(label);
        }
        A.AutomationProperties.SetName(canvas, AppStrings.Format("Dashboard.ChartA11y", display, $"{pace.Used:0}", $"{pace.Projection:0}"));
        return canvas;
    }
}
