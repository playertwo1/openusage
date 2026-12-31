using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace OpenUsage.Windows;

public sealed partial class ShellView
{
    public Func<Account, bool, CancellationToken, Task<ProviderUsageHistory>>? HistoryRequested;

    private Guid? selectedHistoryAccountId;
    private CancellationTokenSource? historyLoadCts;
    private Action? unloadHistoryPage;

    private FrameworkElement BuildHistoryPage()
    {
        unloadHistoryPage?.Invoke();

        var display = store.State.Display;
        var culture = AppStrings.CultureFor(display);
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        var enabledAccounts = store.State.Accounts.Where(a => store.IsEnabled(a.Id)).ToArray();
        if (enabledAccounts.Length == 0)
        {
            selectedHistoryAccountId = null;
            var emptyPanel = new StackPanel { Margin = new Thickness(20, 18, 20, 18) };
            emptyPanel.Children.Add(Text(S("History.Title"), 15, FontWeights.SemiBold));
            var emptyNote = Text(S("History.NoAccounts"), 12);
            emptyNote.TextWrapping = TextWrapping.Wrap;
            emptyNote.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            emptyNote.Margin = new Thickness(0, 10, 0, 0);
            emptyPanel.Children.Add(emptyNote);
            Grid.SetRow(emptyPanel, 1);
            root.Children.Add(emptyPanel);
            return root;
        }

        var selectedAccount = enabledAccounts.FirstOrDefault(a => a.Id == selectedHistoryAccountId)
            ?? enabledAccounts.FirstOrDefault(a => UsageHistoryService.SupportsHistory(a.Kind))
            ?? enabledAccounts[0];
        selectedHistoryAccountId = selectedAccount.Id;

        var header = new StackPanel { Margin = new Thickness(20, 14, 20, 10) };
        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition());
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleRow.Children.Add(Text(S("History.Title"), 15, FontWeights.SemiBold));

        var refreshHistoryBtn = Button(S("History.Refresh"), "QuietButton", () => { });
        refreshHistoryBtn.FontSize = 11;
        refreshHistoryBtn.Padding = new Thickness(10, 4, 10, 4);
        refreshHistoryBtn.MinHeight = 26;
        AutomationProperties.SetName(refreshHistoryBtn, S("History.RefreshA11y"));
        Grid.SetColumn(refreshHistoryBtn, 1);
        titleRow.Children.Add(refreshHistoryBtn);
        header.Children.Add(titleRow);

