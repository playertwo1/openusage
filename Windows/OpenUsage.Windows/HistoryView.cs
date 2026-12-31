using System.Globalization;
using System.Text;
using A = System.Windows.Automation;
using C = System.Windows.Controls;
using M = System.Windows.Media;
using S = System.Windows.Shapes;
using W = System.Windows;

namespace OpenUsage.Windows;

public sealed class HistoryView : C.UserControl
{
    private sealed record AccountOption(Account Account, string DisplayText)
    {
        public override string ToString() => DisplayText;
    }

    public event Action<Account>? AccountSelected;
    public event Action<Account>? RefreshRequested;
    public event Action<Account>? SignInAgainRequested;

    private readonly C.StackPanel body = new();
    private readonly C.ScrollViewer scroll;
    private AccountStore? store;
    private DisplayPreferences display = new();
    private string? renderSignature;
    private bool updatingSelector;

    public Guid? SelectedAccountId { get; private set; }
    public Account? SelectedAccount { get; private set; }

    internal int MeasureContentHeightCount { get; private set; }
    internal int RebuildCount { get; private set; }

    public HistoryView()
    {
        scroll = new C.ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled,
            Padding = new W.Thickness(22, 4, 22, 18),
            CanContentScroll = false
        };
        Content = scroll;
        SetResourceReference(BackgroundProperty, "Background");
    }

    internal void InvalidateSignature() => renderSignature = null;

    public double MeasureContentHeight(double width)
    {
        MeasureContentHeightCount++;
        body.Measure(new W.Size(Math.Max(1, width - 44), double.PositiveInfinity));
        return body.DesiredSize.Height + 22;
    }

    public Account? SyncSelection(AccountStore accountStore)
    {
        store = accountStore;
        display = accountStore.State.Display;
        var enabled = accountStore.State.Accounts.Where(a => accountStore.IsEnabled(a.Id)).ToList();
        if (enabled.Count == 0)
        {
            SelectedAccountId = null;
            SelectedAccount = null;
            return null;
        }
        var current = SelectedAccountId is Guid id ? enabled.FirstOrDefault(a => a.Id == id) : null;
        SelectedAccount = current ?? enabled[0];
        SelectedAccountId = SelectedAccount.Id;
        return SelectedAccount;
    }

    public void SelectAccount(Guid accountId)
    {
        if (store is null) return;
        var match = store.State.Accounts.FirstOrDefault(a => a.Id == accountId && store.IsEnabled(a.Id));
        if (match is null) return;
        SelectedAccount = match;
        SelectedAccountId = match.Id;
    }

    public bool Render(AccountStore accountStore, HistoryViewState state)
    {
        store = accountStore;
        display = accountStore.State.Display;
        var enabled = accountStore.State.Accounts.Where(a => accountStore.IsEnabled(a.Id)).ToList();
        var selected = SyncSelection(accountStore);
        var signature = BuildSignature(enabled, selected, state);
        if (renderSignature == signature) return false;
        renderSignature = signature;
        RebuildCount++;

        var offset = scroll.VerticalOffset;
        body.Children.Clear();

        if (selected is null)
        {
            var titleKey = accountStore.State.Accounts.Count == 0 ? "History.Empty.NoAccountsTitle" : "History.Empty.AllPausedTitle";
            var bodyKey = accountStore.State.Accounts.Count == 0 ? "History.Empty.NoAccountsBody" : "History.Empty.AllPausedBody";
            body.Children.Add(EmptyCard(AppStrings.Get(titleKey, display), AppStrings.Get(bodyKey, display)));
            scroll.ScrollToVerticalOffset(0);
            return true;
        }

        body.Children.Add(BuildControls(enabled, selected, state));
        body.Children.Add(BuildAccountHeader(selected, state));

        switch (state.State)
        {
            case HistoryLoadState.Unsupported:
                body.Children.Add(EmptyCard(
                    AppStrings.Get("History.Unsupported.Title", display),
                    AppStrings.Format("History.Unsupported.Body", display, selected.Kind.Name())));
                break;

            case HistoryLoadState.Loading:
            case HistoryLoadState.Idle:
                body.Children.Add(SurfaceCard(Text(AppStrings.Get("History.Loading", display), 12, "Muted"), new W.Thickness(14)));
                break;

            case HistoryLoadState.AuthRequired:
                var reauthLabel = AmbientProjection.ReauthActionLabel(selected, display);
                var reauthMsg = state.Message ?? MainForm.ErrorMessage(selected, ProviderException.Localized("Error.Provider.Unauthorized", 401), display);
                body.Children.Add(NoticeBanner(
                    reauthMsg,
                    "Danger",
                    reauthLabel,
                    AppStrings.Format("Dashboard.ReauthActionA11y", display, reauthLabel, AccountName(selected)),
                    primary: true,
                    () => SignInAgainRequested?.Invoke(selected)));
                break;

            case HistoryLoadState.RateLimited:
                var rateMsg = state.Message ?? FormatRateLimitMessage(state.RetryAfter);
                body.Children.Add(NoticeBanner(
                    rateMsg,
                    "Warning",
                    AppStrings.Get("History.Retry", display),
                    AppStrings.Get("History.RefreshA11y", display),
                    primary: false,
                    () => RefreshRequested?.Invoke(selected)));
                break;

            case HistoryLoadState.Error:
                body.Children.Add(NoticeBanner(
                    state.Message ?? AppStrings.Get("Error.Generic", display),
                    "Danger",
                    AppStrings.Get("History.Retry", display),
                    AppStrings.Get("History.RefreshA11y", display),
                    primary: false,
                    () => RefreshRequested?.Invoke(selected)));
                break;

            case HistoryLoadState.Empty:
                body.Children.Add(EmptyCard(
                    AppStrings.Get("History.Empty.NoActivityTitle", display),
                    AppStrings.Format("History.Empty.NoActivityBody", display, selected.Kind.Name())));
                break;

            case HistoryLoadState.Loaded when state.Snapshot is { } snapshot:
                if (snapshot.Days.Count == 0 && snapshot.Models.Count == 0)
                {
                    body.Children.Add(EmptyCard(
                        AppStrings.Get("History.Empty.NoActivityTitle", display),
                        AppStrings.Format("History.Empty.NoActivityBody", display, selected.Kind.Name())));
                }
                else
                {
                    RenderSnapshot(selected, snapshot);
                }
                break;
        }

        scroll.ScrollToVerticalOffset(offset);
        return true;
    }

    private void RenderSnapshot(Account selected, ProviderHistorySnapshot snapshot)
    {
        if (snapshot.IsPartial)
        {
            var notice = new C.Border
            {
                CornerRadius = new W.CornerRadius(8),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(12, 8, 12, 8),
                Margin = new W.Thickness(0, 0, 0, 10),
                Child = Text(AppStrings.Get("History.PartialDataNotice", display), 11, "Warning", wrap: true)
            };
            notice.SetResourceReference(C.Border.BackgroundProperty, "Surface");
            notice.SetResourceReference(C.Border.BorderBrushProperty, "Border");
            body.Children.Add(notice);
        }

        body.Children.Add(BuildSummaryStrip(snapshot));
        if (snapshot.Days.Count > 0)
            body.Children.Add(BuildDailyChartCard(selected, snapshot));
        if (snapshot.Models.Count > 0)
            body.Children.Add(BuildModelsCard(snapshot.Models));
        if (snapshot.Days.Count > 0)
            body.Children.Add(BuildDailyListCard(snapshot.Days));
    }

    private W.UIElement BuildControls(List<Account> enabled, Account selected, HistoryViewState state)
    {
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        row.Margin = new W.Thickness(0, 6, 0, 10);

        var selector = new C.ComboBox
        {
            HorizontalAlignment = W.HorizontalAlignment.Stretch,
            Margin = new W.Thickness(0, 0, 8, 0),
            MinHeight = 30
        };
        selector.SetResourceReference(StyleProperty, "Choice");
        A.AutomationProperties.SetName(selector, AppStrings.Get("History.AccountSelectorA11y", display));

        updatingSelector = true;
        try
        {
            var options = enabled.Select(a => new AccountOption(a, $"{a.Kind.Name()} · {AccountName(a)}")).ToList();
            selector.ItemsSource = options;
            selector.SelectedItem = options.FirstOrDefault(o => o.Account.Id == selected.Id);
        }
        finally
        {
            updatingSelector = false;
        }

        selector.SelectionChanged += (_, _) =>
        {
            if (updatingSelector || selector.SelectedItem is not AccountOption option) return;
            if (SelectedAccountId == option.Account.Id) return;
            SelectedAccount = option.Account;
            SelectedAccountId = option.Account.Id;
            AccountSelected?.Invoke(option.Account);
        };
        row.Children.Add(selector);

        var refresh = new C.Button
        {
            MinHeight = 30,
            Padding = new W.Thickness(10, 5, 10, 5),
            IsEnabled = state.State != HistoryLoadState.Loading && ProviderHistoryService.SupportsHistory(selected.Kind),
            VerticalAlignment = W.VerticalAlignment.Center
        };
        refresh.SetResourceReference(StyleProperty, "QuietButton");
        A.AutomationProperties.SetName(refresh, AppStrings.Get("History.RefreshA11y", display));
        var content = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        var icon = PresentationTheme.Icon("Refresh", 14);
        icon.Margin = new W.Thickness(0, 0, 6, 0);
        content.Children.Add(icon);
        content.Children.Add(Text(AppStrings.Get("History.Refresh", display), 12, "Foreground"));
        refresh.Content = content;
        refresh.Click += (_, _) => RefreshRequested?.Invoke(selected);
        Put(row, refresh, 1);

        return row;
    }

    private W.UIElement BuildAccountHeader(Account selected, HistoryViewState state)
    {
        var row = Columns(W.GridLength.Auto, new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        var icon = PresentationTheme.ProviderIcon(selected.Kind, 22);
        icon.Margin = new W.Thickness(0, 0, 10, 0);
        icon.VerticalAlignment = W.VerticalAlignment.Center;
        row.Children.Add(icon);

        var names = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        names.Children.Add(Text($"{selected.Kind.Name()} · {AccountName(selected)}", 14, "Foreground", bold: true, wrap: true));
        names.Children.Add(Text(FormatRange(state.Snapshot), 11, "Muted"));
        Put(row, names, 1);

        if (state.Snapshot is { } snap)
        {
            var stamp = snap.FetchedAtUtc.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display));
            var badgeText = AppStrings.Format(state.FromCache ? "History.CachedAt" : "History.UpdatedAt", display, stamp);
            var badge = new C.Border
            {
                CornerRadius = new W.CornerRadius(4),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(6, 2, 6, 2),
                VerticalAlignment = W.VerticalAlignment.Center,
                Margin = new W.Thickness(8, 0, 0, 0),
                Child = Text(badgeText, 10, "Muted")
            };
            badge.SetResourceReference(C.Border.BackgroundProperty, "Raised");
            badge.SetResourceReference(C.Border.BorderBrushProperty, "Border");
            Put(row, badge, 2);
        }

        return SurfaceCard(row, new W.Thickness(12, 10, 12, 10), marginBottom: 10);
    }

    private W.UIElement BuildSummaryStrip(ProviderHistorySnapshot snapshot)
    {
        var grid = Columns(
            new W.GridLength(1, W.GridUnitType.Star),
            new W.GridLength(1, W.GridUnitType.Star),
            new W.GridLength(1, W.GridUnitType.Star));
        grid.Children.Add(SummaryTile(AppStrings.Get("History.Summary.Spend", display), FormatSpend(snapshot.TotalSpendUsd), snapshot.TotalSpendUsd.HasValue));
        Put(grid, SummaryTile(AppStrings.Get("History.Summary.Requests", display), FormatCount(snapshot.TotalRequests), snapshot.TotalRequests.HasValue), 1);
        Put(grid, SummaryTile(AppStrings.Get("History.Summary.Tokens", display), FormatTokens(snapshot.TotalTokens), snapshot.TotalTokens.HasValue), 2);
        var card = SurfaceCard(grid, new W.Thickness(12, 10, 12, 10), marginBottom: 10);
        A.AutomationProperties.SetName(card, AppStrings.Get("History.A11y.SummaryGroup", display));
        return card;
    }

    private W.UIElement SummaryTile(string label, string value, bool available)
    {
        var stack = new C.StackPanel();
        stack.Children.Add(Text(label, 11, "Muted"));
        stack.Children.Add(Text(value, available ? 16 : 13, available ? "Foreground" : "Muted", bold: available));
        return stack;
    }

    private W.UIElement BuildDailyChartCard(Account selected, ProviderHistorySnapshot snapshot)
    {
        var panel = new C.StackPanel();
        var title = ChartTitle(snapshot.PrimaryMetric);
        var header = Text(title, 12, "Foreground", bold: true);
        header.Margin = new W.Thickness(0, 0, 0, 8);
        panel.Children.Add(header);

        var chart = new C.Viewbox
        {
            Stretch = M.Stretch.Uniform,
            Child = BuildBarChartCanvas(selected, snapshot, title)
        };
        panel.Children.Add(chart);
        return SurfaceCard(panel, new W.Thickness(12, 10, 12, 10), marginBottom: 10);
    }

    private C.Canvas BuildBarChartCanvas(Account selected, ProviderHistorySnapshot snapshot, string title)
    {
        const double width = 440, height = 138, left = 48, top = 10, plotWidth = 380, plotHeight = 96;
        var canvas = new C.Canvas { Width = width, Height = height };
        var values = snapshot.Days.Select(d => PrimaryValue(d, snapshot.PrimaryMetric)).ToArray();
        var max = values.Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(0d).Max();
        var scaleMax = max > 0 ? max : 1d;

        for (var i = 0; i <= 2; i++)
        {
            var fraction = i / 2d;
            var y = top + (1 - fraction) * plotHeight;
            var line = new S.Line { X1 = left, Y1 = y, X2 = left + plotWidth, Y2 = y, StrokeThickness = 1, Opacity = 0.6 };
            line.SetResourceReference(S.Shape.StrokeProperty, "Border");
            canvas.Children.Add(line);

            var axisLabel = Text(FormatAxisValue(scaleMax * fraction, snapshot.PrimaryMetric), 9, "Muted");
            axisLabel.Width = left - 6;
            axisLabel.TextAlignment = W.TextAlignment.Right;
            C.Canvas.SetLeft(axisLabel, 0);
            C.Canvas.SetTop(axisLabel, y - 6);
            canvas.Children.Add(axisLabel);
        }

        var count = snapshot.Days.Count;
        var slot = plotWidth / Math.Max(1, count);
        var barWidth = Math.Clamp(slot * 0.68, 4, 24);
        for (var i = 0; i < count; i++)
        {
            var x = left + i * slot + (slot - barWidth) / 2d;
            var value = values[i];
            if (value is double v && v > 0)
            {
                var barHeight = Math.Max(2, v / scaleMax * plotHeight);
                var rect = new S.Rectangle
                {
                    Width = barWidth,
                    Height = barHeight,
                    RadiusX = 2,
                    RadiusY = 2
                };
                rect.SetResourceReference(S.Shape.FillProperty, "Accent");
                C.Canvas.SetLeft(rect, x);
                C.Canvas.SetTop(rect, top + plotHeight - barHeight);
                canvas.Children.Add(rect);
            }
            else if (value is null)
            {
                var missingTick = new S.Rectangle { Width = barWidth, Height = 2, Opacity = 0.45 };
                missingTick.SetResourceReference(S.Shape.FillProperty, "Track");
                C.Canvas.SetLeft(missingTick, x);
                C.Canvas.SetTop(missingTick, top + plotHeight - 2);
                canvas.Children.Add(missingTick);
            }
        }

        var labelIndices = count <= 1 ? new[] { 0 } : count == 2 ? new[] { 0, 1 } : new[] { 0, count / 2, count - 1 };
        foreach (var index in labelIndices.Distinct())
        {
            var dateLabel = Text(snapshot.Days[index].DateUtc.ToString("MM-dd", CultureInfo.InvariantCulture), 9, "Muted");
            dateLabel.Width = 42;
            dateLabel.TextAlignment = W.TextAlignment.Center;
            var centerX = left + index * slot + slot / 2d;
            C.Canvas.SetLeft(dateLabel, Math.Clamp(centerX - 21, left - 4, left + plotWidth - 38));
            C.Canvas.SetTop(dateLabel, top + plotHeight + 6);
            canvas.Children.Add(dateLabel);
        }

        A.AutomationProperties.SetName(
            canvas,
            AppStrings.Format("History.Chart.A11y", display, title, $"{selected.Kind.Name()} {AccountName(selected)}", count));
        return canvas;
    }

    private W.UIElement BuildModelsCard(IReadOnlyList<HistoryModelBreakdown> models)
    {
        var stack = new C.StackPanel();
        var heading = Text(AppStrings.Get("History.Section.Models", display), 12, "Foreground", bold: true);
        heading.Margin = new W.Thickness(0, 0, 0, 6);
        stack.Children.Add(heading);

        var shown = models.Take(12).ToList();
        for (var i = 0; i < shown.Count; i++)
        {
            if (i != 0) stack.Children.Add(Divider());
            var item = shown[i];
            var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
            row.Margin = new W.Thickness(0, 6, 0, 6);

            var left = new C.StackPanel { Margin = new W.Thickness(0, 0, 10, 0) };
            var name = Text(item.Model, 12, "Foreground", bold: true);
            name.TextTrimming = W.TextTrimming.CharacterEllipsis;
            left.Children.Add(name);
            var details = string.Join(" · ",
                AppStrings.Format("History.ModelRequests", display, FormatCountShort(item.Requests)),
                AppStrings.Format("History.ModelTokens", display, FormatTokensShort(item.TotalTokens)));
            left.Children.Add(Text(details, 10, "Muted"));
            row.Children.Add(left);

            var right = Text(FormatSpendShort(item.SpendUsd), 12, item.SpendUsd.HasValue ? "Foreground" : "Muted", bold: item.SpendUsd.HasValue);
            right.VerticalAlignment = W.VerticalAlignment.Center;
            Put(row, right, 1);
            stack.Children.Add(row);
        }

        var card = SurfaceCard(stack, new W.Thickness(12, 10, 12, 10), marginBottom: 10);
        A.AutomationProperties.SetName(card, AppStrings.Get("History.A11y.ModelsGroup", display));
        return card;
    }

    private W.UIElement BuildDailyListCard(IReadOnlyList<HistoryDay> days)
    {
        var stack = new C.StackPanel();
        var heading = Text(AppStrings.Get("History.Section.Daily", display), 12, "Foreground", bold: true);
        heading.Margin = new W.Thickness(0, 0, 0, 6);
        stack.Children.Add(heading);

        var ordered = days.OrderByDescending(d => d.DateUtc).Take(30).ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i != 0) stack.Children.Add(Divider());
            var day = ordered[i];
            var row = Columns(new W.GridLength(86), new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
            row.Margin = new W.Thickness(0, 5, 0, 5);
            row.Children.Add(Text(day.DateUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 11, "Muted"));

            var middle = Text(
                string.Join(" · ",
                    AppStrings.Format("History.ModelRequests", display, FormatCountShort(day.Requests)),
                    AppStrings.Format("History.ModelTokens", display, FormatTokensShort(day.TotalTokens))),
                11,
                "Muted");
            middle.TextTrimming = W.TextTrimming.CharacterEllipsis;
            Put(row, middle, 1);

            var right = Text(FormatSpendShort(day.SpendUsd), 11, day.SpendUsd.HasValue ? "Foreground" : "Muted", bold: day.SpendUsd.HasValue);
            right.Margin = new W.Thickness(8, 0, 0, 0);
            Put(row, right, 2);
            stack.Children.Add(row);
        }

        var card = SurfaceCard(stack, new W.Thickness(12, 10, 12, 10), marginBottom: 4);
        A.AutomationProperties.SetName(card, AppStrings.Get("History.A11y.DailyGroup", display));
        return card;
    }

    private string AccountName(Account account)
        => MetricPresentation.AccountName(account, store!.State.Accounts, display.HideAccountNames, display);

    private string FormatRange(ProviderHistorySnapshot? snapshot)
    {
        if (snapshot?.RangeStartUtc is DateOnly start && snapshot.RangeEndUtc is DateOnly end)
        {
            var s = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var e = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return start == end
                ? AppStrings.Format("History.RangeSingleDayUtc", display, s)
                : AppStrings.Format("History.RangeUtc", display, s, e);
        }
        return AppStrings.Get("History.RangeLast30DaysUtc", display);
    }

    private string FormatRateLimitMessage(DateTimeOffset? retryAfter)
    {
        if (retryAfter is DateTimeOffset until)
        {
            var stamp = until.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display));
            return AppStrings.Format("History.RateLimitedUntil", display, stamp);
        }
        return AppStrings.Get("History.RateLimited", display);
    }

    private string ChartTitle(HistoryPrimaryMetric metric) => metric switch
    {
        HistoryPrimaryMetric.SpendUsd => AppStrings.Get("History.Chart.DailySpend", display),
        HistoryPrimaryMetric.Tokens => AppStrings.Get("History.Chart.DailyTokens", display),
        _ => AppStrings.Get("History.Chart.DailyRequests", display)
    };

    private static double? PrimaryValue(HistoryDay day, HistoryPrimaryMetric metric) => metric switch
    {
        HistoryPrimaryMetric.SpendUsd => day.SpendUsd,
        HistoryPrimaryMetric.Tokens => day.TotalTokens,
        _ => day.Requests
    };

    private string FormatSpend(double? value)
        => value is double v ? "$" + v.ToString("0.00", AppStrings.CultureFor(display)) : AppStrings.Get("History.Unavailable", display);

    private string FormatSpendShort(double? value)
        => value is double v ? "$" + v.ToString("0.00", AppStrings.CultureFor(display)) : "—";

    private string FormatCount(long? value)
        => value is long v ? v.ToString("N0", AppStrings.CultureFor(display)) : AppStrings.Get("History.Unavailable", display);

    private string FormatCountShort(long? value)
        => value is long v ? v.ToString("N0", AppStrings.CultureFor(display)) : "—";

    private string FormatTokens(long? value)
        => value is long v ? ProviderHistoryMappers.FormatCompactNumber(v, AppStrings.CultureFor(display)) : AppStrings.Get("History.Unavailable", display);

    private string FormatTokensShort(long? value)
        => value is long v ? ProviderHistoryMappers.FormatCompactNumber(v, AppStrings.CultureFor(display)) : "—";

    private string FormatAxisValue(double value, HistoryPrimaryMetric metric)
    {
        var culture = AppStrings.CultureFor(display);
        return metric switch
        {
            HistoryPrimaryMetric.SpendUsd => "$" + (value >= 10 ? value.ToString("0", culture) : value.ToString("0.00", culture)),
            HistoryPrimaryMetric.Tokens => ProviderHistoryMappers.FormatCompactNumber((long)Math.Round(value), culture),
            _ => ProviderHistoryMappers.FormatCompactNumber((long)Math.Round(value), culture)
        };
    }

    private string BuildSignature(List<Account> enabled, Account? selected, HistoryViewState state)
    {
        var sb = new StringBuilder(256);
        sb.Append((int)PresentationTheme.ResolveMode(display)).Append('|')
          .Append(PresentationTheme.SystemThemeVersion).Append('|')
          .Append(AppStrings.ResolveLanguage(display.Language)).Append('|')
          .Append(display.HideAccountNames ? '1' : '0').Append('|')
          .Append(store!.State.Accounts.Count).Append('|')
          .Append(selected?.Id.ToString("N") ?? "").Append('|')
          .Append((int)state.State).Append('|')
          .Append(state.FromCache ? '1' : '0').Append('|')
          .Append(state.Message ?? "").Append('|')
          .Append(state.RetryAfter?.UtcTicks ?? -1).Append('|')
          .Append(state.Snapshot?.FetchedAtUtc.UtcTicks ?? -1).Append('|')
          .Append(state.Snapshot?.Days.Count ?? -1).Append('|')
          .Append(state.Snapshot?.Models.Count ?? -1).Append('|')
          .Append(state.Snapshot?.IsPartial == true ? '1' : '0');
        foreach (var account in enabled)
            sb.Append(';').Append(account.Id.ToString("N")).Append(':').Append(AccountName(account));
        return sb.ToString();
    }

    private static C.Border EmptyCard(string title, string description)
    {
        var stack = new C.StackPanel();
        var heading = Text(title, 14, "Foreground", bold: true, wrap: true);
        heading.Margin = new W.Thickness(0, 0, 0, 4);
        stack.Children.Add(heading);
        stack.Children.Add(Text(description, 12, "Muted", wrap: true));
        return SurfaceCard(stack, new W.Thickness(16, 14, 16, 14));
    }

    private static C.Border NoticeBanner(string messageText, string tone, string actionLabel, string a11yName, bool primary, Action onAction)
    {
        var row = Columns(new W.GridLength(1, W.GridUnitType.Star), W.GridLength.Auto);
        var message = Text(messageText, 12, tone, wrap: true);
        message.Margin = new W.Thickness(0, 0, 10, 0);
        message.VerticalAlignment = W.VerticalAlignment.Center;
        row.Children.Add(message);

        var button = new C.Button
        {
            Content = actionLabel,
            FontSize = 11,
            Padding = new W.Thickness(10, 5, 10, 5),
            MinHeight = 28,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "QuietButton");
        A.AutomationProperties.SetName(button, a11yName);
        button.Click += (_, _) => onAction();
        Put(row, button, 1);

        return SurfaceCard(row, new W.Thickness(12, 10, 12, 10), marginBottom: 10);
    }

    private static C.Border SurfaceCard(W.UIElement child, W.Thickness padding, double marginBottom = 0)
    {
        var border = new C.Border
        {
            CornerRadius = new W.CornerRadius(10),
            BorderThickness = new W.Thickness(1),
            Padding = padding,
            Margin = new W.Thickness(0, 0, 0, marginBottom),
            Child = child
        };
        border.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        border.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        return border;
    }

    private static C.Border Divider()
    {
        var line = new C.Border { Height = 1, Opacity = 0.7 };
        line.SetResourceReference(C.Border.BackgroundProperty, "Border");
        return line;
    }

    private static C.TextBlock Text(string text, double size, string brush, bool bold = false, bool wrap = false)
    {
        var block = new C.TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = bold ? W.FontWeights.SemiBold : W.FontWeights.Normal,
            TextWrapping = wrap ? W.TextWrapping.Wrap : W.TextWrapping.NoWrap
        };
        block.SetResourceReference(C.TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static C.Grid Columns(params W.GridLength[] widths)
    {
        var grid = new C.Grid();
        foreach (var width in widths) grid.ColumnDefinitions.Add(new C.ColumnDefinition { Width = width });
        return grid;
    }

    private static void Put(C.Grid grid, W.UIElement element, int column)
    {
        C.Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }
}
