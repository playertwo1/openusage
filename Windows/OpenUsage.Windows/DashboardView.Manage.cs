using W = System.Windows;
using C = System.Windows.Controls;
using S = System.Windows.Shapes;
using A = System.Windows.Automation;

namespace OpenUsage.Windows;

// Accounts: grouped by provider, one inset list per account and one 34px row per metric.
public sealed partial class DashboardView
{
    private void RenderManage(
        IReadOnlyDictionary<Guid, AccountStatus> statuses,
        DateTimeOffset now,
        IReadOnlyDictionary<(Guid AccountId, string MetricLabel), WeeklyPace?> paces)
    {
        foreach (var group in store.State.Accounts.GroupBy(a => a.Kind))
        {
            var members = group.ToArray();
            var header = Columns(W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto);
            header.Margin = new W.Thickness(4, 16, 0, 6);
            var icon = PresentationTheme.ProviderIcon(group.Key, 12); icon.Margin = new W.Thickness(0, 0, 6, 0); header.Children.Add(icon);
            Put(header, Text(group.Key.Name(), 11, "Muted", true), 1);
            Put(header, Text(members.Length == 1 ? AppStrings.Get("Dashboard.AccountsCountSingular", display) : AppStrings.Format("Dashboard.AccountsCountPlural", display, members.Length), 11, "Muted"), 2);
            var providerMenu = Menu();
            Item(providerMenu, AppStrings.Get("Dashboard.Menu.MoveProviderUp", display), () => Save(() => store.MoveProvider(group.Key, -1)));
            Item(providerMenu, AppStrings.Get("Dashboard.Menu.MoveProviderDown", display), () => Save(() => store.MoveProvider(group.Key, 1)));
            var providerActions = IconButton("More", AppStrings.Format("Dashboard.ProviderActionsA11y", display, group.Key.Name()), () => { });
            providerActions.Margin = new W.Thickness(4, 0, 0, 0); providerActions.ContextMenu = providerMenu;
            providerActions.Click += (_, _) => { providerMenu.PlacementTarget = providerActions; providerMenu.IsOpen = true; };
            Put(header, providerActions, 3);
            header.ContextMenu = providerMenu; groups.Children.Add(header);
            foreach (var account in members) groups.Children.Add(AccountList(account, statuses.GetValueOrDefault(account.Id), now, paces));
        }
        if (groups.Children.Count == 0) Empty(EmptyKind.First);
    }