        var selector = new WpfComboBox
        {
            Margin = new Thickness(0, 10, 0, 0),
            MinHeight = 32
        };
        AutomationProperties.SetName(selector, S("History.AccountSelectorA11y"));
        foreach (var account in enabledAccounts)
        {
            var label = $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, display.HideAccountNames, display)}";
            selector.Items.Add(new ComboBoxItem { Content = label, Tag = account.Id });
        }
        selector.SelectedIndex = Array.FindIndex(enabledAccounts, a => a.Id == selectedAccount.Id);
        header.Children.Add(selector);

        var subtitle = Text("", 11);
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        subtitle.Margin = new Thickness(0, 6, 0, 0);
        header.Children.Add(subtitle);

        root.Children.Add(header);

        var bodyStack = new StackPanel { Margin = new Thickness(20, 4, 20, 14) };
        var scroll = new ScrollViewer
        {
            Content = bodyStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var disposed = false;
        void CancelInFlight()
        {
            if (historyLoadCts is null) return;
            try { historyLoadCts.Cancel(); } catch (ObjectDisposedException) { }
            historyLoadCts.Dispose();
            historyLoadCts = null;
        }
        void Unload()
        {
            if (disposed) return;
            disposed = true;
            CancelInFlight();
            if (ReferenceEquals(unloadHistoryPage, (Action)Unload))
                unloadHistoryPage = null;
        }
        unloadHistoryPage = Unload;
        root.Unloaded += (_, _) => Unload();

        void RenderMessage(string text, string brushKey, bool showRetry, Account target)
        {
            bodyStack.Children.Clear();
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 12, 14, 12),
                BorderThickness = new Thickness(1)
            };
            card.SetResourceReference(Border.BackgroundProperty, "Surface");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            var stack = new StackPanel();
            var message = Text(text, 12);
            message.TextWrapping = TextWrapping.Wrap;
            message.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            stack.Children.Add(message);
            if (showRetry)
            {
                var retry = Button(S("History.Retry"), "QuietButton", () => _ = LoadAsync(target, force: true));
                retry.HorizontalAlignment = WpfHorizontalAlignment.Left;
                retry.Margin = new Thickness(0, 10, 0, 0);
                stack.Children.Add(retry);
            }
            card.Child = stack;
            bodyStack.Children.Add(card);
            ContentChanged?.Invoke();
        }

        void RenderHistory(Account target, ProviderUsageHistory history)
        {
            bodyStack.Children.Clear();
            var accountLabel = MetricPresentation.AccountName(target, store.State.Accounts, display.HideAccountNames, display);
            if (history.Status == UsageHistoryStatus.Unsupported)
            {
                subtitle.Text = $"{target.Kind.Name()} · {accountLabel}";
                RenderMessage(F("History.Unsupported", target.Kind.Name()), "Muted", showRetry: false, target);
                return;
            }
            if (history.Status == UsageHistoryStatus.Empty || history.Days.Count == 0)
            {
                subtitle.Text = $"{target.Kind.Name()} · {accountLabel}";
                RenderMessage(S("History.Empty"), "Muted", showRetry: false, target);
                return;
            }

            var rangeText = history.RangeStartUtc is DateOnly start && history.RangeEndUtc is DateOnly end
                ? (start == end
                    ? F("History.SingleDayUtc", start.ToString("yyyy-MM-dd", culture))
                    : F("History.RangeUtc", start.ToString("yyyy-MM-dd", culture), end.ToString("yyyy-MM-dd", culture)))
                : "";
            subtitle.Text = string.IsNullOrEmpty(rangeText)
                ? $"{target.Kind.Name()} · {accountLabel}"
                : $"{target.Kind.Name()} · {accountLabel} · {rangeText}";

            if (history.IsPartial)
            {
                var partialNotice = Text(S("History.PartialData"), 11);
                partialNotice.TextWrapping = TextWrapping.Wrap;
                partialNotice.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
                partialNotice.Margin = new Thickness(0, 0, 0, 10);
                bodyStack.Children.Add(partialNotice);
            }

            var summaryGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            summaryGrid.ColumnDefinitions.Add(new ColumnDefinition());

            var spendText = history.TotalSpendUsd is double spend
                ? spend.ToString("$0.00", CultureInfo.InvariantCulture)
                : S("History.Unavailable");
            var reqText = history.TotalRequests is long req
                ? req.ToString("N0", culture)
                : S("History.Unavailable");
            var tokText = history.TotalTokens is long tok
                ? FormatCompactNumber(tok, culture)
                : S("History.Unavailable");

            var spendCard = HistoryMetricCard(S("History.Metric.Spend"), spendText, history.TotalSpendUsd.HasValue);
            var reqCard = HistoryMetricCard(S("History.Metric.Requests"), reqText, history.TotalRequests.HasValue);
            var tokCard = HistoryMetricCard(S("History.Metric.Tokens"), tokText, history.TotalTokens.HasValue);
            Grid.SetColumn(spendCard, 0);
            Grid.SetColumn(reqCard, 2);
            Grid.SetColumn(tokCard, 4);
            summaryGrid.Children.Add(spendCard);
            summaryGrid.Children.Add(reqCard);
            summaryGrid.Children.Add(tokCard);
            bodyStack.Children.Add(summaryGrid);

            bodyStack.Children.Add(BuildDailyChartCard(history.Days, display, culture));
            bodyStack.Children.Add(BuildModelBreakdownCard(history.Models, display, culture));
            ContentChanged?.Invoke();
        }

        async Task LoadAsync(Account target, bool force)
        {
            CancelInFlight();
            if (disposed) return;

            var currentLabel = MetricPresentation.AccountName(target, store.State.Accounts, display.HideAccountNames, display);
            subtitle.Text = $"{target.Kind.Name()} · {currentLabel}";

            if (!UsageHistoryService.SupportsHistory(target.Kind))
            {
                RenderMessage(F("History.Unsupported", target.Kind.Name()), "Muted", showRetry: false, target);
                return;
            }
            if (HistoryRequested is null)
            {
                RenderMessage(S("History.Empty"), "Muted", showRetry: false, target);
                return;
            }

            var cts = new CancellationTokenSource();
            historyLoadCts = cts;
            refreshHistoryBtn.IsEnabled = false;
            RenderMessage(S("History.Loading"), "Muted", showRetry: false, target);

            try
            {
                var result = await HistoryRequested(target, force, cts.Token);
                if (disposed || cts.IsCancellationRequested || selectedHistoryAccountId != target.Id) return;
                RenderHistory(target, result);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (ProviderException error) when (error.RequiresReauth || error.StatusCode is 401 or 403)
            {
                if (disposed || selectedHistoryAccountId != target.Id) return;
                RenderMessage(S("History.AuthRequired"), "Warning", showRetry: true, target);
            }
            catch (ProviderException error) when (error.StatusCode == 429)
            {
                if (disposed || selectedHistoryAccountId != target.Id) return;
                var retryAt = error.RetryAfter ?? (error.RetryAfterDelay is { } delay ? DateTimeOffset.UtcNow + delay : (DateTimeOffset?)null);
                var rateText = retryAt is DateTimeOffset until
                    ? F("History.RateLimitedUntil", until.ToLocalTime().ToString("HH:mm", culture))
                    : S("History.RateLimited");
                RenderMessage(rateText, "Warning", showRetry: true, target);
            }
            catch (Exception error)
            {
                if (disposed || selectedHistoryAccountId != target.Id) return;
                AppLog.Error("UsageHistory", error, target.Id);
                RenderMessage(F("History.Error", AppLog.Friendly(error, display)), "Danger", showRetry: true, target);
            }
            finally
            {
                if (!disposed && ReferenceEquals(historyLoadCts, cts))
                    refreshHistoryBtn.IsEnabled = true;
            }
        }

        selector.SelectionChanged += (_, _) =>
        {
            if (selector.SelectedItem is ComboBoxItem { Tag: Guid id }
                && enabledAccounts.FirstOrDefault(a => a.Id == id) is { } chosen)
            {
                selectedHistoryAccountId = chosen.Id;
                _ = LoadAsync(chosen, force: false);
            }
        };

        refreshHistoryBtn.Click += (_, _) =>
        {
            if (enabledAccounts.FirstOrDefault(a => a.Id == selectedHistoryAccountId) is { } current)
                _ = LoadAsync(current, force: true);
        };

        _ = LoadAsync(selectedAccount, force: false);
        return root;
    }

    private static Border HistoryMetricCard(string label, string value, bool hasValue)
    {
        var stack = new StackPanel();
        var title = Text(label, 10.5, FontWeights.Medium);
        title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var metric = Text(value, hasValue ? 15 : 11.5, hasValue ? FontWeights.SemiBold : FontWeights.Normal);
        metric.Margin = new Thickness(0, 4, 0, 0);
        if (!hasValue) metric.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        stack.Children.Add(title);
        stack.Children.Add(metric);
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1),
            Child = stack
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        AutomationProperties.SetName(card, $"{label}: {value}");
        return card;
    }

    private static Border BuildDailyChartCard(IReadOnlyList<UsageHistoryDay> days, DisplayPreferences display, CultureInfo culture)
    {
        var useSpend = days.Any(d => d.SpendUsd.HasValue);
        var useTokens = !useSpend && days.Any(d => d.TotalTokens.HasValue);
        double MetricOf(UsageHistoryDay day) =>
            useSpend ? (day.SpendUsd ?? 0d)
            : useTokens ? (day.TotalTokens ?? 0L)
            : (day.Requests ?? 0L);

        var maxVal = Math.Max(1e-9, days.Max(MetricOf));
        var barsGrid = new Grid { Height = 84, Margin = new Thickness(0, 8, 0, 6) };
        AutomationProperties.SetName(barsGrid, AppStrings.Get("History.ChartA11y", display));
        for (var i = 0; i < days.Count; i++)
        {
            barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var day = days[i];
            var raw = MetricOf(day);
            var height = raw <= 0 ? 3d : Math.Max(6d, Math.Round(raw / maxVal * 76d));
            var bar = new Border
            {
                Height = height,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(3, 3, 1, 1),
                Margin = new Thickness(1.5, 0, 1.5, 0)
            };
            bar.SetResourceReference(Border.BackgroundProperty, raw > 0 ? "Accent" : "Track");
            var valText = useSpend && day.SpendUsd is double s ? s.ToString("$0.00", CultureInfo.InvariantCulture)
                : useTokens && day.TotalTokens is long t ? AppStrings.Format("History.TokensCount", display, FormatCompactNumber(t, culture))
                : day.Requests is long r ? AppStrings.Format("History.RequestsCount", display, r.ToString("N0", culture))
                : AppStrings.Get("History.Unavailable", display);
            var tip = $"{day.Date.ToString("yyyy-MM-dd", culture)}: {valText}";
            bar.ToolTip = tip;
            AutomationProperties.SetName(bar, tip);
            Grid.SetColumn(bar, i);
            barsGrid.Children.Add(bar);
        }

        var axisRow = new Grid();
        axisRow.ColumnDefinitions.Add(new ColumnDefinition());
        axisRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var firstDate = Text(days[0].Date.ToString("MM-dd", culture), 10);
        firstDate.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var lastDate = Text(days[^1].Date.ToString("MM-dd", culture), 10);
        lastDate.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(lastDate, 1);
        axisRow.Children.Add(firstDate);
        axisRow.Children.Add(lastDate);

        var content = new StackPanel();
        var heading = Text(AppStrings.Get("History.Section.DailyChart", display), 11.5, FontWeights.SemiBold);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        content.Children.Add(heading);
        content.Children.Add(barsGrid);
        content.Children.Add(axisRow);

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(1),
            Child = content
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }

    private static Border BuildModelBreakdownCard(IReadOnlyList<UsageHistoryModelBreakdown> models, DisplayPreferences display, CultureInfo culture)
    {
        var content = new StackPanel();
        var heading = Text(AppStrings.Get("History.Section.Models", display), 11.5, FontWeights.SemiBold);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        heading.Margin = new Thickness(0, 0, 0, 6);
        content.Children.Add(heading);

        if (models.Count == 0)
        {
            var empty = Text(AppStrings.Get("History.NoModels", display), 11);
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            content.Children.Add(empty);
        }
        else
        {
            foreach (var model in models.Take(10))
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var name = Text(model.Model, 11.5, FontWeights.Medium);
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                name.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(name);

                var parts = new List<string>(3);
                if (model.SpendUsd is double spend) parts.Add(spend.ToString("$0.00", CultureInfo.InvariantCulture));
                if (model.Requests is long req) parts.Add(AppStrings.Format("History.RequestsCount", display, req.ToString("N0", culture)));
                if (model.Tokens is long tok) parts.Add(AppStrings.Format("History.TokensCount", display, FormatCompactNumber(tok, culture)));
                var detailsText = parts.Count > 0 ? string.Join(" · ", parts) : AppStrings.Get("History.Unavailable", display);
                var details = Text(detailsText, 11);
                details.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                Grid.SetColumn(details, 1);
                row.Children.Add(details);

                content.Children.Add(row);
            }
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 10),
            BorderThickness = new Thickness(1),
            Child = content
        };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }

    private static string FormatCompactNumber(long value, CultureInfo culture)
    {
        if (value >= 1_000_000) return $"{(value / 1_000_000d).ToString("0.#", culture)}M";
        if (value >= 1_000) return $"{(value / 1_000d).ToString("0.#", culture)}K";
        return value.ToString("N0", culture);
    }
}
