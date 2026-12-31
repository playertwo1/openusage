using W = System.Windows;
using C = System.Windows.Controls;
using S = System.Windows.Shapes;
using A = System.Windows.Automation;

namespace OpenUsage.Windows;

// One account (or unified provider group) of the mini widget: its Session and Weekly windows plus health & freshness state.
public sealed record MiniRow(
    Account Account,
    string Short,
    Metric? Session,
    Metric? Weekly,
    WeeklyPace? Pace,
    DisplayPreferences? Display = null,
    string? Error = null,
    bool NeedsReauth = false,
    DateTimeOffset? FetchedAt = null,
    bool IsStale = false,
    UnifiedAccountGroup? Unified = null)
{
    public bool IsUnified => Unified is not null;
    public bool HasError => NeedsReauth || !string.IsNullOrWhiteSpace(Error) || (Unified is { ErrorCount: > 0 } or { NeedsReauthCount: > 0 });
    public int ErrorCount => Unified is not null ? Math.Max(Unified.ErrorCount, Unified.NeedsReauthCount) : (HasError ? 1 : 0);
    public int NeedsReauthCount => Unified?.NeedsReauthCount ?? (NeedsReauth ? 1 : 0);
    public int StaleCount => Unified?.StaleCount ?? (IsStale ? 1 : 0);
    public bool HasUsageMetrics => Session is not null || Weekly is not null;
    public bool HasAnyHealthIssue => NeedsReauth || HasError || IsStale;

    public string Alert
    {
        get
        {
            var prefs = Display ?? new DisplayPreferences();
            var session = MetricPresentation.Severity(Session?.Percent, prefs);
            var weekly = MetricPresentation.Severity(Weekly?.Percent, prefs, Pace);
            if (session == "Danger" || weekly == "Danger" || (!NeedsReauth && HasError)) return "Danger";
            if (session == "Warning" || weekly == "Warning" || NeedsReauth) return "Warning";
            return "";
        }
    }

    public static List<MiniRow> Build(AccountStore store, IReadOnlyDictionary<Guid, AccountStatus> statuses)
        => AmbientProjection.BuildRows(store, statuses, DateTimeOffset.UtcNow);

    public static List<MiniRow> Build(AccountStore store, IReadOnlyDictionary<Guid, AccountStatus> statuses, DateTimeOffset now)
        => AmbientProjection.BuildRows(store, statuses, now);

    public static string ProviderShortCode(ProviderKind kind) => kind switch
    {
        ProviderKind.Claude => "C",
        ProviderKind.Codex => "Cx",
        ProviderKind.Cursor => "Cu",
        ProviderKind.Copilot => "Cp",
        ProviderKind.Antigravity => "AG",
        ProviderKind.Grok => "Gk",
        ProviderKind.Ollama => "Ol",
        ProviderKind.OpenCode => "OC",
        ProviderKind.OpenRouter => "OR",
        ProviderKind.Amp => "Am",
        ProviderKind.Capy => "Cy",
        _ => "Z"
    };

    internal static string ShortName(ProviderKind kind, int ordinal, int providerCount)
    {
        var letters = ProviderShortCode(kind);
        return providerCount > 1 ? letters + ordinal : letters;
    }

    public static string ShortName(Account account, IReadOnlyList<Account> all)
    {
        var count = 0;
        var ordinal = 0;
        for (var i = 0; i < all.Count; i++)
        {
            var candidate = all[i];
            if (candidate.Kind != account.Kind) continue;
            count++;
            if (ordinal == 0 && candidate.Id == account.Id) ordinal = count;
        }
        return ShortName(account.Kind, ordinal, count);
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
    public static void Apply(W.FrameworkElement root, DisplayPreferences display)
    {
        var signature = $"{display.Theme}:{display.TextSize}:{W.SystemParameters.HighContrast}:{PresentationTheme.SystemThemeVersion}";
        if (AppliedSignatures.TryGetValue(root, out var previous) && previous == signature) return;
        PresentationTheme.Apply(root, display);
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
        PresentationTheme.Apply(this, new DisplayPreferences());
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
            var providers = new List<ProviderKind>();
            var providerHealth = new Dictionary<ProviderKind, (bool HasErrorOrReauth, bool IsStale, int Count, double? TightestFill)>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var kind = row.Account.Kind;
                var rowError = row.NeedsReauth || row.HasError;
                var rowCount = row.Unified?.Count ?? 1;
                var rowFill = TightestRowFill(row, display);
                if (providerHealth.TryGetValue(kind, out var existing))
                {
                    providerHealth[kind] = (
                        existing.HasErrorOrReauth || rowError,
                        existing.IsStale || row.IsStale,
                        existing.Count + rowCount,
                        CombineTightestFill(existing.TightestFill, rowFill, display));
                }
                else
                {
                    providers.Add(kind);
                    providerHealth[kind] = (rowError, row.IsStale, rowCount, rowFill);
                }
            }
            var icons = new C.StackPanel { Orientation = iconPillVertical ? C.Orientation.Vertical : C.Orientation.Horizontal };
            if (providers.Count == 0) icons.Children.Add(PresentationTheme.AppIcon(20));
            for (var i = 0; i < providers.Count; i++)
            {
                var kind = providers[i];
                var (hasErrorOrReauth, isStale, count, tightestFill) = providerHealth[kind];
                var margin = iconPillVertical
                    ? new W.Thickness(0, 0, 0, i + 1 < providers.Count ? 8 : 0)
                    : new W.Thickness(0, 0, i + 1 < providers.Count ? 8 : 0, 0);

                icons.Children.Add(BuildCalmDockedChip(kind, tightestFill, hasErrorOrReauth, isStale, count, margin));
            }
            var pillAlert = HighestAlert(rows, display);
            var iconPill = new C.Button
            {
                Tag = DockRadius(dockedEdges),
                BorderThickness = DockBorder(dockedEdges),
                Padding = iconPillVertical ? new W.Thickness(7, 12, 7, 12) : new W.Thickness(12, 7, 12, 7),
                Content = icons
            };
            iconPill.SetResourceReference(StyleProperty, "PillButton");
            iconPill.PreviewMouseLeftButtonDown += (_, e) => { if (PressStarted is not null) { PressStarted.Invoke(); e.Handled = true; } };
            iconPill.Click += (_, _) => CollapseRequested?.Invoke();
            iconPill.MouseEnter += (_, _) => HoverStarted?.Invoke();
            var iconPillName = providers.Count == 0 ? AppStrings.Get("Mini.ExpandA11y", display)
                : AppStrings.Format("Mini.ExpandWithProvidersA11y", display, string.Join(", ", providers.Select(kind => kind.Name())));
            iconPillName = AppendHealthSummary(iconPillName, rows, display);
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
        for (var i = 0; i < rows.Count; i++)
        {
            if (i > 0) panel.Children.Add(CellDivider(vertical));
            panel.Children.Add(Cell(rows[i], display, vertical));
        }
        if (rows.Count == 0) panel.Children.Add(MiniParts.Text(AppStrings.Get("Mini.NoUsageYet", display), 11, "Muted"));
        var pill = new C.Border
        {
            CornerRadius = new W.CornerRadius(16),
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

    internal static string CalmRingTone(ProviderKind kind) => kind switch
    {
        ProviderKind.Claude => "CalmRingClaude",
        ProviderKind.Codex => "CalmRingCodex",
        ProviderKind.Antigravity => "CalmRingAntigravity",
        ProviderKind.Grok => "CalmRingGrok",
        _ => "CalmRingNeutral"
    };

    private static double? TightestRowFill(MiniRow row, DisplayPreferences display)
    {
        var session = row.Session is null ? null : MetricPresentation.Fill(row.Session, display);
        var weekly = row.Weekly is null ? null : MetricPresentation.Fill(row.Weekly, display);
        return CombineTightestFill(session, weekly, display);
    }

    private static double? CombineTightestFill(double? first, double? second, DisplayPreferences display)
    {
        if (first is null) return second;
        if (second is null) return first;
        return display.Usage == UsageDisplay.Remaining ? Math.Min(first.Value, second.Value) : Math.Max(first.Value, second.Value);
    }

    private static W.UIElement BuildCalmDockedChip(
        ProviderKind kind,
        double? tightestFill,
        bool hasErrorOrReauth,
        bool isStale,
        int accountCount,
        W.Thickness margin)
    {
        const double chipSize = 32;
        const double radius = 13.5;
        const double stroke = 2.2;
        var chip = new C.Grid { Width = chipSize, Height = chipSize, Margin = margin };

        // Subtle circular track drawn with Path (no Ellipse) to preserve calm peripheral chrome.
        var track = DashboardView.Arc(chipSize, radius, stroke, 100, "MiniRingTrack");
        track.Tag = "CalmMicroRingTrack";
        chip.Children.Add(track);

        var ringTone = hasErrorOrReauth ? "CalmStatus" : CalmRingTone(kind);
        var fillValue = hasErrorOrReauth ? 100d : Math.Clamp(tightestFill ?? 0d, 6d, 100d);
        if (hasErrorOrReauth || tightestFill is not null)
        {
            var arc = DashboardView.Arc(chipSize, radius, stroke, fillValue, ringTone);
            arc.Tag = "CalmMicroRing";
            if (hasErrorOrReauth)
            {
                arc.StrokeDashArray = [2.4, 2.8];
                arc.Opacity = 0.78;
            }
            chip.Children.Add(arc);
        }

        var icon = PresentationTheme.ProviderIcon(kind, 15);
        icon.HorizontalAlignment = W.HorizontalAlignment.Center;
        icon.VerticalAlignment = W.VerticalAlignment.Center;
        if (hasErrorOrReauth) icon.Opacity = 0.65;
        else if (isStale) icon.Opacity = 0.78;
        chip.Children.Add(icon);

        if (accountCount > 1)
        {
            var pips = new C.StackPanel
            {
                Orientation = C.Orientation.Horizontal,
                HorizontalAlignment = W.HorizontalAlignment.Center,
                VerticalAlignment = W.VerticalAlignment.Bottom,
                Margin = new W.Thickness(0, 0, 0, 1)
            };
            var visiblePips = Math.Min(accountCount, 3);
            for (var p = 0; p < visiblePips; p++)
            {
                var pip = new C.Border
                {
                    Width = 3,
                    Height = 2,
                    CornerRadius = new W.CornerRadius(1),
                    Margin = new W.Thickness(p > 0 ? 1.5 : 0, 0, 0, 0)
                };
                pip.SetResourceReference(C.Border.BackgroundProperty, CalmRingTone(kind));
                pips.Children.Add(pip);
            }
            chip.Children.Add(pips);
        }

        if (hasErrorOrReauth)
        {
            var cue = new C.Border
            {
                Width = 5,
                Height = 5,
                CornerRadius = new W.CornerRadius(2.5),
                HorizontalAlignment = W.HorizontalAlignment.Right,
                VerticalAlignment = W.VerticalAlignment.Bottom,
                Margin = new W.Thickness(0, 0, 1, 1)
            };
            cue.SetResourceReference(C.Border.BackgroundProperty, "CalmStatus");
            chip.Children.Add(cue);
        }

        return chip;
    }

    private static W.UIElement CellDivider(bool vertical)
    {
        var line = new C.Border
        {
            Width = vertical ? double.NaN : 1,
            Height = vertical ? 1 : double.NaN,
            Margin = vertical ? new W.Thickness(0, 4, 0, 4) : new W.Thickness(5, 2, 5, 2)
        };
        line.SetResourceReference(C.Border.BackgroundProperty, "MiniDivider");
        return line;
    }

    internal static bool VerticalFor(DisplayPreferences display, MiniDockEdges dockedEdges)
    {
        if ((dockedEdges & (MiniDockEdges.Top | MiniDockEdges.Bottom)) != 0) return false;
        if ((dockedEdges & (MiniDockEdges.Left | MiniDockEdges.Right)) != 0) return true;
        return display.MiniVertical;
    }

    private static W.CornerRadius DockRadius(MiniDockEdges edges)
    {
        double topLeft = 16, topRight = 16, bottomRight = 16, bottomLeft = 16;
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

    private static string AppendHealthSummary(string name, IReadOnlyList<MiniRow> rows, DisplayPreferences display)
    {
        var cues = new List<string>(2);
        if (rows.Any(r => r.NeedsReauth)) cues.Add(AppStrings.Get("Mini.Health.SignInNeededA11y", display));
        else if (rows.Any(r => r.HasError)) cues.Add(AppStrings.Get("Mini.Health.ErrorA11y", display));
        if (rows.Any(r => r.IsStale)) cues.Add(AppStrings.Get("Dashboard.StaleBadge", display));
        return cues.Count == 0 ? name : $"{name}. {string.Join(". ", cues)}";
    }

    private static string CompactHealthLabel(MiniRow row, DisplayPreferences display)
    {
        if (row.NeedsReauth)
        {
            var singleApiKey = row.Unified is null
                ? row.Account.Kind.UsesApiKey(row.Account.Credential)
                : row.Unified.NeedsReauthCount == 1 && row.Unified.NeedsReauthAccounts[0].Kind.UsesApiKey(row.Unified.NeedsReauthAccounts[0].Credential);
            return AppStrings.Get(singleApiKey ? "Mini.Health.UpdateKey" : "Mini.Health.SignInNeeded", display);
        }
        if (row.HasError)
        {
            return row.IsUnified
                ? AppStrings.Format("Dashboard.UnifiedErrors", display, row.ErrorCount)
                : AppStrings.Get("Mini.Health.Error", display);
        }
        return AppStrings.Get("Dashboard.StaleBadge", display);
    }

    private static W.UIElement Cell(MiniRow row, DisplayPreferences display, bool vertical)
    {
        var cell = new C.Grid { MinWidth = 140, Margin = new W.Thickness(0) };
        var stack = new C.StackPanel();
        C.Grid.SetIsSharedSizeScope(stack, true);
        var ordinal = row.IsUnified ? "" : new string(row.Short.Where(char.IsDigit).ToArray());
        var titleText = row.IsUnified
            ? AppStrings.Format("Mini.Flyout.UnifiedRowName", display, row.Account.Kind.Name(), row.Unified!.Count)
            : row.Account.Kind.Name() + (ordinal.Length == 0 ? "" : " " + ordinal);

        var headingRow = new C.Grid();
        headingRow.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        headingRow.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });

        var heading = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        var icon = PresentationTheme.ProviderIcon(row.Account.Kind, 14);
        icon.Margin = new W.Thickness(0, 0, 5, 0);
        if (row.IsStale && !row.HasError) icon.Opacity = 0.7;
        heading.Children.Add(icon);
        heading.Children.Add(MiniParts.Text(titleText, 10, "Foreground", true));
        headingRow.Children.Add(heading);

        if (row.HasUsageMetrics && row.HasAnyHealthIssue)
        {
            var tagText = CompactHealthLabel(row, display);
            var tagBrush = row.HasError ? (row.NeedsReauth ? "Warning" : "Danger") : "Warning";
            var tag = MiniParts.Text(tagText, 9, tagBrush, true);
            tag.Margin = new W.Thickness(4, 0, 0, 0);
            tag.HorizontalAlignment = W.HorizontalAlignment.Right;
            C.Grid.SetColumn(tag, 1);
            headingRow.Children.Add(tag);
        }
        else if (row.Session?.ResetsAt is DateTimeOffset sessionReset)
        {
            var resetTag = MiniParts.Text(DashboardView.FormatReset(sessionReset, display), 9, "Muted");
            resetTag.Margin = new W.Thickness(4, 0, 0, 0);
            resetTag.HorizontalAlignment = W.HorizontalAlignment.Right;
            C.Grid.SetColumn(resetTag, 1);
            headingRow.Children.Add(resetTag);
        }

        stack.Children.Add(headingRow);

        string cellName;
        if (row.HasError && !row.HasUsageMetrics)
        {
            var tone = row.NeedsReauth ? "Warning" : "Danger";
            var statusLabel = row.IsUnified
                ? CompactHealthLabel(row, display)
                : MiniParts.ErrorStatusText(row, display);
            var statusLine = MiniParts.Text(statusLabel, 10, tone, true);
            statusLine.Margin = new W.Thickness(0, 3, 0, 0);
            var hintLine = MiniParts.Text(AppStrings.Get("Mini.Health.HoverToFix", display), 9, "Muted");
            hintLine.Margin = new W.Thickness(0, 1, 0, 0);
            stack.Children.Add(statusLine);
            stack.Children.Add(hintLine);
            cellName = $"{titleText}: {statusLabel}";
            if (row.IsStale) cellName = $"{cellName}. {AppStrings.Get("Dashboard.StaleBadge", display)}";
        }
        else
        {
            var dimmed = row.IsStale || row.HasError;
            stack.Children.Add(Window(row.Session, display, AppStrings.Get("Metric.Window.5hShort", display), "S5h", MetricPresentation.Severity(row.Session?.Percent, display), dimmed));
            stack.Children.Add(Window(row.Weekly, display, AppStrings.Get("Metric.Window.WeekShort", display), "Swk", MetricPresentation.Severity(row.Weekly?.Percent, display, row.Pace), dimmed, row.Pace));
            var metricsPart = string.Join(", ", new[] { row.Session, row.Weekly }.OfType<Metric>().Select(m => $"{m.Label} {MetricPresentation.Value(m, display)}"));
            cellName = string.IsNullOrEmpty(metricsPart)
                ? titleText
                : $"{titleText}: {metricsPart}";
            cellName = AppendHealthSummary(cellName, [row], display);
        }

        cell.Children.Add(stack);
        if (AlertLabel(RowAlert(row, display), display) is string cellAlert) cellName = $"{cellName}. {cellAlert}";
        A.AutomationProperties.SetName(cell, cellName);
        if (row.HasAnyHealthIssue) cell.ToolTip = cellName;
        return cell;
    }

    private static W.UIElement Window(Metric? metric, DisplayPreferences display, string caption, string tone, string severity, bool dimmed = false, WeeklyPace? pace = null)
    {
        var row = new C.Grid { Margin = new W.Thickness(0, 3, 0, 0), Opacity = dimmed ? 0.58 : 1 };
        row.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto, SharedSizeGroup = "MiniCaption" });
        row.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star), MinWidth = 48 });
        row.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto, SharedSizeGroup = "MiniValue" });
        var fill = metric is null ? null : MetricPresentation.Fill(metric, display);
        var captionText = MiniParts.Text(caption, 9, "Muted");
        captionText.TextTrimming = W.TextTrimming.None;
        captionText.Margin = new W.Thickness(0, 0, 6, 0);
        row.Children.Add(captionText);
        var bar = Bar(fill, tone, pace, display); C.Grid.SetColumn(bar, 1); row.Children.Add(bar);
        var alerted = fill is not null && severity is "Danger" or "Warning";
        var value = MiniParts.Text(fill is double percent ? $"{percent:0.#}%" : "—", 10, alerted ? severity : "Foreground", alerted);
        value.TextTrimming = W.TextTrimming.None;
        value.Margin = new W.Thickness(6, 0, 0, 0);
        value.HorizontalAlignment = W.HorizontalAlignment.Right; C.Grid.SetColumn(value, 2); row.Children.Add(value); return row;
    }

    private static W.UIElement Bar(double? fill, string tone, WeeklyPace? pace, DisplayPreferences display)
        => DashboardView.BuildProgressBar(fill, tone, 5, pace, display, new W.Thickness(0, 2, 0, 0));
}