    private W.UIElement AccountList(
        Account account,
        AccountStatus? status,
        DateTimeOffset now,
        IReadOnlyDictionary<(Guid AccountId, string MetricLabel), WeeklyPace?> paces)
    {
        var isEnabled = store.IsEnabled(account.Id);
        var list = new C.StackPanel();
        C.Grid.SetIsSharedSizeScope(list, true);
        var head = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto, W.GridLength.Auto);
        head.MinHeight = 40; head.Margin = new W.Thickness(12, 4, 8, 4);
        var name = Text(account.Label, 13, "Foreground", true); name.Margin = new W.Thickness(0, 0, 8, 0); head.Children.Add(name);
        if (!isEnabled)
        {
            var pausedPill = new C.Border
            {
                CornerRadius = new W.CornerRadius(4),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(6, 1, 6, 1),
                VerticalAlignment = W.VerticalAlignment.Center,
                Child = Text(AppStrings.Get("Dashboard.PausedBadge", display), 10, "Muted", true)
            };
            pausedPill.SetResourceReference(C.Border.BackgroundProperty, "Raised");
            pausedPill.SetResourceReference(C.Border.BorderBrushProperty, "Border");
            Put(head, pausedPill, 1);
        }
        else if (status?.Snapshot?.Plan is string plan)
        {
            var badge = new C.Border { CornerRadius = new W.CornerRadius(4), Padding = new W.Thickness(6, 1, 6, 1), VerticalAlignment = W.VerticalAlignment.Center, Child = Text(plan, 10, "Accent", true) };
            badge.SetResourceReference(C.Border.BackgroundProperty, "AccentSoft"); Put(head, badge, 1);
        }
        var more = IconButton("More", AppStrings.Get("Dashboard.AccountActionsA11y", display), () => { }); more.ContextMenu = AccountMenu(account); more.Margin = new W.Thickness(6, 0, 0, 0);
        more.Click += (_, _) => { more.ContextMenu.PlacementTarget = more; more.ContextMenu.IsOpen = true; }; Put(head, more, 2);
        list.Children.Add(head);
        if (!isEnabled)
        {
            list.Children.Add(Line());
            var pausedRow = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
            pausedRow.Margin = new W.Thickness(12, 8, 12, 8);
            var paused = Text(AppStrings.Get("Dashboard.AccountPaused", display), 11, "Muted");
            paused.TextWrapping = W.TextWrapping.Wrap;
            paused.Margin = new W.Thickness(0, 0, 10, 0);
            pausedRow.Children.Add(paused);

            var resume = new C.Button
            {
                Content = AppStrings.Get("Dashboard.ResumeAction", display),
                FontSize = 11,
                Padding = new W.Thickness(10, 5, 10, 5),
                MinHeight = 26,
                VerticalAlignment = W.VerticalAlignment.Center
            };
            resume.SetResourceReference(StyleProperty, "PrimaryButton");
            A.AutomationProperties.SetName(resume, AppStrings.Format("Dashboard.ResumeActionA11y", display, account.Label));
            resume.Click += (_, _) => Save(() => { store.SetEnabled(account.Id, true); AccountEnabledChanged?.Invoke(account, true); });
            Put(pausedRow, resume, 1);
            list.Children.Add(pausedRow);

            var pausedCard = new C.Border { CornerRadius = new W.CornerRadius(10), Child = list, ClipToBounds = true, Margin = new W.Thickness(0, 0, 0, 8), Opacity = 0.85 };
            pausedCard.SetResourceReference(C.Border.BackgroundProperty, "Surface"); A.AutomationProperties.SetName(pausedCard, AppStrings.Format("Dashboard.AccountMetricsA11y", display, account.Label)); return pausedCard;
        }
        if (status?.Error is string error) list.Children.Add(ErrorNotice(account, error, status.NeedsReauth, new W.Thickness(12, 0, 12, 8)));
        if (status?.Snapshot is UsageSnapshot snapshot)
            foreach (var metric in store.Ordered(account, snapshot)) { list.Children.Add(Line()); list.Children.Add(MetricLine(account, snapshot, metric, now, paces.GetValueOrDefault((account.Id, metric.Label)))); }
        else { list.Children.Add(Line()); var waiting = Text(status?.RetryAfter > now ? AppStrings.Get("Dashboard.WaitingRateLimitLong", display) : AppStrings.Get("Dashboard.FetchingUsage", display), 11, "Muted"); waiting.Margin = new W.Thickness(12, 8, 12, 8); list.Children.Add(waiting); }
        if (status?.FetchedAt is DateTimeOffset fetched)
        {
            list.Children.Add(Line());
            var stale = display.IsStale(fetched, now) ? AppStrings.Get("Dashboard.OutOfDateSuffix", display) : "";
            var updated = Text(AppStrings.Format("Dashboard.UpdatedAt", display, fetched.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display)), stale), 10, "Muted"); updated.Margin = new W.Thickness(12, 4, 12, 4); updated.MinHeight = 26; updated.VerticalAlignment = W.VerticalAlignment.Center; list.Children.Add(updated);
        }
        var card = new C.Border { CornerRadius = new W.CornerRadius(10), Child = list, ClipToBounds = true, Margin = new W.Thickness(0, 0, 0, 8) };
        card.SetResourceReference(C.Border.BackgroundProperty, "Surface"); A.AutomationProperties.SetName(card, AppStrings.Format("Dashboard.AccountMetricsA11y", display, account.Label)); return card;
    }

    private static C.Border Line() { var line = new C.Border { Height = 1 }; line.SetResourceReference(C.Border.BackgroundProperty, "Border"); return line; }

    private W.UIElement MetricLine(Account account, UsageSnapshot snapshot, Metric metric, DateTimeOffset now, WeeklyPace? pace)
    {
        var row = Columns(W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), new W.GridLength(54), new W.GridLength(40), W.GridLength.Auto, W.GridLength.Auto, W.GridLength.Auto);
        row.ColumnDefinitions[4].SharedSizeGroup = "MetricReset";
        var metricMenu = MetricMenu(account, snapshot, metric);
        row.MinHeight = 34; row.Margin = new W.Thickness(8, 5, 8, 5); row.ContextMenu = metricMenu;
        row.Children.Add(Favorite(account, snapshot, metric));
        var label = Text(metric.Label, 12, store.IsHidden(account, metric) ? "Muted" : "Foreground"); label.Margin = new W.Thickness(8, 0, 8, 0); Put(row, label, 1);
        if (metric.Text is null && metric.Unit == "percent" && MetricPresentation.Fill(metric, display) is double fill)
        {
            var bar = new C.Grid { Height = 3, Margin = new W.Thickness(0, 0, 8, 0) };
            var track = new C.Border { CornerRadius = new W.CornerRadius(2) }; track.SetResourceReference(C.Border.BackgroundProperty, "Track"); bar.Children.Add(track);
            var inner = new C.Border { CornerRadius = new W.CornerRadius(2), HorizontalAlignment = W.HorizontalAlignment.Left }; inner.SetResourceReference(C.Border.BackgroundProperty, MetricPresentation.BaseTone(metric.Label)); bar.Children.Add(inner);
            bar.SizeChanged += (_, e) => inner.Width = e.NewSize.Width * Math.Clamp(fill, 0, 100) / 100;
            A.AutomationProperties.SetName(bar, $"{metric.Label}: {MetricPresentation.Value(metric, display)}"); Put(row, bar, 2);
            var alert = MetricPresentation.Severity(metric.Percent, display, pace);
            var value = Text($"{fill:0}%", 12, alert, true); value.HorizontalAlignment = W.HorizontalAlignment.Right; Put(row, value, 3);
        }
        else
        {
            var value = Text(metric.Unit == "resets" ? $"{metric.Value:0}" : MetricPresentation.Value(metric, display), 12, metric.Unit == "resets" ? "Muted" : "Foreground", metric.Unit != "resets");
            value.HorizontalAlignment = W.HorizontalAlignment.Right; C.Grid.SetColumnSpan(value, 2); Put(row, value, 2);
        }
        var reset = metric.Unit == "resets" ? AppStrings.Get("Metric.Window.Resets", display) : metric.ResetsAt is DateTimeOffset at ? display.Reset == ResetDisplay.Exact ? at.ToLocalTime().ToString("ddd HH:mm", AppStrings.CultureFor(display)) : AppStrings.Format("Metric.CompactIn", display, Compact(at, display, now)) : "";
        var resetText = Text(reset, 10, "Muted"); resetText.HorizontalAlignment = W.HorizontalAlignment.Right; resetText.MaxWidth = 110; resetText.Margin = new W.Thickness(8, 0, 8, 0); Put(row, resetText, 4);
        var show = new C.CheckBox { IsChecked = !store.IsHidden(account, metric), HorizontalAlignment = W.HorizontalAlignment.Right, VerticalAlignment = W.VerticalAlignment.Center };
        show.SetResourceReference(StyleProperty, "Switch"); A.AutomationProperties.SetName(show, AppStrings.Format("Dashboard.ShowMetricA11y", display, metric.Label));
        show.Checked += (_, _) => SetVisible(account, metric, true); show.Unchecked += (_, _) => SetVisible(account, metric, false); Put(row, show, 5);
        var more = IconButton("More", AppStrings.Format("Dashboard.MetricActionsA11y", display, metric.Label), () => { });
        more.Margin = new W.Thickness(4, 0, 0, 0); more.ContextMenu = metricMenu;
        more.Click += (_, _) => { metricMenu.PlacementTarget = more; metricMenu.IsOpen = true; };
        Put(row, more, 6);
        A.AutomationProperties.SetName(row, metric.Label + ": " + MetricPresentation.Value(metric, display));
        return row;
    }
}
