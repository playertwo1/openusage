using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WpfButton = System.Windows.Controls.Button;
using WpfUserControl = System.Windows.Controls.UserControl;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace OpenUsage.Windows;

public enum SettingsTab
{
    General,
    Display,
    Companion,
    Updates
}

public sealed partial class ShellView : WpfUserControl
{
    public DashboardView Dashboard { get; } = new();
    public DashboardView Accounts { get; } = new(manage: true);
    public HistoryView History { get; } = new();
    public Func<Account, bool, CancellationToken, Task<HistoryViewState>>? HistoryLoadRequested { get; set; }
    public event Action? ContentChanged;
    public event Action? AddRequested;
    public event Action? RefreshRequested;
    public event Action? DisplayChanged;
    public event Action? CompanionChanged;
    public Func<(string Code, DateTimeOffset ExpiresAt)>? CompanionPairRequested;
    public Action? CompanionRevokeRequested;
    public Action<string>? CompanionRevokeDeviceRequested;
    public Func<string, string, bool> ConfirmRequested { get; set; } = (message, title) =>
        System.Windows.MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    internal Action<string, string> ErrorRequested { get; set; } = (message, title) =>
        System.Windows.MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    internal Func<int, CancellationToken, Task<string?>> FindServeHttpsUrlAsync { get; set; } =
        TailscaleBridgeHelper.FindServeHttpsUrlAsync;
    internal Func<int, CancellationToken, Task<(bool Ok, string? Url, string? Error)>> EnsureServeHttpsUrlAsync { get; set; } =
        TailscaleBridgeHelper.EnsureServeHttpsUrlAsync;
    public event Action? BluetoothCompanionChanged;
    public Func<(string Code, DateTimeOffset ExpiresAt)>? BluetoothPairRequested;
    public Func<Task<BluetoothAvailability>>? BluetoothAvailabilityRequested;
    public event Action? HideRequested;
    public event Action? DragRequested;
    public event Action? ExitRequested;
    public event Action? OpenDataRequested;
    public event Action<bool>? LaunchAtLoginChanged;
    public event Action<bool>? ShortcutRecordingChanged;
    internal Func<System.Windows.Input.ModifierKeys> KeyboardModifiersReader { get; set; } = () => System.Windows.Input.Keyboard.Modifiers;

    private readonly AccountStore store;
    private bool launchAtLogin;
    private readonly ContentControl pageHost = new();
    private readonly TextBlock footerStatus = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly WpfButton hideButton;
    private readonly WpfButton refreshButton;
    private readonly WpfButton settingsButton;
    private readonly WpfButton addButton;
    private readonly Dictionary<string, WpfButton> navigation = [];
    private readonly Dictionary<UsageDisplay, WpfButton> usageButtons = [];
    private readonly Dictionary<bool, WpfButton> filterButtons = [];
    private readonly StackPanel quickControls = new() { Orientation = WpfOrientation.Horizontal };
    private Grid? overviewPage;
    private IReadOnlyDictionary<Guid, AccountStatus> statuses = new Dictionary<Guid, AccountStatus>();
    private TimeSpan? lastEffectiveInterval;
    private string currentPage = "Overview";
    private SettingsTab currentSettingsTab = SettingsTab.General;
    private ScrollViewer? settingsScroll;
    private string? appearance;
    private string? localizedChromeSignature;
    private bool pendingLayoutFit;
    private bool globalShortcutConflict;
    private Action? syncSettingsDisplayState;
    private Action? syncSettingsShortcutState;
    private Action? unloadSettingsPage;
    private readonly Dictionary<Guid, HistoryViewState> historyStates = [];
    private CancellationTokenSource? historyCts;
    private int historyRequestVersion;

    internal SettingsTab CurrentSettingsTab => currentSettingsTab;
    internal string CurrentPage => currentPage;

    public void SetGlobalShortcutConflict(bool conflict)
    {
        globalShortcutConflict = conflict;
        if (currentPage == "Settings") syncSettingsShortcutState?.Invoke();
    }