// Hover flyout: one row per account with both windows, reset times, per-row freshness, inline recovery, and the pace verdict.
public sealed class MiniFlyoutView : C.UserControl
{
    public event Action? OpenRequested;
    public event Action? RefreshRequested;
    public event Action? ContentChanged;
    public event Action<Account>? SignInAgainRequested;
    public event Action<IReadOnlySet<Guid>>? RefreshAccountsRequested;
    public event Action? ManageRequested;
    public event Action? CloseRequested;
    private Guid? expanded;
    private bool refreshing;

    public MiniFlyoutView()
    {
        PresentationTheme.Apply(this, new DisplayPreferences());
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

    public void Render(AccountStore store, IReadOnlyList<MiniRow> rows, DateTimeOffset? updated, string status, bool refreshing = false)
    {
        var display = store.State.Display;
        this.refreshing = refreshing;
        MiniParts.Apply(this, display);
        var panel = new C.StackPanel { Width = 400, Margin = new W.Thickness(0, 8, 0, 8) };
        var head = new C.Grid { Margin = new W.Thickness(14, 4, 14, 8) };
        head.Children.Add(MiniParts.Text("OpenUsage", 12, "Foreground", true));
        var legend = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Right };
        var (weekText, weekBrush, weekBold) = BuildHeaderFreshness(rows, updated, display);
        legend.Children.Add(Dot("S5h")); legend.Children.Add(MiniParts.Text(AppStrings.Get("Metric.Window.5hShort", display), 10, "Muted"));
        legend.Children.Add(Dot("Swk")); legend.Children.Add(MiniParts.Text(weekText, 10, weekBrush, weekBold));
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
                Render(store, rows, updated, status, this.refreshing); ContentChanged?.Invoke();
            }));
        }
        var foot = new C.Grid { Margin = new W.Thickness(14, 9, 14, 3) };
        foot.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        foot.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        var footerStatus = refreshing ? AppStrings.Get("Footer.Refreshing", display) : status;
        foot.Children.Add(MiniParts.Text(footerStatus, 10, "Muted"));
        var refreshIcon = PresentationTheme.Icon("Refresh", 12);
        if (refreshing) refreshIcon.Opacity = 0.45;
        var refreshBtn = new C.Button
        {
            Content = refreshIcon,
            Width = 24,
            Height = 24,
            MinHeight = 0,
            Padding = new W.Thickness(0),
            Margin = new W.Thickness(0, 0, 6, 0),
            VerticalAlignment = W.VerticalAlignment.Center,
            IsEnabled = !refreshing,
        };
        refreshBtn.SetResourceReference(StyleProperty, "IconButton");
        A.AutomationProperties.SetName(refreshBtn, AppStrings.Get("Mini.Menu.RefreshNow", display));
        refreshBtn.ToolTip = AppStrings.Get(refreshing ? "Footer.Refreshing" : "Mini.Menu.RefreshNow", display);
        C.ToolTipService.SetShowOnDisabled(refreshBtn, true);
        refreshBtn.Click += (_, _) => { if (!this.refreshing) RefreshRequested?.Invoke(); };
        C.Grid.SetColumn(refreshBtn, 1);
        foot.Children.Add(refreshBtn);
        var open = new C.Button
        {
            Content = MiniParts.Text(AppStrings.Get("Mini.Flyout.OpenApp", display), 10.5, "Accent", true),
            Padding = new W.Thickness(6, 2, 6, 2),
            MinHeight = 0,
            HorizontalAlignment = W.HorizontalAlignment.Right,
            VerticalAlignment = W.VerticalAlignment.Center,
        };
        open.SetResourceReference(StyleProperty, "QuietButton");
        open.SetResourceReference(C.Control.ForegroundProperty, "Accent");
        A.AutomationProperties.SetName(open, AppStrings.Get("Mini.Menu.OpenApp", display));
        open.Click += (_, _) => OpenRequested?.Invoke();
        C.Grid.SetColumn(open, 2);
        foot.Children.Add(open);
        panel.Children.Add(Rule()); panel.Children.Add(foot);
        var surface = new C.Border { CornerRadius = new W.CornerRadius(14), BorderThickness = new W.Thickness(1), Child = panel };
        surface.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        surface.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        Content = new C.ScrollViewer { Content = surface, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = C.ScrollBarVisibility.Disabled };
        A.AutomationProperties.SetName(surface, AppStrings.Get("Mini.Flyout.A11y", display));
    }

    internal static (string Text, string Brush, bool Bold) BuildHeaderFreshness(IReadOnlyList<MiniRow> rows, DateTimeOffset? fallbackUpdated, DisplayPreferences display)
    {
        var culture = AppStrings.CultureFor(display);
        var staleCount = rows.Count(r => r.IsStale);
        if (staleCount > 0)
            return ($"{AppStrings.Get("Metric.Window.Week", display)} · {AppStrings.Format("Mini.Flyout.StaleSummary", display, staleCount)}", "Warning", true);

        DateTimeOffset? oldest = null;
        DateTimeOffset? newest = null;
        foreach (var row in rows)
        {
            if (row.FetchedAt is not DateTimeOffset at) continue;
            if (oldest is null || at < oldest) oldest = at;
            if (newest is null || at > newest) newest = at;
        }

        if (oldest is DateTimeOffset min && newest is DateTimeOffset max)
        {
            var minText = min.ToLocalTime().ToString("HH:mm", culture);
            var maxText = max.ToLocalTime().ToString("HH:mm", culture);
            return minText == maxText
                ? (AppStrings.Format("Mini.Flyout.WeekUpdated", display, maxText), "Muted", false)
                : (AppStrings.Format("Mini.Flyout.WeekUpdatedRange", display, minText, maxText), "Muted", false);
        }

        if (fallbackUpdated is DateTimeOffset atFallback)
            return (AppStrings.Format("Mini.Flyout.WeekUpdated", display, atFallback.ToLocalTime().ToString("HH:mm", culture)), "Muted", false);

        return (AppStrings.Get("Metric.Window.Week", display), "Muted", false);
    }

    private static W.UIElement Dot(string tone)
    {
        var dot = new S.Ellipse { Width = 7, Height = 7, StrokeThickness = 2, Margin = new W.Thickness(8, 0, 4, 0) }; dot.SetResourceReference(S.Shape.StrokeProperty, tone); return dot;
    }
    private static W.UIElement Rule() { var line = new C.Border { Height = 1, Margin = new W.Thickness(0, 4, 0, 0) }; line.SetResourceReference(C.Border.BackgroundProperty, "MiniDivider"); return line; }

    private W.UIElement Row(AccountStore store, MiniRow row, DisplayPreferences display, Action toggle)
    {
        var accountName = row.IsUnified
            ? AppStrings.Format("Mini.Flyout.UnifiedRowName", display, row.Account.Kind.Name(), row.Unified!.Count)
            : MetricPresentation.AccountName(row.Account, store.State.Accounts, display.HideAccountNames, display);
        var host = new C.StackPanel(); host.Children.Add(Rule());
        if (!row.HasUsageMetrics && row.HasError)
        {
            var (messageText, actionLabel, a11yName, primary, onAction) = BuildRecoveryAction(row, accountName, display);
            var errorGrid = new C.Grid { Margin = new W.Thickness(14, 8, 14, 8) };
            errorGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(26) });
            errorGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
            errorGrid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
            var icon = PresentationTheme.ProviderIcon(row.Account.Kind, 18);
            icon.VerticalAlignment = W.VerticalAlignment.Center;
            errorGrid.Children.Add(icon);
            var textStack = new C.StackPanel { Margin = new W.Thickness(8, 0, 8, 0), VerticalAlignment = W.VerticalAlignment.Center };
            textStack.Children.Add(MiniParts.Text(accountName, 12, "Foreground", true));
            var tone = row.NeedsReauth ? "Warning" : "Danger";
            var statusBlock = MiniParts.Text(messageText, 10, tone);
            statusBlock.TextTrimming = W.TextTrimming.None;
            statusBlock.TextWrapping = W.TextWrapping.Wrap;
            statusBlock.Margin = new W.Thickness(0, 2, 0, 0);
            textStack.Children.Add(statusBlock);
            Put(errorGrid, textStack, 1);
            Put(errorGrid, RecoveryButton(actionLabel, a11yName, primary, onAction), 2);
            host.Children.Add(errorGrid);
            if (row.IsStale && row.FetchedAt is DateTimeOffset errorStaleFetched)
                host.Children.Add(StaleRowStrip(errorStaleFetched, display));
            A.AutomationProperties.SetName(host, $"{row.Account.Kind.Name()} {row.Short}");
            return host;
        }
        var grid = new C.Grid { Height = 42, Margin = new W.Thickness(14, 0, 14, 0) };
        foreach (var width in new[] { 28d, 0, 84, 84, 84 }) grid.ColumnDefinitions.Add(new() { Width = width == 0 ? new W.GridLength(1, W.GridUnitType.Star) : new W.GridLength(width) });
        var ring = new C.Grid { Width = 28, Height = 28, Opacity = row.IsStale ? 0.65 : 1 };
        var first = row.Session ?? row.Weekly; var single = row.Session is null || row.Weekly is null;
        ring.Children.Add(DashboardView.Track(11.5, 2.6));
        if (first is not null && MetricPresentation.Fill(first, display) is double outer && outer > 0) ring.Children.Add(DashboardView.Arc(28, 11.5, 2.6, outer, MetricPresentation.BaseTone(first.Label)));
        if (!single) { ring.Children.Add(DashboardView.Track(7, 2.6)); if (MetricPresentation.Fill(row.Weekly!, display) is double inner && inner > 0) ring.Children.Add(DashboardView.Arc(28, 7, 2.6, inner, "Swk")); }
        grid.Children.Add(ring);

        var name = MiniParts.Text(accountName, 12, "Foreground", true); name.Margin = new W.Thickness(10, 0, 4, 0); Put(grid, name, 1);

        var sessionCell = Value(row.Session, display, MetricPresentation.Severity(row.Session?.Percent, display));
        var weeklyCell = Value(row.Weekly, display, MetricPresentation.Severity(row.Weekly?.Percent, display, row.Pace));
        if (row.IsStale)
        {
            sessionCell.Opacity = 0.68;
            weeklyCell.Opacity = 0.68;
        }
        Put(grid, sessionCell, 2);
        Put(grid, weeklyCell, 3);

        var verdictText = row.Pace is not null
            ? row.Pace.FormatVerdict(display)
            : row.Session is not null ? AppStrings.Get("Metric.Window.5hLabel", display) : "";
        var verdictBrush = row.Pace is not null
            ? (row.Pace.RunsOut ? "Warning" : "Success")
            : "Muted";
        var verdictLabel = MiniParts.Text(verdictText, 10.5, verdictBrush, row.Pace is not null);
        var verdictPill = new C.Border
        {
            CornerRadius = new W.CornerRadius(8),
            Padding = new W.Thickness(7, 2, 7, 2),
            HorizontalAlignment = W.HorizontalAlignment.Right,
            VerticalAlignment = W.VerticalAlignment.Center,
            Child = verdictLabel
        };
        if (row.Pace is not null)
        {
            verdictPill.SetResourceReference(C.Border.BackgroundProperty, "Raised");
            verdictPill.BorderThickness = new W.Thickness(1);
            verdictPill.SetResourceReference(C.Border.BorderBrushProperty, "MiniDivider");
        }
        Put(grid, verdictPill, 4);

        if (row.IsUnified)
        {
            host.Children.Add(grid);
        }
        else
        {
            var button = new C.Button { Content = grid, Padding = new W.Thickness(0), MinHeight = 42, HorizontalContentAlignment = W.HorizontalAlignment.Stretch };
            button.SetResourceReference(StyleProperty, "QuietButton");
            A.AutomationProperties.SetName(button, AppStrings.Format("Mini.Flyout.WeeklyChartA11y", display, accountName));
            A.AutomationProperties.SetItemStatus(button, AppStrings.Get(expanded == row.Account.Id ? "Mini.Flyout.Expanded" : "Mini.Flyout.Collapsed", display));
            button.Click += (_, _) => toggle(); host.Children.Add(button);
        }

        if (row.IsStale && row.FetchedAt is DateTimeOffset staleFetched)
        {
            host.Children.Add(StaleRowStrip(staleFetched, display));
        }

        if (row.HasError)
        {
            host.Children.Add(RecoveryBanner(row, accountName, display));
        }

        if (!row.IsUnified && expanded == row.Account.Id)
        {
            var details = new C.StackPanel();
            var header = new C.StackPanel { Orientation = C.Orientation.Horizontal };
            header.Children.Add(MiniParts.Text(AppStrings.Get("Dashboard.WeeklyPace", display), 12, "Foreground", true));
            if (row.Pace is WeeklyPace activePace && DashboardView.WorkScheduleBadge(activePace, display) is C.Border scheduleBadge)
                header.Children.Add(scheduleBadge);
            details.Children.Add(header);
            if (row.Pace is WeeklyPace pace)
            {
                details.Children.Add(new C.Viewbox { Child = DashboardView.Chart(pace, display), Margin = new W.Thickness(0, 10, 0, 8) });
                var caption = pace.IsPendingWorkdayRate
                    ? AppStrings.Format("Dashboard.WeeklyPacePending", display, $"{pace.Used:0}")
                    : AppStrings.Format("Mini.Flyout.Projected", display, $"{pace.Used:0}", $"{pace.Projection:0}");
                details.Children.Add(MiniParts.Text(caption, 11, "Muted"));
            }
            else details.Children.Add(MiniParts.Text(AppStrings.Get("Mini.Flyout.NoWeeklyReset", display), 11, "Muted"));
            var chartCard = new C.Border
            {
                CornerRadius = new W.CornerRadius(10),
                BorderThickness = new W.Thickness(1),
                Padding = new W.Thickness(12, 10, 12, 10),
                Margin = new W.Thickness(14, 4, 14, 10),
                Child = details
            };
            chartCard.SetResourceReference(C.Border.BackgroundProperty, "Raised");
            chartCard.SetResourceReference(C.Border.BorderBrushProperty, "MiniDivider");
            host.Children.Add(chartCard);
        }
        A.AutomationProperties.SetName(host, $"{row.Account.Kind.Name()} {row.Short}");
        return host;
    }

    private static W.UIElement StaleRowStrip(DateTimeOffset fetchedAt, DisplayPreferences display)
    {
        var stamp = fetchedAt.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display));
        var detail = AppStrings.Format("Dashboard.StaleAt", display, stamp);
        var strip = new C.StackPanel
        {
            Orientation = C.Orientation.Horizontal,
            Margin = new W.Thickness(44, 0, 14, 6)
        };
        var badge = new C.Border
        {
            CornerRadius = new W.CornerRadius(4),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(6, 1, 6, 1),
            VerticalAlignment = W.VerticalAlignment.Center,
            ToolTip = detail,
            Child = MiniParts.Text(AppStrings.Get("Dashboard.StaleBadge", display), 9, "Warning", true)
        };
        badge.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        badge.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        A.AutomationProperties.SetName(badge, detail);
        strip.Children.Add(badge);

        var updatedLabel = MiniParts.Text(AppStrings.Format("Mini.Flyout.UpdatedAt", display, stamp), 10, "Muted");
        updatedLabel.Margin = new W.Thickness(6, 0, 0, 0);
        strip.Children.Add(updatedLabel);
        return strip;
    }

    private (string Message, string ActionLabel, string A11yName, bool Primary, Action OnAction) BuildRecoveryAction(
        MiniRow row,
        string displayName,
        DisplayPreferences display)
    {
        if (row.Unified is UnifiedAccountGroup group)
        {
            var messageText = row.Error ?? AmbientProjection.BuildUnifiedErrorSummary(group, display) ?? AppStrings.Get("Mini.Health.Error", display);
            if (group.NeedsReauthCount == 1)
            {
                var target = group.NeedsReauthAccounts[0];
                var actionLabel = AmbientProjection.ReauthActionLabel(target, display);
                var a11yName = AppStrings.Format("Dashboard.ReauthActionA11y", display, actionLabel, displayName);
                return (messageText, actionLabel, a11yName, true, () =>
                {
                    if (SignInAgainRequested is not null) SignInAgainRequested.Invoke(target);
                    else OpenRequested?.Invoke();
                }
                );
            }
            if (group.NeedsReauthCount > 1)
            {
                var actionLabel = AppStrings.Get("Dashboard.UnifiedOpenAccounts", display);
                var a11yName = AppStrings.Format("Dashboard.UnifiedOpenAccountsA11y", display, group.Kind.Name());
                return (messageText, actionLabel, a11yName, true, () =>
                {
                    if (ManageRequested is not null) ManageRequested.Invoke();
                    else OpenRequested?.Invoke();
                }
                );
            }
            var ids = group.ErroredAccounts.Select(a => a.Id).ToHashSet();
            return (
                messageText,
                AppStrings.Get("Dashboard.RetryAction", display),
                AppStrings.Format("Dashboard.UnifiedRetryA11y", display, group.Kind.Name()),
                false,
                () =>
                {
                    if (RefreshAccountsRequested is not null) RefreshAccountsRequested.Invoke(ids);
                    else RefreshRequested?.Invoke();
                }
            );
        }

        var singleMessage = !string.IsNullOrWhiteSpace(row.Error)
            ? row.Error
            : AppStrings.Get(row.Account.Kind.UsesApiKey(row.Account.Credential) ? "Error.ReauthApiKey" : "Error.ReauthOAuth", display);
        if (row.NeedsReauth)
        {
            var actionLabel = AmbientProjection.ReauthActionLabel(row.Account, display);
            var a11yName = AppStrings.Format("Dashboard.ReauthActionA11y", display, actionLabel, displayName);
            return (singleMessage, actionLabel, a11yName, true, () =>
            {
                if (SignInAgainRequested is not null) SignInAgainRequested.Invoke(row.Account);
                else OpenRequested?.Invoke();
            }
            );
        }

        return (
            singleMessage,
            AppStrings.Get("Dashboard.RetryAction", display),
            AppStrings.Format("Dashboard.RetryActionA11y", display, displayName),
            false,
            () =>
            {
                if (RefreshAccountsRequested is not null) RefreshAccountsRequested.Invoke(new HashSet<Guid> { row.Account.Id });
                else RefreshRequested?.Invoke();
            }
        );
    }

    private static C.Button RecoveryButton(string actionLabel, string a11yName, bool primary, Action onAction)
    {
        var action = new C.Button
        {
            Content = actionLabel,
            FontSize = 10,
            Padding = new W.Thickness(8, 3, 8, 3),
            MinHeight = 22,
            VerticalAlignment = W.VerticalAlignment.Center
        };
        action.SetResourceReference(StyleProperty, primary ? "PrimaryButton" : "QuietButton");
        A.AutomationProperties.SetName(action, a11yName);
        action.Click += (_, _) => onAction();
        return action;
    }

    private W.UIElement RecoveryBanner(MiniRow row, string displayName, DisplayPreferences display)
    {
        var (messageText, actionLabel, a11yName, primary, onAction) = BuildRecoveryAction(row, displayName, display);

        var grid = new C.Grid();
        grid.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });

        var message = MiniParts.Text(messageText, 10, row.NeedsReauth ? "Warning" : "Danger");
        message.TextTrimming = W.TextTrimming.None;
        message.TextWrapping = W.TextWrapping.Wrap;
        message.Margin = new W.Thickness(0, 0, 8, 0);
        grid.Children.Add(message);

        Put(grid, RecoveryButton(actionLabel, a11yName, primary, onAction), 1);

        var banner = new C.Border
        {
            CornerRadius = new W.CornerRadius(6),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(8, 6, 8, 6),
            Margin = new W.Thickness(14, 2, 14, 8),
            Child = grid
        };
        banner.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        banner.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        return banner;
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
