using System.Collections.Concurrent;
using System.Text;

namespace OpenUsage.Windows;

public sealed class MainForm : Form
{
    private readonly AccountStore store;
    private readonly Api api;
    private readonly UsageService usage;
    private readonly ProviderLogin login;
    private readonly ResetClaimService resetClaims;
    private readonly ConcurrentDictionary<Guid, AccountStatus> statuses = [];
    private readonly UsageAlertTracker alertTracker = new();
    private readonly CompanionBridgeServer companionBridge;
    private readonly BluetoothCompanionServer bluetoothCompanion;
    private readonly LanCompanionServer lanCompanion;
    private readonly CliRefreshPipeServer cliRefreshPipe;
    private readonly LimitsCacheWriter limitsCache = new();
    private readonly AccountRefreshCoordinator refreshCoordinator;
    private readonly CoalescedRenderScheduler renderScheduler;
    private static readonly TimeSpan DefaultInstallerExitTimeout = TimeSpan.FromSeconds(30);
    private readonly WindowsUpdateService updateService;
    private readonly bool ownsUpdateService;
    private readonly bool isInstalledCopy;
    private readonly TimeSpan installerExitTimeout;
    private readonly ShellView shell;
    private DashboardView dashboard => shell.Dashboard;
    private DashboardView accounts => shell.Accounts;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5 * 60 * 1000 };
    private readonly System.Windows.Forms.Timer secondaryTimer = new() { Interval = 150 * 1000 };
    private readonly System.Windows.Forms.Timer updateTimer = new() { Interval = 6 * 60 * 60 * 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<DateTimeOffset> clock;
    private readonly AdaptiveRefreshTracker adaptiveRefresh;
    private RefreshInterval activeRefreshInterval;
    private TimeSpan? activeEffectiveRefreshInterval;
    private (Guid Id, bool Enabled)[] lastCacheAccountState = [];
    private string statusText;
    private bool refreshing;
    private Task? activeRefreshTask;
    private bool checkingUpdates;
    private bool installingUpdate;
    private UpdateUiState updateUiState;
    private bool reauthenticating;
    private bool pendingTimerRestart;
    private const int GlobalShortcutHotKeyId = 1;
    private bool exiting;
    private (uint Modifiers, uint Key)? registeredHotkey;
    private bool hotkeyPaused;
    private bool hotkeyRegistered => registeredHotkey is not null;
    private MiniWidgetForm? mini;
    private readonly bool background;
    private bool pendingRender;
    private bool needsFit = true;
    private string? trayMenuSignature;
    private Icon? dynamicTrayIcon;
    private string? trayIconSignature;
    internal bool HasPendingRender => pendingRender;
    internal bool PrimaryTimerEnabled => timer.Enabled;
    internal bool SecondaryTimerEnabled => secondaryTimer.Enabled;
    internal int PrimaryTimerInterval => timer.Interval;
    internal int SecondaryTimerInterval => secondaryTimer.Interval;
    internal bool PendingTimerRestart => pendingTimerRestart;
    internal bool IsReauthenticating => reauthenticating;
    internal ContextMenuStrip TrayMenu => trayMenu;
    internal string TrayTooltipText => tray.Text;
    internal int TrayMenuRebuildCount { get; private set; }
    internal int TrayIconUpdateCount { get; private set; }
    internal Icon? CurrentTrayIcon => tray.Icon;
    internal MiniWidgetForm? MiniWidget => mini;
    internal ConcurrentDictionary<Guid, AccountStatus> Statuses => statuses;
    internal UpdateUiState UpdateUiState => updateUiState;
    internal ShellView Shell => shell;
    internal bool IsGlobalShortcutRegistered => hotkeyRegistered;
    internal bool IsGlobalShortcutConflict => store.State.Display.GlobalShortcutEnabled && !hotkeyPaused && !hotkeyRegistered;
    internal string CurrentStatusText => statusText;

    public MainForm(
        AccountStore store,
        Api api,
        bool background = false,
        WindowsUpdateService? updateService = null,
        bool? isInstalledCopy = null,
        TimeSpan? installerExitTimeout = null,
        Func<DateTimeOffset>? clock = null,
        Func<AdaptiveRefreshPolicy.PowerState>? powerStateProvider = null)
    {
        this.store = store; this.api = api; this.background = background;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        adaptiveRefresh = new AdaptiveRefreshTracker(this.clock, powerStateProvider, initialInteractionAt: background ? null : this.clock());
        this.updateService = updateService ?? new WindowsUpdateService();
        ownsUpdateService = updateService is null;
        this.isInstalledCopy = isInstalledCopy ?? WindowsIntegration.IsInstalledViaInnoSetup();
        this.installerExitTimeout = installerExitTimeout ?? DefaultInstallerExitTimeout;
        updateUiState = new UpdateUiState(UpdateUiStatus.Idle, this.updateService.CurrentVersion, this.isInstalledCopy);
        activeRefreshInterval = store.State.Display.RefreshInterval;
        activeEffectiveRefreshInterval = CurrentEffectiveRefreshInterval();
        lastCacheAccountState = CaptureCacheAccountState();
        statusText = AppStrings.RefreshStatusText(store.State.Display, activeEffectiveRefreshInterval);
        usage = new UsageService(api, clock: this.clock); login = new ProviderLogin(api);
        renderScheduler = new CoalescedRenderScheduler(Render);
        refreshCoordinator = new AccountRefreshCoordinator(store, usage, login, statuses, lifetime.Token, Notify, renderScheduler.RequestRender, clock: this.clock, onCacheWrite: WriteLimitsCache, effectiveRefreshInterval: CurrentEffectiveRefreshInterval, onAuthError: NotifyCredentialExpiry);
        resetClaims = new ResetClaimService(api, usage, login, store);
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusSnapshot = () => statuses.ToDictionary(
            kv => kv.Key,
            kv => new AccountStatus { Snapshot = kv.Value.Snapshot, FetchedAt = kv.Value.FetchedAt, Error = kv.Value.Error, NeedsReauth = kv.Value.NeedsReauth, RetryAfter = kv.Value.RetryAfter });
        companionBridge = new CompanionBridgeServer(store, statusSnapshot, clock: this.clock, effectiveRefreshInterval: CurrentEffectiveRefreshInterval);
        bluetoothCompanion = new BluetoothCompanionServer(store, statusSnapshot, clock: this.clock, effectiveRefreshInterval: CurrentEffectiveRefreshInterval);
        lanCompanion = new LanCompanionServer(store, statusSnapshot, clock: this.clock, effectiveRefreshInterval: CurrentEffectiveRefreshInterval);
        cliRefreshPipe = new CliRefreshPipeServer(HandleCliRefreshAsync);
        Text = "OpenUsage";
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        Padding = new Padding(3);
        ClientSize = new Size(600, 700);
        MinimumSize = new Size(520, 180);
        StartPosition = FormStartPosition.CenterScreen;
        Icon = WindowsIntegration.CreateAppIcon();
        shell = new ShellView(store, WindowsIntegration.LaunchAtLogin);
        Controls.Add(new System.Windows.Forms.Integration.ElementHost { Dock = DockStyle.Fill, Child = shell, BackColor = Color.White });
        shell.ContentChanged += FitContent;
        shell.AddRequested += AddAccount;
        shell.RefreshRequested += () => _ = RefreshAsync(force: true);
        shell.HideRequested += Hide;
        shell.ExitRequested += () => { exiting = true; Close(); };
        shell.DisplayChanged += () =>
        {
            var intervalChanged = store.State.Display.RefreshInterval != activeRefreshInterval
                || CurrentEffectiveRefreshInterval() != activeEffectiveRefreshInterval;
            SyncGlobalShortcut();
            SyncRefreshTimers();
            ApplyAppearance();
            if (intervalChanged) ScheduleLimitsCacheWrite();
            Render();
        };
        shell.ShortcutRecordingChanged += recording =>
        {
            if (hotkeyPaused == recording) return;
            hotkeyPaused = recording;
            SyncGlobalShortcut();
            if (!recording) Render();
        };
        shell.CompanionChanged += SyncCompanion;
        shell.CompanionPairRequested = () => companionBridge.StartPairing();
        shell.CompanionRevokeRequested = () =>
        {
            // A code issued before "revoke all" must not let anyone pair again afterwards.
            companionBridge.CancelPairing();
            bluetoothCompanion.CancelPairing();
            store.Edit(state => state.Companion.PairedDevices.Clear());
            companionBridge.Sync();
            SyncLanCompanion();
            _ = SyncBluetoothCompanionAsync();
        };
        shell.CompanionRevokeDeviceRequested = deviceId =>
        {
            bluetoothCompanion.RevokeDevice(deviceId);
            companionBridge.Sync();
            SyncLanCompanion();
        };
        shell.BluetoothCompanionChanged += () => _ = SyncBluetoothCompanionAsync();
        shell.BluetoothPairRequested = () => bluetoothCompanion.StartPairing();
        shell.BluetoothAvailabilityRequested = () => bluetoothCompanion.CheckAvailabilityAsync(lifetime.Token);
        SyncCompanion();
        _ = SyncBluetoothCompanionAsync();
        shell.OpenDataRequested += () => { try { WindowsIntegration.OpenDataFolder(); } catch (Exception error) { ShowError(error); } };
        shell.LaunchAtLoginChanged += value => WindowsIntegration.LaunchAtLogin = value;
        shell.CheckForUpdatesRequested += () => _ = CheckForUpdatesAsync(manual: true);
        shell.InstallUpdateRequested += release => _ = InstallUpdateAsync(release);
        shell.OpenReleasePageRequested += OpenUpdateReleasePage;
        shell.AutoCheckUpdatesChanged += _ => SyncUpdateTimer();
        shell.SetUpdateState(updateUiState);
        shell.DragRequested += () => { WindowsIntegration.ReleaseCapture(); WindowsIntegration.SendMessage(Handle, 0x00A1, 2, 0); };
        shell.HistoryLoadRequested = LoadHistoryAsync;
        shell.History.SignInAgainRequested += SignInAgain;
        ApplyAppearance(resize: true);
        tray = new NotifyIcon { Icon = Icon, Text = "OpenUsage", Visible = true, ContextMenuStrip = trayMenu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
        tray.BalloonTipClicked += (_, _) => ShowPanel();
        foreach (var view in new[] { dashboard, accounts })
        {
            view.AddRequested += AddAccount;
            view.SignInAgainRequested += SignInAgain;
            view.ResetsRequested += ShowResets;
            view.RenameRequested += Rename;
            view.RemoveRequested += Remove;
            view.LayoutChanged += () =>
            {
                shell.RefreshPreferences();
                var currentAccountState = CaptureCacheAccountState();
                if (!currentAccountState.SequenceEqual(lastCacheAccountState))
                {
                    lastCacheAccountState = currentAccountState;
                    ScheduleLimitsCacheWrite();
                }
                Render();
            };
            view.AccountEnabledChanged += (account, enabled) => { if (enabled) _ = RefreshAsync(force: true, onlyAccountId: account.Id); };
            view.RefreshAccountsRequested += ids => _ = RefreshAsync(force: true, onlyAccountIds: ids);
        }
        timer.Tick += (_, _) => _ = RefreshAsync();
        secondaryTimer.Tick += (_, _) => _ = TriggerSecondaryTimerTickAsync();
        updateTimer.Tick += (_, _) => _ = CheckForUpdatesAsync(manual: false);
        Shown += (_, _) =>
        {
            cliRefreshPipe.Start();
            if (background) Hide();
            SyncRefreshTimers(restart: true, startSecondary: false);
            SyncUpdateTimer();
            _ = RefreshAsync();
            _ = RunStartupUpdateCheckAsync();
        };
        FormClosing += (_, e) =>
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            else { AppLog.Event($"Exit reason={e.CloseReason} requested={exiting}"); lifetime.Cancel(); }
        };
        PresentationTheme.SystemThemeChanged += OnSystemThemeChanged;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Render();
    }

    private void ApplyAppearance(bool resize = false)
    {
        Opacity = store.State.Display.SoftTransparency && !System.Windows.SystemParameters.HighContrast ? .96 : 1;
        var brush = (System.Windows.Media.SolidColorBrush)PresentationTheme.Brush(shell, "Background");
        BackColor = Color.FromArgb(brush.Color.R, brush.Color.G, brush.Color.B);
        if (Controls.Count > 0) Controls[0].BackColor = BackColor;
        var scale = store.State.Display.TextSize / 100d * DeviceDpi / 96d;
        var minimum = (int)(520 * scale);
        MinimumSize = new Size(minimum, 180);
        if (resize || Width < minimum) Width = (int)(600 * scale);
    }

    internal static int ContentHeight(double logicalHeight, double dpiScale, int available)
        => Math.Clamp((int)Math.Ceiling(logicalHeight * dpiScale) + 6, Math.Min(180, available), available);

    private void FitContent()
    {
        if (IsDisposed) return;
        if (!Visible) { needsFit = true; return; }
        needsFit = false;
        var area = Screen.FromRectangle(Bounds).WorkingArea;
        var scale = DeviceDpi / 96d;
        var height = ContentHeight(shell.MeasureContentHeight(Math.Max(1, ClientSize.Width - Padding.Horizontal) / scale), scale, area.Height - 16);
        if (Height != height) Height = height;
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(Top, area.Top + 8, Math.Max(area.Top + 8, area.Bottom - Height - 8)));
    }

    private void AddAccount()
    {
        using var dialog = new AddAccountForm(store, api);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        Render();
        _ = RefreshAsync();
    }
    private async void SignInAgain(Account account) => await SignInAgainAsync(account);

    internal async Task SignInAgainAsync(
        Account account,
        Func<Task<(ProviderKind Kind, Credential Credential)?>>? promptReauth = null)
    {
        reauthenticating = true;
        timer.Stop();
        secondaryTimer.Stop();
        var credentialUpdated = false;
        try
        {
            (ProviderKind Kind, Credential Credential)? result;
            if (promptReauth is not null)
            {
                result = await promptReauth();
            }
            else
            {
                using var dialog = new ReauthenticateForm(store, api, account);
                result = dialog.ShowDialog(this) == DialogResult.OK ? dialog.Result : null;
            }
            if (result is not { } reauth) return;
            while (refreshing && !lifetime.IsCancellationRequested)
                await Task.Delay(100, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            if (!store.State.Accounts.Any(saved => saved.Id == account.Id))
                throw new ProviderException(AppStrings.Get("Main.AccountRemovedError", store.State.Display));
            store.UpdateCredential(account.Id, reauth.Kind, reauth.Credential);
            credentialUpdated = true;
            store.Edit(state => state.RetryAfter.Remove(account.Id));
            if (statuses.TryGetValue(account.Id, out var state))
            {
                state.Error = null;
                state.NeedsReauth = false;
                state.RetryAfter = null;
                state.FetchedAt = null;
            }
            Render();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { AppLog.Error("SignInAgain", error, account.Id); ShowError(error); }
        finally
        {
            reauthenticating = false;
            if (!IsDisposed && !lifetime.IsCancellationRequested)
                SyncRefreshTimers(restart: true);
        }
        if (credentialUpdated)
        {
            usage.ForgetAccount(account.Id);
            shell.ForgetHistoryAccount(account.Id, reloadIfActive: true);
        }
        if (credentialUpdated && !lifetime.IsCancellationRequested && store.State.Accounts.Any(saved => saved.Id == account.Id))
            await RefreshAsync(force: true, onlyAccountId: account.Id);
    }
    internal static (Form Dialog, System.Windows.Controls.TextBox Input) CreateRenameDialog(Account account, DisplayPreferences display)
    {
        var dialog = new Form { Text = AppStrings.Get("Main.Rename.Title", display), ClientSize = new Size(390, 205), AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent };
        var content = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(24) };
        content.Children.Add(DialogSurface.Text(AppStrings.Get("Main.Rename.Label", display), 13));
        var input = new System.Windows.Controls.TextBox { Text = account.Label, MaxLength = 100, Margin = new System.Windows.Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(input, AppStrings.Get("Main.Rename.Label", display)); content.Children.Add(input);
        var error = DialogSurface.Text("", 11);
        error.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Danger");
        error.Margin = new System.Windows.Thickness(0, 0, 0, 12);
        error.Visibility = System.Windows.Visibility.Collapsed;
        content.Children.Add(error);
        input.TextChanged += (_, _) =>
        {
            if (error.Visibility == System.Windows.Visibility.Visible && !string.IsNullOrWhiteSpace(input.Text))
            {
                error.Text = "";
                error.Visibility = System.Windows.Visibility.Collapsed;
            }
        };
        var buttons = new System.Windows.Controls.WrapPanel();
        buttons.Children.Add(DialogSurface.Button(AppStrings.Get("Main.Save", display), () =>
        {
            if (string.IsNullOrWhiteSpace(input.Text))
            {
                error.Text = AppStrings.Get("Main.Rename.EmptyError", display);
                error.Visibility = System.Windows.Visibility.Visible;
                input.Focus();
                return;
            }
            dialog.DialogResult = DialogResult.OK;
        }, primary: true, isDefault: true));
        buttons.Children.Add(DialogSurface.Button(AppStrings.Get("Main.Cancel", display), dialog.Close, isCancel: true)); content.Children.Add(buttons);
        var scroll = new System.Windows.Controls.ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled
        };
        DialogSurface.Host(dialog, scroll, display);
        return (dialog, input);
    }
    private void Rename(Account account)
    {
        var display = store.State.Display;
        var (dialog, input) = CreateRenameDialog(account, display);
        using (dialog)
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try { store.Rename(account.Id, input.Text.Trim()); Render(); }
            catch (Exception error) { AppLog.Error("Rename", error, account.Id); ShowError(error); }
        }
    }
    private void Remove(Account account)
    {
        var display = store.State.Display;
        if (MessageBox.Show(this, AppStrings.Format("Main.Remove.Confirm", display, account.Label), AppStrings.Get("Main.Remove.Title", display), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            store.Remove(account.Id);
            usage.ForgetAccount(account.Id);
            shell.ForgetHistoryAccount(account.Id);
            alertTracker.ForgetAccount(account.Id);
            refreshCoordinator.CancelAccount(account.Id);
            statuses.TryRemove(account.Id, out _);
            lastCacheAccountState = CaptureCacheAccountState();
            ScheduleLimitsCacheWrite();
            Render();
        }
        catch (Exception error) { AppLog.Error("Remove", error, account.Id); ShowError(error); }
    }

    internal Task RefreshAsync(bool force = false, Guid? onlyAccountId = null)
        => RefreshAsync(force, onlyAccountId is { } id ? new HashSet<Guid> { id } : null);

    internal Task RefreshAsync(bool force, IReadOnlySet<Guid>? onlyAccountIds)
    {
        if (lifetime.IsCancellationRequested) return Task.CompletedTask;
        if (force) adaptiveRefresh.RecordInteraction();
        if (activeRefreshTask is { IsCompleted: false } running) return RefreshAfterAsync(running, force, onlyAccountIds);
        activeRefreshTask = RunRefreshAsync(force, onlyAccountIds);
        return activeRefreshTask;
    }

    private async Task RefreshAfterAsync(Task running, bool force, IReadOnlySet<Guid>? onlyAccountIds)
    {
        try { await running; } catch { }
        if (!lifetime.IsCancellationRequested) await RefreshAsync(force, onlyAccountIds);
    }

    private async Task RunRefreshAsync(bool force, IReadOnlySet<Guid>? onlyAccountIds)
    {
        timer.Stop();
        secondaryTimer.Stop();
        try
        {
            refreshing = true; statusText = AppStrings.Get("Footer.Refreshing", store.State.Display); Render();
            await refreshCoordinator.RefreshAsync(force, onlyAccountIds);
        }
        finally
        {
            companionBridge.MarkInitialPassDone();
            bluetoothCompanion.MarkInitialPassDone();
            lanCompanion.MarkInitialPassDone();
            refreshing = false;
            if (!IsDisposed && !lifetime.IsCancellationRequested)
            {
                statusText = IdleStatusText();
                SyncRefreshTimers(restart: true);
                Render();
            }
        }
    }
    internal Task TriggerSecondaryTimerTickAsync()
    {
        secondaryTimer.Stop();
        return RefreshSecondaryAsync();
    }

    internal Task RefreshSecondaryAsync()
    {
        if (activeRefreshTask is { IsCompleted: false } || refreshing || lifetime.IsCancellationRequested)
            return Task.CompletedTask;
        activeRefreshTask = RunSecondaryRefreshAsync();
        return activeRefreshTask;
    }

    private async Task RunSecondaryRefreshAsync()
    {
        try
        {
            refreshing = true;
            await refreshCoordinator.RefreshSecondaryAsync();
        }
        finally
        {
            refreshing = false;
            if (!IsDisposed && !lifetime.IsCancellationRequested)
            {
                if (pendingTimerRestart && !reauthenticating)
                    SyncRefreshTimers(restart: true);
                Render();
            }
        }
    }
    private void ShowResets(Account account)
    {
        var items = statuses.TryGetValue(account.Id, out var status) && status.Snapshot?.Resets is { } resets ? resets : [];
        using var dialog = new ResetDetailForm(
            account,
            items,
            store.State.Display,
            (item, requestId, ct) => resetClaims.ClaimAsync(account, item, requestId, ct),
            async () =>
            {
                var current = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id) ?? account;
                try { return await usage.ReadResetsAsync(current.Kind, current.Credential); }
                finally { _ = RefreshAsync(force: true, onlyAccountId: current.Id); }
            });
        dialog.ShowDialog(this);
    }

    private async Task<HistoryViewState> LoadHistoryAsync(Account original, bool force, CancellationToken ct)
    {
        var display = store.State.Display;
        var account = store.State.Accounts.FirstOrDefault(a => a.Id == original.Id);
        if (account is null || !store.IsEnabled(account.Id))
            return new HistoryViewState(HistoryLoadState.Idle);
        if (!ProviderHistoryService.SupportsHistory(account.Kind))
            return new HistoryViewState(HistoryLoadState.Unsupported);

        if (!force && usage.History.GetCached(account.Id) is { } cached)
        {
            var cachedState = cached.Days.Count == 0 && cached.Models.Count == 0 ? HistoryLoadState.Empty : HistoryLoadState.Loaded;
            return new HistoryViewState(cachedState, cached, FromCache: true);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, ct);
        var token = linked.Token;
        try
        {
            var credential = account.Credential;
            if (ProviderLogin.NeedsRefresh(account.Kind, credential, clock()) && credential.RefreshToken is not null)
            {
                try
                {
                    credential = await login.RefreshAsync(account.Kind, credential, token);
                    store.UpdateCredential(account.Id, account.Kind, credential);
                    account = account with { Credential = credential };
                }
                catch (Exception ex) when (!token.IsCancellationRequested && ex is ProviderException or HttpRequestException or TaskCanceledException)
                {
                    AppLog.Error("HistoryTokenRenewal", ex, account.Id);
                }
            }

            (ProviderHistorySnapshot Snapshot, bool FromCache) fetched;
            try
            {
                fetched = await usage.History.FetchAsync(account, force, token);
            }
            catch (ProviderException ex) when (ex.StatusCode == 401 && account.Credential.RefreshToken is not null)
            {
                var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                if (latest is null) return new HistoryViewState(HistoryLoadState.Idle);
                var renewed = await login.RefreshAsync(latest.Kind, latest.Credential, token);
                store.UpdateCredential(latest.Id, latest.Kind, renewed);
                fetched = await usage.History.FetchAsync(latest with { Credential = renewed }, force: true, token);
            }

            var loadState = fetched.Snapshot.Days.Count == 0 && fetched.Snapshot.Models.Count == 0
                ? HistoryLoadState.Empty
                : HistoryLoadState.Loaded;
            return new HistoryViewState(loadState, fetched.Snapshot, FromCache: fetched.FromCache);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (ProviderException ex) when (ex.RequiresReauth)
        {
            return new HistoryViewState(HistoryLoadState.AuthRequired, Message: ErrorMessage(account, ex, display));
        }
        catch (ProviderException ex) when (ex.StatusCode == 429)
        {
            var retryAfter = ex.RetryAfter ?? (ex.RetryAfterDelay is TimeSpan delay && delay > TimeSpan.Zero ? clock().Add(delay) : null);
            var msg = retryAfter is DateTimeOffset until
                ? AppStrings.Format("History.RateLimitedUntil", display, until.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(display)))
                : AppStrings.Get("History.RateLimited", display);
            return new HistoryViewState(HistoryLoadState.RateLimited, Message: msg, RetryAfter: retryAfter);
        }
        catch (Exception ex)
        {
            AppLog.Error("History", ex, account.Id);
            return new HistoryViewState(HistoryLoadState.Error, Message: AppLog.Friendly(ex, display));
        }
    }

    internal static bool IsReauthError(Exception error) => error is ProviderException { RequiresReauth: true };
    internal static string ErrorMessage(ProviderKind kind, Exception error, DisplayPreferences display)
        => ErrorMessage(kind.UsesApiKey(), error, display);
    internal static string ErrorMessage(Account account, Exception error, DisplayPreferences display)
        => ErrorMessage(account.Kind.UsesApiKey(account.Credential), error, display);
    private static string ErrorMessage(bool usesApiKey, Exception error, DisplayPreferences display)
        => IsReauthError(error)
            ? AppStrings.Get(usesApiKey ? "Error.ReauthApiKey" : "Error.ReauthOAuth", display)
            : AppLog.Friendly(error, display);
    private void Notify(Account account, UsageSnapshot snapshot)
    {
        foreach (var alert in alertTracker.Evaluate(store, account, snapshot, DateTimeOffset.UtcNow))
            DeliverAlert(account.Kind, alert);
    }
    private void NotifyCredentialExpiry(Account account)
    {
        if (alertTracker.EvaluateCredentialExpiry(store, account) is { } alert)
            DeliverAlert(account.Kind, alert);
    }
    private void DeliverAlert(ProviderKind kind, UsageAlert alert)
    {
        if (mini is not null && store.State.Display.MiniWidget) mini.ShowAlert(kind, alert.Title, alert.Body, alert.Severity);
        else tray.ShowBalloonTip(8000, alert.Title, alert.Body, alert.Critical ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }
    internal static int AlertLevel(double remaining) => UsageAlertTracker.AlertLevel(remaining);
    internal void Render() => Render(DateTimeOffset.UtcNow);

    internal void Render(DateTimeOffset now)
    {
        if (IsDisposed) return;
        renderScheduler.CancelPending();
        var effectiveInterval = CurrentEffectiveRefreshInterval();
        if (Visible)
        {
            pendingRender = false;
            shell.Render(statuses, refreshing, statusText, effectiveInterval);
        }
        else
        {
            pendingRender = true;
        }
        var display = store.State.Display;
        IReadOnlyList<AmbientTrayItem> trayItems;
        string trayText;
        if (display.MiniWidget)
        {
            var projection = AmbientProjection.Build(store, statuses, now, effectiveInterval);
            SyncMini(projection);
            trayItems = projection.TrayItems;
            trayText = projection.TrayTooltip;
        }
        else
        {
            if (mini is not null) { mini.Dispose(); mini = null; }
            trayItems = AmbientProjection.BuildTrayItems(store, statuses, now, effectiveInterval);
            trayText = AmbientProjection.FormatTrayTooltip(trayItems);
        }
        var traySignature = BuildTraySignature(display, trayItems);
        if (traySignature != trayMenuSignature)
        {
            trayMenuSignature = traySignature;
            TrayMenuRebuildCount++;
            foreach (ToolStripItem item in trayMenu.Items.Cast<ToolStripItem>().ToList()) item.Dispose();
            trayMenu.Items.Clear();
            trayMenu.Items.Add(AppStrings.Get("Main.Tray.Open", display), null, (_, _) => ShowPanel());
            trayMenu.Items.Add(AppStrings.Get("Main.Tray.Refresh", display), null, (_, _) => _ = RefreshAsync(force: true));
            trayMenu.Items.Add(AppStrings.Get("Main.Tray.CheckForUpdates", display), null, (_, _) =>
            {
                ShowPanel();
                shell.Navigate("Settings", SettingsTab.Updates);
                _ = CheckForUpdatesAsync(manual: true);
            });
            trayMenu.Items.Add(AppStrings.Get(display.MiniWidget ? "Main.Tray.HideMini" : "Main.Tray.ShowMini", display), null, (_, _) => ToggleMini());
            trayMenu.Items.Add(new ToolStripSeparator());
            foreach (var item in trayItems)
                trayMenu.Items.Add(item.Text, null, (_, _) => InvokeTrayItem(item));
            if (trayItems.Count != 0) trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add(AppStrings.Get("Main.Tray.Exit", display), null, (_, _) => { exiting = true; Close(); });
        }
        if (tray.Text != trayText) tray.Text = trayText;
        UpdateTrayIcon();
    }

    private void UpdateTrayIcon()
    {
        if (IsDisposed) return;
        var iconSize = SystemInformation.SmallIconSize;
        var lightTaskbar = TrayIconRenderer.IsLightTaskbar();
        var highContrast = TrayIconRenderer.IsHighContrast();
        var model = TrayIconRenderer.BuildModel(store, statuses, iconSize);
        var signature = TrayIconRenderer.BuildSignature(model, store.State.Display.Usage, iconSize, lightTaskbar, highContrast);
        if (signature == trayIconSignature) return;

        var previous = dynamicTrayIcon;
        if (model is null)
        {
            dynamicTrayIcon = null;
            if (!ReferenceEquals(tray.Icon, Icon)) tray.Icon = Icon;
            previous?.Dispose();
            trayIconSignature = signature;
            TrayIconUpdateCount++;
            return;
        }

        var next = TrayIconRenderer.RenderIcon(model.Value, iconSize, lightTaskbar, highContrast);
        dynamicTrayIcon = next;
        tray.Icon = next;
        previous?.Dispose();
        trayIconSignature = signature;
        TrayIconUpdateCount++;
    }

    private void InvokeTrayItem(AmbientTrayItem item)
    {
        switch (item.RecoveryKind)
        {
            case AmbientRecoveryKind.SignInAgain when item.TargetAccount is { } account:
                SignInAgain(account);
                break;
            case AmbientRecoveryKind.RetryAccounts when item.TargetAccountIds is { Count: > 0 } ids:
                _ = RefreshAsync(force: true, onlyAccountIds: ids);
                break;
            case AmbientRecoveryKind.OpenAccounts:
                ShowPanel();
                shell.Navigate("Accounts");
                break;
            default:
                ShowPanel();
                break;
        }
    }

    internal static string BuildTraySignature(DisplayPreferences display, IReadOnlyList<AmbientTrayItem> items)
    {
        const char field = '\u001f';
        var sb = new StringBuilder(160);
        sb.Append(AppStrings.ResolveLanguage(display.Language)).Append(field)
          .Append(display.MiniWidget ? '1' : '0').Append(field)
          .Append(display.FavoritesOnly ? '1' : '0').Append(field)
          .Append(display.UnifyAccounts ? '1' : '0').Append(field)
          .Append(display.HideAccountNames ? '1' : '0').Append(field)
          .Append((int)display.RefreshInterval).Append(field)
          .Append(PresentationTheme.SystemThemeVersion).Append(field)
          .Append(items.Count);
        foreach (var item in items)
        {
            sb.Append(field).Append(item.Text)
              .Append('|').Append((int)item.HealthSeverity)
              .Append('|').Append((int)item.RecoveryKind)
              .Append('|').Append(item.TargetAccount?.Id.ToString("N") ?? "");
            if (item.TargetAccountIds is { Count: > 0 } ids)
            {
                foreach (var id in ids.Order())
                    sb.Append(',').Append(id.ToString("N"));
            }
        }
        return sb.ToString();
    }
    private void Toggle() { if (Visible) Hide(); else ShowPanel(); }
    private void ToggleMini() { RecordUserInteraction(); EditMini(d => d.MiniWidget = !d.MiniWidget); }
    private void EditMini(Action<DisplayPreferences> change)
    {
        try { store.Edit(state => change(state.Display)); shell.RefreshPreferences(); Render(); }
        catch (Exception error) { AppLog.Error("MiniWidget", error); ShowError(error); }
    }
    private void SyncMini() => SyncMini(DateTimeOffset.UtcNow);
    private void SyncMini(DateTimeOffset now)
    {
        if (!store.State.Display.MiniWidget) { if (mini is not null) { mini.Dispose(); mini = null; } return; }
        EnsureMini().Render(statuses, statusText, now);
    }
    private void SyncMini(AmbientSnapshot projection)
    {
        if (!store.State.Display.MiniWidget) { if (mini is not null) { mini.Dispose(); mini = null; } return; }
        EnsureMini().Render(projection.Rows, statusText, projection.NewestFetchedAt);
    }
    private MiniWidgetForm EnsureMini()
    {
        if (mini is null)
        {
            mini = new MiniWidgetForm(store, CurrentEffectiveRefreshInterval);
            mini.OpenRequested += ShowPanel;
            mini.RefreshRequested += () => _ = RefreshAsync(force: true);
            mini.HideRequested += ToggleMini;
            mini.PreferenceChanged += change => { RecordUserInteraction(); EditMini(change); };
            mini.SignInAgainRequested += account => { RecordUserInteraction(); SignInAgain(account); };
            mini.RefreshAccountsRequested += ids => _ = RefreshAsync(force: true, onlyAccountIds: ids);
            mini.ManageRequested += () => { ShowPanel(); shell.Navigate("Accounts"); };
        }
        return mini;
    }
    private void ShowPanel()
    {
        RecordUserInteraction(triggerRefreshIfStale: true);
        Show(); WindowState = FormWindowState.Normal;
        FlushPendingRender();
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(Math.Max(area.Left, area.Right - Width - 12), Math.Max(area.Top, area.Bottom - Height - 12));
        FitContent();
        Activate();
    }
    private void FlushPendingRender()
    {
        if (IsDisposed || !Visible || !pendingRender) return;
        pendingRender = false;
        shell.Render(statuses, refreshing, statusText, CurrentEffectiveRefreshInterval());
        ApplyAppearance();
        if (needsFit) FitContent();
    }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible)
        {
            FlushPendingRender();
            if (needsFit) FitContent();
        }
    }
    internal void InvalidateSignatures()
    {
        shell.InvalidateSignatures();
        trayMenuSignature = null;
        trayIconSignature = null;
        mini?.InvalidateSignatures();
    }
    private int pendingThemeRefresh;

    private void OnSystemThemeChanged()
    {
        if (IsDisposed) return;
        if (!IsHandleCreated)
        {
            Volatile.Write(ref pendingThemeRefresh, 1);
            return;
        }
        try
        {
            BeginInvoke(ApplySystemThemeRefresh);
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void ApplySystemThemeRefresh()
    {
        if (IsDisposed) return;
        Volatile.Write(ref pendingThemeRefresh, 0);
        TrayIconRenderer.InvalidateThemeCache();
        InvalidateSignatures();
        if (Visible)
        {
            shell.Render(statuses, refreshing, statusText, CurrentEffectiveRefreshInterval());
            ApplyAppearance();
        }
        else
        {
            pendingRender = true;
        }
        SyncMini();
        UpdateTrayIcon();
    }
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        InvalidateSignatures();
        ApplyAppearance(resize: true);
        if (Visible)
        {
            shell.Render(statuses, refreshing, statusText, CurrentEffectiveRefreshInterval());
            FitContent();
        }
        else
        {
            pendingRender = true;
            needsFit = true;
        }
        SyncMini();
        UpdateTrayIcon();
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SyncGlobalShortcut();
        WindowsIntegration.RoundWindow(Handle);
        if (Interlocked.Exchange(ref pendingThemeRefresh, 0) != 0)
            ApplySystemThemeRefresh();
    }
    private void SyncGlobalShortcut()
    {
        if (IsDisposed || !IsHandleCreated) return;
        var display = store.State.Display;
        var shouldRegister = !hotkeyPaused
            && display.GlobalShortcutEnabled
            && GlobalShortcut.IsValid(display.GlobalShortcutModifiers, display.GlobalShortcutKey);
        if (shouldRegister && registeredHotkey == (display.GlobalShortcutModifiers, display.GlobalShortcutKey))
        {
            shell.SetGlobalShortcutConflict(false);
            statusText = IdleStatusText();
            return;
        }
        if (registeredHotkey is not null)
        {
            WindowsIntegration.UnregisterHotKeyHandler(Handle, GlobalShortcutHotKeyId);
            registeredHotkey = null;
        }
        if (shouldRegister && WindowsIntegration.RegisterHotKeyHandler(
            Handle,
            GlobalShortcutHotKeyId,
            display.GlobalShortcutModifiers | GlobalShortcut.ModNoRepeat,
            display.GlobalShortcutKey))
        {
            registeredHotkey = (display.GlobalShortcutModifiers, display.GlobalShortcutKey);
        }
        shell.SetGlobalShortcutConflict(IsGlobalShortcutConflict);
        statusText = IdleStatusText();
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == 1) Toggle();
        if (m.Msg == 0x0218 && (int)m.WParam is 0x000A or 0x8013) HandlePowerStateChanged();
        base.WndProc(ref m);
        if (m.Msg == 0x0084 && (int)m.Result == 1)
        {
            var point = PointToClient(Cursor.Position);
            var edge = Math.Max(4, DeviceDpi / 24);
            var left = point.X < edge; var right = point.X >= ClientSize.Width - edge;
            var top = point.Y < edge; var bottom = point.Y >= ClientSize.Height - edge;
            if (top && left) m.Result = 13;
            else if (top && right) m.Result = 14;
            else if (bottom && left) m.Result = 16;
            else if (bottom && right) m.Result = 17;
            else if (left) m.Result = 10;
            else if (right) m.Result = 11;
            else if (top) m.Result = 12; else if (bottom) m.Result = 15;
        }
    }
    private void SyncCompanion()
    {
        try { companionBridge.Sync(); }
        catch (Exception error)
        {
            AppLog.Error("CompanionBridge", error);
            if (store.State.Companion.Enabled)
            {
                try { store.Edit(s => s.Companion.Enabled = false); } catch { }
                ShowError(error);
            }
        }
        SyncLanCompanion();
    }
    private void SyncLanCompanion()
    {
        try { lanCompanion.Sync(); }
        catch (Exception error)
        {
            AppLog.Error("LanCompanion", error);
            if (store.State.Companion.LanEnabled)
            {
                try { store.Edit(s => s.Companion.LanEnabled = false); } catch { }
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { shell.RefreshPreferences(); ShowError(error); });
            }
        }
    }
    private async Task SyncBluetoothCompanionAsync()
    {
        try
        {
            var availability = await bluetoothCompanion.SyncAsync(lifetime.Token);
            if (!IsDisposed && IsHandleCreated) BeginInvoke(SyncLanCompanion); else SyncLanCompanion();
            if (!availability.IsSupported && store.State.Companion.BluetoothEnabled)
            {
                try { store.Edit(s => s.Companion.BluetoothEnabled = false); } catch { }
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => shell.RefreshPreferences());
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            AppLog.Error("BluetoothCompanion", error);
            if (store.State.Companion.BluetoothEnabled)
            {
                try { store.Edit(s => s.Companion.BluetoothEnabled = false); } catch { }
                if (!IsDisposed && IsHandleCreated) BeginInvoke(() => { shell.RefreshPreferences(); ShowError(error); });
            }
        }
    }
    internal TimeSpan? CurrentEffectiveRefreshInterval()
        => adaptiveRefresh.EffectiveInterval(store.State.Display.RefreshInterval);

    internal void RecordUserInteraction(bool triggerRefreshIfStale = false)
    {
        adaptiveRefresh.RecordInteraction();
        HandleAdaptiveScheduleChange(triggerRefreshIfStale);
    }

    private void OnPowerModeChanged(object? sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (IsDisposed || lifetime.IsCancellationRequested) return;
        if (!IsHandleCreated) { HandlePowerStateChanged(); return; }
        BeginInvoke(HandlePowerStateChanged);
    }

    internal void HandlePowerStateChanged()
    {
        if (IsDisposed || lifetime.IsCancellationRequested) return;
        HandleAdaptiveScheduleChange(triggerRefreshIfStale: false);
    }

    private void HandleAdaptiveScheduleChange(bool triggerRefreshIfStale)
    {
        if (store.State.Display.RefreshInterval != RefreshInterval.Adaptive) return;
        var nextEffective = CurrentEffectiveRefreshInterval();
        var intervalChanged = nextEffective != activeEffectiveRefreshInterval;
        if (intervalChanged)
        {
            statusText = IdleStatusText();
            SyncRefreshTimers(restart: true);
            ScheduleLimitsCacheWrite();
            Render();
        }
        if (triggerRefreshIfStale && !refreshing && !reauthenticating
            && nextEffective is { } threshold && HasStaleEnabledAccount(threshold))
        {
            _ = RefreshAsync(force: false);
        }
    }

    private bool HasStaleEnabledAccount(TimeSpan threshold)
    {
        var now = clock();
        foreach (var account in store.State.Accounts)
        {
            if (!store.IsEnabled(account.Id)) continue;
            if (statuses.TryGetValue(account.Id, out var state))
            {
                if (state.RetryAfter > now) continue;
                if (state.FetchedAt is not { } fetchedAt || now - fetchedAt >= threshold)
                    return true;
            }
            else if (!(store.State.RetryAfter.TryGetValue(account.Id, out var savedRetry) && savedRetry > now))
            {
                return true;
            }
        }
        return false;
    }

    internal void SyncRefreshTimers(bool restart = false, bool startSecondary = true)
    {
        var interval = store.State.Display.RefreshInterval;
        var primary = CurrentEffectiveRefreshInterval();
        var secondary = primary is { } resolvedPrimary ? TimeSpan.FromTicks(resolvedPrimary.Ticks / 2) : (TimeSpan?)null;
        var changed = interval != activeRefreshInterval || primary != activeEffectiveRefreshInterval;
        activeRefreshInterval = interval;
        activeEffectiveRefreshInterval = primary;
        if (!restart && !changed) return;

        timer.Stop();
        secondaryTimer.Stop();
        if (primary is null || secondary is null)
        {
            pendingTimerRestart = false;
            return;
        }

        timer.Interval = (int)primary.Value.TotalMilliseconds;
        secondaryTimer.Interval = (int)secondary.Value.TotalMilliseconds;
        if (!refreshing && !reauthenticating && !IsDisposed && !lifetime.IsCancellationRequested)
        {
            pendingTimerRestart = false;
            if (startSecondary) secondaryTimer.Start();
            timer.Start();
        }
        else if (!IsDisposed && !lifetime.IsCancellationRequested)
        {
            pendingTimerRestart = true;
        }
    }
    private async Task<bool> HandleCliRefreshAsync(string? provider, CancellationToken ct)
    {
        if (IsDisposed || lifetime.IsCancellationRequested || ct.IsCancellationRequested)
            return false;
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var targets = store.State.Accounts.Where(a => store.IsEnabled(a.Id) && (string.IsNullOrWhiteSpace(provider)
            || a.Kind.ToString().Equals(provider, StringComparison.OrdinalIgnoreCase)
            || LimitsCacheWriter.AccountId(a).Equals(provider, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (!string.IsNullOrWhiteSpace(provider) && targets.Length == 0) return false;
        try
        {
            if (InvokeRequired)
            {
                BeginInvoke(async () =>
                {
                    try { await RefreshTargetsAsync(targets); tcs.TrySetResult(targets.All(a => statuses.TryGetValue(a.Id, out var s) && string.IsNullOrEmpty(s.Error))); }
                    catch (Exception error) { AppLog.Error("CliRefresh", error); tcs.TrySetResult(false); }
                });
            }
            else
            {
                _ = RefreshTargetsAsync(targets).ContinueWith(
                    t => tcs.TrySetResult(!t.IsFaulted && !t.IsCanceled && targets.All(a => statuses.TryGetValue(a.Id, out var s) && string.IsNullOrEmpty(s.Error))),
                    TaskScheduler.Default);
            }
        }
        catch (Exception error)
        {
            AppLog.Error("CliRefresh", error);
            tcs.TrySetResult(false);
        }
        try { return await tcs.Task.WaitAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    private Task RefreshTargetsAsync(Account[] targets)
        => targets.Length == 0
            ? Task.CompletedTask
            : RefreshAsync(force: true, onlyAccountIds: targets.Select(a => a.Id).ToHashSet());

    private (Guid Id, bool Enabled)[] CaptureCacheAccountState()
        => store.State.Accounts.Select(a => (a.Id, store.IsEnabled(a.Id))).ToArray();

    private void ScheduleLimitsCacheWrite()
    {
        if (lifetime.IsCancellationRequested) return;
        limitsCache.ScheduleWrite(
            () => (store.State.Accounts.ToArray(), statuses, store.State.Display, store.State.Disabled.ToHashSet()),
            lifetime.Token,
            error => AppLog.Error("LimitsCache", error),
            effectiveRefreshIntervalProvider: CurrentEffectiveRefreshInterval);
    }

    private void WriteLimitsCache()
    {
        try { limitsCache.Write(store.State.Accounts.ToArray(), statuses, store.State.Display, disabled: store.State.Disabled.ToHashSet(), effectiveRefreshInterval: CurrentEffectiveRefreshInterval()); }
        catch (Exception error) { AppLog.Error("LimitsCache", error); }
    }
    private void SyncUpdateTimer()
    {
        if (IsDisposed || lifetime.IsCancellationRequested) return;
        if (store.State.Updates.AutoCheck)
        {
            if (!updateTimer.Enabled) updateTimer.Start();
        }
        else
        {
            updateTimer.Stop();
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), lifetime.Token);
            if (lifetime.IsCancellationRequested || IsDisposed) return;
            await Task.Run(updateService.CleanupOldFiles, lifetime.Token);
            if (lifetime.IsCancellationRequested || IsDisposed) return;
            if (store.State.Updates.AutoCheck)
                await CheckForUpdatesAsync(manual: false);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { AppLog.Error("StartupUpdateCheck", error); }
    }

    internal async Task CheckForUpdatesAsync(bool manual)
    {
        if (checkingUpdates || installingUpdate || IsDisposed || lifetime.IsCancellationRequested) return;
        checkingUpdates = true;
        if (manual)
            PublishUpdateState(updateUiState with { Status = UpdateUiStatus.Checking });
        try
        {
            var result = await updateService.CheckForUpdatesAsync(lifetime.Token);
            if (IsDisposed || lifetime.IsCancellationRequested) return;
            if (result.CheckedAt is { } checkedAt && result.Kind is UpdateCheckKind.UpToDate or UpdateCheckKind.UpdateAvailable)
            {
                try
                {
                    store.Edit(state =>
                    {
                        state.Updates.LastCheckedAt = checkedAt;
                        if (manual && result.Kind == UpdateCheckKind.UpdateAvailable)
                            state.Updates.SnoozedTag = null;
                    });
                }
                catch (Exception error) { AppLog.Error("SaveUpdateCheck", error); }
            }

            var nextStatus = result.Kind switch
            {
                UpdateCheckKind.UpdateAvailable => UpdateUiStatus.UpdateAvailable,
                UpdateCheckKind.UpToDate => UpdateUiStatus.UpToDate,
                UpdateCheckKind.RateLimited => UpdateUiStatus.RateLimited,
                UpdateCheckKind.Offline => UpdateUiStatus.Offline,
                _ => UpdateUiStatus.Error
            };

            if (!manual && nextStatus is UpdateUiStatus.RateLimited or UpdateUiStatus.Offline or UpdateUiStatus.Error)
                return;

            var release = result.Kind == UpdateCheckKind.UpdateAvailable ? result.Release : null;
            PublishUpdateState(new UpdateUiState(nextStatus, result.CurrentVersion, isInstalledCopy, release));
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            AppLog.Error("CheckForUpdates", error);
            if (manual && !IsDisposed && !lifetime.IsCancellationRequested)
                PublishUpdateState(updateUiState with { Status = UpdateUiStatus.Error });
        }
        finally
        {
            checkingUpdates = false;
        }
    }

    internal async Task InstallUpdateAsync(UpdateRelease release)
    {
        if (!isInstalledCopy)
        {
            OpenUpdateReleasePage(release.ReleaseUrl);
            return;
        }
        if (installingUpdate || IsDisposed || lifetime.IsCancellationRequested) return;
        installingUpdate = true;
        try
        {
            var result = await updateService.DownloadAndInstallAsync(
                release,
                stage =>
                {
                    if (IsDisposed || lifetime.IsCancellationRequested) return;
                    var uiStage = stage switch
                    {
                        UpdateInstallStage.DownloadingChecksums => UpdateUiStatus.DownloadingChecksums,
                        UpdateInstallStage.DownloadingInstaller => UpdateUiStatus.DownloadingInstaller,
                        UpdateInstallStage.VerifyingChecksum => UpdateUiStatus.VerifyingChecksum,
                        _ => UpdateUiStatus.LaunchingInstaller
                    };
                    PublishUpdateState(new UpdateUiState(uiStage, updateService.CurrentVersion, isInstalledCopy, release));
                },
                lifetime.Token);

            if (IsDisposed || lifetime.IsCancellationRequested) return;

            if (result.Kind != UpdateInstallKind.Launched)
            {
                var finalStatus = result.Kind switch
                {
                    UpdateInstallKind.ChecksumMismatch => UpdateUiStatus.ChecksumMismatch,
                    UpdateInstallKind.MissingChecksum => UpdateUiStatus.MissingChecksum,
                    UpdateInstallKind.LaunchFailed => UpdateUiStatus.LaunchFailed,
                    _ => UpdateUiStatus.Error
                };
                PublishUpdateState(new UpdateUiState(finalStatus, updateService.CurrentVersion, isInstalledCopy, release));
                return;
            }

            PublishUpdateState(new UpdateUiState(UpdateUiStatus.LaunchingInstaller, updateService.CurrentVersion, isInstalledCopy, release));
            if (result.InstallerExitTask is not { } exitTask)
                return;

            try
            {
                var exitCode = await exitTask.WaitAsync(installerExitTimeout, lifetime.Token);
                if (IsDisposed || lifetime.IsCancellationRequested) return;
                AppLog.Event($"UpdateInstallerExited tag={release.TagName} code={exitCode}");
                var recoveredStatus = exitCode == 0 ? UpdateUiStatus.UpdateAvailable : UpdateUiStatus.LaunchFailed;
                PublishUpdateState(new UpdateUiState(recoveredStatus, updateService.CurrentVersion, isInstalledCopy, release));
            }
            catch (TimeoutException)
            {
                ObserveInstallerExitFault(exitTask);
                if (IsDisposed || lifetime.IsCancellationRequested) return;
                AppLog.Event($"UpdateInstallerTimedOut tag={release.TagName}");
                PublishUpdateState(new UpdateUiState(UpdateUiStatus.LaunchFailed, updateService.CurrentVersion, isInstalledCopy, release));
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                AppLog.Error("UpdateInstallerExit", error);
                if (!IsDisposed && !lifetime.IsCancellationRequested)
                    PublishUpdateState(new UpdateUiState(UpdateUiStatus.LaunchFailed, updateService.CurrentVersion, isInstalledCopy, release));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            AppLog.Error("InstallUpdate", error);
            if (!IsDisposed && !lifetime.IsCancellationRequested)
                PublishUpdateState(new UpdateUiState(UpdateUiStatus.Error, updateService.CurrentVersion, isInstalledCopy, release));
        }
        finally
        {
            installingUpdate = false;
        }
    }

    private static void ObserveInstallerExitFault(Task<int> exitTask)
    {
        _ = exitTask.ContinueWith(
            static task =>
            {
                if (task.IsFaulted && task.Exception is { } error)
                    AppLog.Error("UpdateInstallerExit", error.GetBaseException());
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void OpenUpdateReleasePage(string url)
    {
        try
        {
            var target = WindowsUpdateService.IsTrustedUpdateUrl(url) ? url : WindowsUpdateService.ReleasesPageUrl;
            WindowsIntegration.OpenUrl(target);
        }
        catch (Exception error)
        {
            AppLog.Error("OpenReleasePage", error);
            ShowError(error);
        }
    }

    private void PublishUpdateState(UpdateUiState next)
    {
        if (IsDisposed) return;
        updateUiState = next;
        if (InvokeRequired && IsHandleCreated)
            BeginInvoke(() => { if (!IsDisposed) shell.SetUpdateState(next); });
        else if (!shell.Dispatcher.CheckAccess())
            shell.Dispatcher.BeginInvoke(() => { if (!IsDisposed) shell.SetUpdateState(next); });
        else
            shell.SetUpdateState(next);
    }

    private string IdleStatusText() => IsGlobalShortcutConflict
        ? AppStrings.Get("Status.ShortcutInUse", store.State.Display)
        : AppStrings.RefreshStatusText(store.State.Display, CurrentEffectiveRefreshInterval());
    private void ShowError(Exception error) => MessageBox.Show(this, AppLog.Friendly(error, store.State.Display), "OpenUsage", MessageBoxButtons.OK, MessageBoxIcon.Error);
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            PresentationTheme.SystemThemeChanged -= OnSystemThemeChanged;
            Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            renderScheduler.Dispose();
            companionBridge.Dispose();
            bluetoothCompanion.Dispose();
            lanCompanion.Dispose();
            cliRefreshPipe.Dispose();
            lifetime.Cancel(); timer.Stop(); timer.Dispose(); secondaryTimer.Stop(); secondaryTimer.Dispose();
            updateTimer.Stop(); updateTimer.Dispose();
            if (ownsUpdateService) updateService.Dispose();
            if (registeredHotkey is not null)
            {
                WindowsIntegration.UnregisterHotKeyHandler(Handle, GlobalShortcutHotKeyId);
                registeredHotkey = null;
            }
            mini?.Dispose();
            tray.Visible = false; tray.Dispose(); dynamicTrayIcon?.Dispose(); dynamicTrayIcon = null; trayMenu.Dispose(); lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