    public double MeasureContentHeight(double width)
    {
        var scale = store.State.Display.TextSize / 100d;
        width /= scale;
        double content;
        if (currentPage == "Settings" && pageHost.Content is FrameworkElement settingsHost)
        {
            settingsHost.Measure(new System.Windows.Size(width, double.PositiveInfinity));
            content = settingsHost.DesiredSize.Height;
        }
        else if (currentPage == "History")
        {
            content = History.MeasureContentHeight(width);
        }
        else content = (currentPage == "Accounts" ? Accounts : Dashboard).MeasureContentHeight(width) + (currentPage == "Overview" ? 46 : 0);
        double bannerHeight = 0;
        if (updateBanner is { Visibility: Visibility.Visible })
        {
            updateBanner.Measure(new System.Windows.Size(width, double.PositiveInfinity));
            bannerHeight = updateBanner.DesiredSize.Height;
        }
        return (content + bannerHeight + 100) * scale;
    }

    public ShellView(AccountStore store, bool launchAtLogin)
    {
        this.store = store;
        this.launchAtLogin = launchAtLogin;
        ApplyAppearance();
        SetResourceReference(BackgroundProperty, "Background");
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(16, 5, 12, 5), Background = System.Windows.Media.Brushes.Transparent };
        header.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == header) DragRequested?.Invoke(); };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var nav = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var page in new[] { "Overview", "Accounts", "History" })
        {
            var button = Button(page, "SegmentButton", () => Navigate(page));
            navigation.Add(page, button); nav.Children.Add(button);
        }
        header.Children.Add(nav);
        var actions = new StackPanel { Orientation = WpfOrientation.Horizontal };
        hideButton = Button("", "IconButton", () => HideRequested?.Invoke());
        hideButton.Content = PresentationTheme.AppIcon(20);
        actions.Children.Add(hideButton);
        refreshButton = IconButton("Refresh", "Refresh Usage", () => RefreshRequested?.Invoke());
        actions.Children.Add(refreshButton);
        settingsButton = IconButton("Settings", "Settings", () => Navigate("Settings"));
        navigation.Add("Settings", settingsButton); actions.Children.Add(settingsButton);
        Grid.SetColumn(actions, 1); header.Children.Add(actions); root.Children.Add(header);
        var banner = CreateUpdateBanner();
        Grid.SetRow(banner, 1); root.Children.Add(banner);
        Grid.SetRow(pageHost, 2); root.Children.Add(pageHost);

        var footer = new Grid { Margin = new Thickness(20, 9, 16, 14) };
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerStatus.FontSize = 11;
        footerStatus.Margin = new Thickness(0, 0, 10, 0);
        footerStatus.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        footer.Children.Add(footerStatus);
        addButton = Button("Add Account", "QuietButton", () => AddRequested?.Invoke());
        Grid.SetColumn(addButton, 1); footer.Children.Add(addButton);
        Grid.SetRow(footer, 3); root.Children.Add(footer);
        Dashboard.ShowAllRequested += () => EditDisplay(d => d.FavoritesOnly = false);
        Dashboard.ManageRequested += () => Navigate("Accounts");
        History.AccountSelected += account => _ = LoadHistoryForAccountAsync(account, force: false);
        History.RefreshRequested += account => _ = LoadHistoryForAccountAsync(account, force: true);
        Unloaded += (_, _) => CancelHistoryLoad();
        Content = root;
        ApplyLocalizedChrome();
        Navigate("Overview");
    }

    internal int RenderCount { get; private set; }
    internal int LocalizedChromeUpdateCount { get; private set; }
    internal int SettingsPageBuildCount { get; private set; }

    internal void InvalidateSignatures()
    {
        appearance = null;
        localizedChromeSignature = null;
        Dashboard.InvalidateSignature();
        Accounts.InvalidateSignature();
        History.InvalidateSignature();
    }

    public void Render(IReadOnlyDictionary<Guid, AccountStatus> statuses, bool refreshing, string statusText, TimeSpan? effectiveInterval = null)
    {
        RenderCount++;
        var layoutChanged = ApplyAppearance() || pendingLayoutFit;
        pendingLayoutFit = false;
        ApplyLocalizedChrome();
        this.statuses = statuses;
        lastEffectiveInterval = effectiveInterval;
        refreshButton.IsEnabled = !refreshing;
        footerStatus.Text = refreshing ? AppStrings.Get("Footer.Refreshing", store.State.Display) : statusText;
        var viewChanged = false;
        if (currentPage == "Overview") viewChanged = Dashboard.Render(store, statuses, lastEffectiveInterval);
        else if (currentPage == "Accounts") viewChanged = Accounts.Render(store, statuses, lastEffectiveInterval);
        else if (currentPage == "History")
        {
            var previousSelected = History.SelectedAccountId;
            var selected = History.SyncSelection(store);
            viewChanged = RenderHistoryView();
            if (selected is not null && selected.Id != previousSelected)
                _ = LoadHistoryForAccountAsync(selected, force: false);
        }
        UpdateQuickSelection();
        if (viewChanged || layoutChanged) ContentChanged?.Invoke();
    }

    public void Navigate(string page) => Navigate(page, settingsTab: null);

    public void Navigate(string page, SettingsTab? settingsTab)
    {
        if (!navigation.ContainsKey(page)) throw new ArgumentOutOfRangeException(nameof(page));
        var previousPage = currentPage;
        var wasOnSettings = currentPage == "Settings";
        var previousTab = currentSettingsTab;
        if (page == "Settings")
        {
            if (settingsTab is { } targetTab) currentSettingsTab = targetTab;
            else if (!wasOnSettings) currentSettingsTab = SettingsTab.General;
        }
        var preserveSettingsScroll = page == "Settings" && wasOnSettings && previousTab == currentSettingsTab;
        var switchedView = IsLoaded && (previousPage != page || (page == "Settings" && previousTab != currentSettingsTab));
        currentPage = page;
        foreach (var (name, button) in navigation)
        {
            button.Tag = name == page ? "selected" : null;
            AutomationProperties.SetItemStatus(button, name == page ? "Selected" : "");
        }
        if (previousPage == "History" && page != "History") CancelHistoryLoad();
        if (page == "Settings") SetSettingsPage(preserveScroll: preserveSettingsScroll);
        else if (page == "History")
        {
            unloadSettingsPage?.Invoke();
            settingsScroll = null;
            syncSettingsDisplayState = null;
            syncSettingsShortcutState = null;
            syncSettingsUpdateState = null;
            pageHost.Content = History;
            var selected = History.SyncSelection(store);
            RenderHistoryView();
            if (selected is not null) _ = LoadHistoryForAccountAsync(selected, force: false);
        }
        else if (page == "Accounts")
        {
            unloadSettingsPage?.Invoke();
            settingsScroll = null;
            syncSettingsDisplayState = null;
            syncSettingsShortcutState = null;
            syncSettingsUpdateState = null;
            pageHost.Content = Accounts;
            Accounts.Render(store, statuses, lastEffectiveInterval);
        }
        else
        {
            unloadSettingsPage?.Invoke();
            settingsScroll = null;
            syncSettingsDisplayState = null;
            syncSettingsShortcutState = null;
            syncSettingsUpdateState = null;
            if (overviewPage is null)
            {
                overviewPage = new Grid();
                overviewPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                overviewPage.RowDefinitions.Add(new RowDefinition());
                overviewPage.Children.Add(QuickControls());
                Grid.SetRow(Dashboard, 1); overviewPage.Children.Add(Dashboard);
            }
            pageHost.Content = overviewPage;
            Dashboard.Render(store, statuses, lastEffectiveInterval);
        }
        if (switchedView && SystemParameters.ClientAreaAnimation)
        {
            var fade = new DoubleAnimation(0.86, 1.0, TimeSpan.FromMilliseconds(120))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            pageHost.BeginAnimation(OpacityProperty, fade);
        }
        pendingLayoutFit = false;
        ContentChanged?.Invoke();
    }

    private FrameworkElement QuickControls()
    {
        var row = new Grid { Margin = new Thickness(20, 10, 20, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        quickControls.Children.Clear(); usageButtons.Clear(); filterButtons.Clear();
        foreach (var mode in new[] { UsageDisplay.Remaining, UsageDisplay.Used })
        {
            var button = Button(mode == UsageDisplay.Used ? "Used" : "Remaining", "SegmentButton", () => EditDisplay(display => display.Usage = mode));
            button.FontSize = 11;
            button.Padding = new Thickness(9, 5, 9, 5);
            usageButtons.Add(mode, button); quickControls.Children.Add(button);
        }
        row.Children.Add(quickControls);
        var filters = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var favorite in new[] { false, true })
        {
            var button = Button(favorite ? "Favorites" : "All", "SegmentButton", () => EditDisplay(display => display.FavoritesOnly = favorite));
            button.FontSize = 11;
            button.Padding = new Thickness(9, 5, 9, 5);
            filterButtons.Add(favorite, button); filters.Children.Add(button);
        }
        Grid.SetColumn(filters, 1); row.Children.Add(filters);
        UpdateQuickSelection();
        return row;
    }

    private void UpdateQuickSelection()
    {
        var display = store.State.Display;
        foreach (var (mode, button) in usageButtons)
        {
            var label = AppStrings.Get(mode == UsageDisplay.Used ? "Quick.Used" : "Quick.Remaining", display);
            button.Content = label;
            AutomationProperties.SetName(button, label);
            var selected = mode == display.Usage;
            button.Tag = selected ? "selected" : null;
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
        foreach (var (favorite, button) in filterButtons)
        {
            var label = AppStrings.Get(favorite ? "Quick.Favorites" : "Quick.All", display);
            button.Content = label;
            AutomationProperties.SetName(button, label);
            var selected = favorite == display.FavoritesOnly;
            button.Tag = selected ? "selected" : null;
            AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
    }

    public void RefreshPreferences()
    {
        if (ApplyAppearance()) pendingLayoutFit = true;
        ApplyLocalizedChrome();
        UpdateQuickSelection();
        if (currentPage == "Settings") SetSettingsPage(preserveScroll: true);
    }

    private void SetSettingsPage(bool preserveScroll)
    {
        SettingsPageBuildCount++;
        var offset = preserveScroll && settingsScroll is not null ? settingsScroll.VerticalOffset : 0;
        unloadSettingsPage?.Invoke();
        pageHost.Content = SettingsPage(offset);
    }

    private void ApplyLocalizedChrome()
    {
        var display = store.State.Display;
        var signature = $"{AppStrings.ResolveLanguage(display.Language)}:{PresentationTheme.SystemThemeVersion}";
        if (localizedChromeSignature == signature) return;
        localizedChromeSignature = signature;
        LocalizedChromeUpdateCount++;
        if (navigation.TryGetValue("Overview", out var overviewButton))
        {
            var label = AppStrings.Get("Nav.Overview", display);
            overviewButton.Content = label;
            AutomationProperties.SetName(overviewButton, label);
        }
        if (navigation.TryGetValue("Accounts", out var accountsButton))
        {
            var label = AppStrings.Get("Nav.Accounts", display);
            accountsButton.Content = label;
            AutomationProperties.SetName(accountsButton, label);
        }
        if (navigation.TryGetValue("History", out var historyButton))
        {
            var label = AppStrings.Get("Nav.History", display);
            historyButton.Content = label;
            AutomationProperties.SetName(historyButton, label);
        }
        var hideLabel = AppStrings.Get("Header.HideApp", display);
        AutomationProperties.SetName(hideButton, hideLabel);
        hideButton.ToolTip = hideLabel;
        var refreshLabel = AppStrings.Get("Header.RefreshUsage", display);
        AutomationProperties.SetName(refreshButton, refreshLabel);
        refreshButton.ToolTip = refreshLabel;
        var settingsLabel = AppStrings.Get("Header.Settings", display);
        AutomationProperties.SetName(settingsButton, settingsLabel);
        settingsButton.ToolTip = settingsLabel;
        var addLabel = AppStrings.Get("Footer.AddAccount", display);
        addButton.Content = IconLabel("Add", addLabel);
        AutomationProperties.SetName(addButton, addLabel);
        SyncUpdateBanner();
    }

    private void EditDisplay(Action<DisplayPreferences> update)
    {
        try
        {
            store.Edit(state => update(state.Display));
            if (ApplyAppearance()) pendingLayoutFit = true;
            ApplyLocalizedChrome();
            if (DisplayChanged is not null) DisplayChanged.Invoke();
            else
            {
                var changed = currentPage == "Overview"
                    ? Dashboard.Render(store, statuses, lastEffectiveInterval)
                    : currentPage == "Accounts"
                        ? Accounts.Render(store, statuses, lastEffectiveInterval)
                        : currentPage == "History" && RenderHistoryView();
                if (changed || pendingLayoutFit)
                {
                    pendingLayoutFit = false;
                    ContentChanged?.Invoke();
                }
            }
            if (currentPage == "Settings")
            {
                syncSettingsDisplayState?.Invoke();
                syncSettingsShortcutState?.Invoke();
            }
            UpdateQuickSelection();
        }
        catch (Exception error)
        {
            HandleSettingsError("SaveDisplay", error, currentPage);
        }
    }

    public void ForgetHistoryAccount(Guid accountId, bool reloadIfActive = false)
    {
        historyStates.Remove(accountId);
        if (currentPage != "History") return;
        var selected = History.SyncSelection(store);
        RenderHistoryView();
        ContentChanged?.Invoke();
        if (reloadIfActive && selected is not null && selected.Id == accountId)
            _ = LoadHistoryForAccountAsync(selected, force: true);
    }

    private bool RenderHistoryView()
    {
        var selected = History.SyncSelection(store);
        var state = selected is null
            ? new HistoryViewState(HistoryLoadState.Idle)
            : !ProviderHistoryService.SupportsHistory(selected.Kind)
                ? new HistoryViewState(HistoryLoadState.Unsupported)
                : historyStates.TryGetValue(selected.Id, out var existing)
                    ? existing
                    : new HistoryViewState(HistoryLoadState.Idle);
        return History.Render(store, state);
    }

    private void CancelHistoryLoad()
    {
        historyRequestVersion++;
        var previous = historyCts;
        historyCts = null;
        if (previous is null) return;
        try { previous.Cancel(); }
        catch (ObjectDisposedException) { }
        previous.Dispose();
    }

    private async Task LoadHistoryForAccountAsync(Account account, bool force)
    {
        if (!ProviderHistoryService.SupportsHistory(account.Kind))
        {
            CancelHistoryLoad();
            historyStates[account.Id] = new HistoryViewState(HistoryLoadState.Unsupported);
            if (currentPage == "History" && RenderHistoryView()) ContentChanged?.Invoke();
            return;
        }
        if (HistoryLoadRequested is null) return;

        CancelHistoryLoad();
        var version = historyRequestVersion;
        var cts = new CancellationTokenSource();
        historyCts = cts;
        var token = cts.Token;

        if (force || !historyStates.TryGetValue(account.Id, out var existing) || existing.State != HistoryLoadState.Loaded)
        {
            historyStates[account.Id] = new HistoryViewState(HistoryLoadState.Loading);
            if (currentPage == "History" && RenderHistoryView()) ContentChanged?.Invoke();
        }

        HistoryViewState result;
        try
        {
            result = await HistoryLoadRequested(account, force, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error)
        {
            AppLog.Error("History", error, account.Id);
            result = new HistoryViewState(HistoryLoadState.Error, Message: AppLog.Friendly(error, store.State.Display));
        }

        if (version != historyRequestVersion || token.IsCancellationRequested) return;
        historyStates[account.Id] = result;
        if (currentPage == "History" && History.SelectedAccountId == account.Id && RenderHistoryView())
            ContentChanged?.Invoke();
    }

    private void HandleSettingsError(string context, Exception error, string page)
    {
        AppLog.Error(context, error);
        ErrorRequested(AppLog.Friendly(error, store.State.Display), "OpenUsage");
        Navigate(page);
    }

    private bool ApplyAppearance()
    {
        var display = store.State.Display;
        var signature = $"{display.Theme}:{PresentationTheme.IsDark(display)}:{SystemParameters.HighContrast}:{display.TextSize}:{PresentationTheme.SystemThemeVersion}";
        if (appearance == signature) return false;
        PresentationTheme.Apply(this, display);
        var scale = display.TextSize / 100d;
        LayoutTransform = new ScaleTransform(scale, scale);
        appearance = signature;
        return true;
    }

    private WpfButton IconButton(string icon, string name, Action action)
    {
        var button = Button("", "IconButton", action);
        button.Content = PresentationTheme.Icon(icon, 17);
        AutomationProperties.SetName(button, name);
        button.ToolTip = name;
        return button;
    }
    private static WpfButton Button(string label, string style, Action action)
    {
        var button = new WpfButton { Content = label, VerticalAlignment = VerticalAlignment.Center };
        button.SetResourceReference(StyleProperty, style);
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => action();
        return button;
    }
    private static StackPanel IconLabel(string icon, string label)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal };
        var image = PresentationTheme.Icon(icon, 14); image.Margin = new Thickness(0, 0, 6, 0);
        panel.Children.Add(image); panel.Children.Add(Text(label, 12));
        return panel;
    }
    private static TextBlock Text(string text, double size = 13, FontWeight? weight = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };
        block.SetResourceReference(TextBlock.ForegroundProperty, "Foreground");
        return block;
    }
}
