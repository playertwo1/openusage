using System.Collections.Concurrent;

namespace OpenUsage.Windows;

public sealed class MainForm : Form
{
    private readonly AccountStore store;
    private readonly Api api;
    private readonly UsageService usage;
    private readonly ProviderLogin login;
    private readonly ConcurrentDictionary<Guid, AccountStatus> statuses = [];
    private readonly UsageAlertTracker alertTracker = new();
    private readonly CompanionBridgeServer companionBridge;
    private readonly BluetoothCompanionServer bluetoothCompanion;
    private readonly LanCompanionServer lanCompanion;
    private readonly Dictionary<Guid, CancellationTokenSource> activeRequests = [];
    private readonly ShellView shell;
    private DashboardView dashboard => shell.Dashboard;
    private DashboardView accounts => shell.Accounts;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip trayMenu = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 5 * 60 * 1000 };
    private readonly System.Windows.Forms.Timer secondaryTimer = new() { Interval = 150 * 1000 };
    private readonly CancellationTokenSource lifetime = new();
    private string statusText;
    private bool refreshing;
    private bool exiting;
    private bool hotkeyRegistered;
    private MiniWidgetForm? mini;
    private readonly bool background;
    private bool pendingRender;
    internal bool HasPendingRender => pendingRender;

    public MainForm(AccountStore store, Api api, bool background = false)
    {
        this.store = store; this.api = api; this.background = background;
        statusText = AppStrings.Get("Status.RefreshesEveryFiveMinutes", store.State.Display);
        usage = new UsageService(api); login = new ProviderLogin(api);
        Func<IReadOnlyDictionary<Guid, AccountStatus>> statusSnapshot = () => statuses.ToDictionary(
            kv => kv.Key,
            kv => new AccountStatus { Snapshot = kv.Value.Snapshot, FetchedAt = kv.Value.FetchedAt, Error = kv.Value.Error, RetryAfter = kv.Value.RetryAfter });
        companionBridge = new CompanionBridgeServer(store, statusSnapshot);
        bluetoothCompanion = new BluetoothCompanionServer(store, statusSnapshot);
        lanCompanion = new LanCompanionServer(store, statusSnapshot);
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
        shell.DisplayChanged += () => { statusText = IdleStatusText(); ApplyAppearance(); Render(); };
        shell.CompanionChanged += SyncCompanion;
        shell.CompanionPairRequested = () => companionBridge.StartPairing();
        shell.CompanionRevokeRequested = () =>
        {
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
        shell.DragRequested += () => { WindowsIntegration.ReleaseCapture(); WindowsIntegration.SendMessage(Handle, 0x00A1, 2, 0); };
        ApplyAppearance(resize: true);
        tray = new NotifyIcon { Icon = Icon, Text = "OpenUsage", Visible = true, ContextMenuStrip = trayMenu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Toggle(); };
        tray.BalloonTipClicked += (_, _) => ShowPanel();
        foreach (var view in new[] { dashboard, accounts })
        {
            view.AddRequested += AddAccount;
            view.SignInAgainRequested += SignInAgain;
            view.RenameRequested += Rename;
            view.RemoveRequested += Remove;
            view.LayoutChanged += () => { shell.RefreshPreferences(); Render(); };
        }
        timer.Tick += (_, _) => _ = RefreshAsync();
        secondaryTimer.Tick += (_, _) => { secondaryTimer.Stop(); _ = RefreshSecondaryAsync(); };
        Shown += (_, _) =>
        {
            if (background) Hide();
            timer.Start();
            _ = RefreshAsync();
        };
        FormClosing += (_, e) =>
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            else { AppLog.Event($"Exit reason={e.CloseReason} requested={exiting}"); lifetime.Cancel(); }
        };
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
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
        if (IsDisposed || !Visible) return;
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
    private async void SignInAgain(Account account)
    {
        timer.Stop();
        secondaryTimer.Stop();
        var credentialUpdated = false;
        try
        {
            using var dialog = new AddAccountForm(store, api, account);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.ReauthenticatedCredential is not { } credential) return;
            while (refreshing && !lifetime.IsCancellationRequested)
                await Task.Delay(100, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            var latest = store.State.Accounts.FirstOrDefault(saved => saved.Id == account.Id)
                ?? throw new ProviderException(AppStrings.Get("Main.AccountRemovedError", store.State.Display));
            store.Replace(latest with { Credential = credential });
            credentialUpdated = true;
            store.Edit(state => state.RetryAfter.Remove(account.Id));
            if (statuses.TryGetValue(account.Id, out var state))
            {
                state.Error = null;
                state.RetryAfter = null;
                state.FetchedAt = null;
            }
            Render();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { AppLog.Error("SignInAgain", error, account.Id); ShowError(error); }
        finally
        {
            if (!refreshing && !lifetime.IsCancellationRequested)
            {
                secondaryTimer.Start();
                timer.Start();
            }
        }
        if (credentialUpdated) usage.ForgetAccount(account.Id);
        if (credentialUpdated && !lifetime.IsCancellationRequested && store.State.Accounts.Any(saved => saved.Id == account.Id))
            await RefreshAsync(force: true, onlyAccountId: account.Id);
    }
    private void Rename(Account account)
    {
        var display = store.State.Display;
        using var dialog = new Form { Text = AppStrings.Get("Main.Rename.Title", display), ClientSize = new Size(390, 185), AutoScaleMode = AutoScaleMode.Dpi, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent };
        var content = new System.Windows.Controls.StackPanel { Margin = new System.Windows.Thickness(24) };
        content.Children.Add(DialogSurface.Text(AppStrings.Get("Main.Rename.Label", display), 13));
        var input = new System.Windows.Controls.TextBox { Text = account.Label, MaxLength = 100, Margin = new System.Windows.Thickness(0, 0, 0, 16) };
        System.Windows.Automation.AutomationProperties.SetName(input, AppStrings.Get("Main.Rename.Label", display)); content.Children.Add(input);
        var buttons = new System.Windows.Controls.WrapPanel();
        buttons.Children.Add(DialogSurface.Button(AppStrings.Get("Main.Save", display), () => { if (!string.IsNullOrWhiteSpace(input.Text)) dialog.DialogResult = DialogResult.OK; }, true));
        buttons.Children.Add(DialogSurface.Button(AppStrings.Get("Main.Cancel", display), dialog.Close)); content.Children.Add(buttons);
        DialogSurface.Host(dialog, content, display);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { store.Rename(account.Id, input.Text.Trim()); Render(); }
        catch (Exception error) { AppLog.Error("Rename", error, account.Id); ShowError(error); }
    }
    private void Remove(Account account)
    {
        var display = store.State.Display;
        if (MessageBox.Show(this, AppStrings.Format("Main.Remove.Confirm", display, account.Label), AppStrings.Get("Main.Remove.Title", display), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try
        {
            store.Remove(account.Id);
            usage.ForgetAccount(account.Id);
            if (activeRequests.TryGetValue(account.Id, out var active)) active.Cancel();
            statuses.TryRemove(account.Id, out _);
            Render();
        }
        catch (Exception error) { AppLog.Error("Remove", error, account.Id); ShowError(error); }
    }

    private async Task RefreshAsync(bool force = false, Guid? onlyAccountId = null)
    {
        if (refreshing || lifetime.IsCancellationRequested) return;
        timer.Stop();
        secondaryTimer.Stop();
        refreshing = true; statusText = AppStrings.Get("Footer.Refreshing", store.State.Display); Render();
        try
        {
            foreach (var original in store.State.Accounts.Where(account => onlyAccountId is null || account.Id == onlyAccountId).ToArray())
            {
                if (lifetime.IsCancellationRequested) break;
                var account = store.State.Accounts.FirstOrDefault(a => a.Id == original.Id);
                if (account is null) continue;
                if (!statuses.TryGetValue(account.Id, out var state))
                {
                    statuses[account.Id] = state = new AccountStatus();
                    if (store.State.RetryAfter.TryGetValue(account.Id, out var saved) && saved > DateTimeOffset.UtcNow)
                    {
                        state.RetryAfter = saved;
                        state.Error = AppStrings.Format("Main.RateLimitWaiting", store.State.Display, saved.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(store.State.Display)));
                    }
                }
                if (state.RetryAfter > DateTimeOffset.UtcNow) continue;
                if (!force && state.FetchedAt > DateTimeOffset.UtcNow.AddMinutes(-5)) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                activeRequests[account.Id] = timeout;
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    var credential = account.Credential;
                    string? renewalWarning = null;
                    if (ProviderLogin.NeedsRefresh(account.Kind, credential, DateTimeOffset.UtcNow))
                    {
                        try { credential = await RenewAsync(account, timeout.Token); }
                        catch (Exception error) when (account.Kind == ProviderKind.Cursor && credential.ExpiresAt > DateTimeOffset.UtcNow
                            && !timeout.IsCancellationRequested && error is ProviderException or HttpRequestException or TaskCanceledException)
                        {
                            AppLog.Error("EarlyTokenRenewal", error, account.Id);
                            renewalWarning = AppStrings.Get("Main.EarlyRenewalWarning", store.State.Display);
                        }
                    }
                    UsageSnapshot snapshot;
                    try { snapshot = await usage.FetchAsync(account.Kind, credential, timeout.Token, force, account.Id); }
                    catch (ProviderException error) when (error.StatusCode == 401 && credential.RefreshToken is not null)
                    {
                        var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
                        if (latest is null) continue;
                        credential = await RenewAsync(latest, timeout.Token);
                        snapshot = await usage.FetchAsync(account.Kind, credential, timeout.Token, force, account.Id);
                    }
                    if (!store.State.Accounts.Any(a => a.Id == account.Id)) continue;
                    state.Snapshot = snapshot; state.FetchedAt = DateTimeOffset.UtcNow; state.Error = renewalWarning; state.RetryAfter = null;
                    store.RecordWeekly(account, snapshot, DateTimeOffset.UtcNow);
                    Notify(account, snapshot);
                }
                catch (Exception error)
                {
                    if (lifetime.IsCancellationRequested) break;
                    AppLog.Error("Refresh", error, account.Id);
                    state.Error = AppLog.Friendly(error, store.State.Display);
                    if (error is ProviderException { StatusCode: 429 } limited) SaveBackoff(account, state, limited);
                }
                finally { activeRequests.Remove(account.Id); }
                Render();
            }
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
                secondaryTimer.Start();
                timer.Start();
                Render();
            }
        }
    }
    private async Task RefreshSecondaryAsync()
    {
        if (refreshing || lifetime.IsCancellationRequested) return;
        refreshing = true;
        try
        {
            foreach (var original in store.State.Accounts.Where(a => a.Kind == ProviderKind.Claude).ToArray())
            {
                var account = store.State.Accounts.FirstOrDefault(a => a.Id == original.Id);
                if (account is null || !statuses.TryGetValue(account.Id, out var state) || state.RetryAfter > DateTimeOffset.UtcNow) continue;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                activeRequests[account.Id] = timeout;
                timeout.CancelAfter(TimeSpan.FromMinutes(1));
                try
                {
                    var snapshot = await usage.RefreshSecondaryAsync(account.Kind, account.Credential, timeout.Token, account.Id);
                    if (snapshot is not null && store.State.Accounts.Any(a => a.Id == account.Id)) state.Snapshot = snapshot;
                }
                catch (Exception error)
                {
                    if (lifetime.IsCancellationRequested) break;
                    AppLog.Error("SecondaryRefresh", error, account.Id);
                    state.Error = AppLog.Friendly(error, store.State.Display);
                    if (error is ProviderException { StatusCode: 429 } limited) SaveBackoff(account, state, limited);
                }
                finally { activeRequests.Remove(account.Id); }
            }
        }
        finally { refreshing = false; if (!IsDisposed && !lifetime.IsCancellationRequested) Render(); }
    }
    private void SaveBackoff(Account account, AccountStatus state, ProviderException error)
    {
        state.RetryAfter = error.RetryAfter ?? DateTimeOffset.UtcNow.AddMinutes(account.Kind == ProviderKind.Claude ? 60 : 5);
        try
        {
            if (store.State.Accounts.Any(a => a.Id == account.Id)) store.Edit(s => s.RetryAfter[account.Id] = state.RetryAfter.Value);
        }
        catch (Exception saveError)
        {
            AppLog.Error("SaveBackoff", saveError, account.Id);
            state.Error += AppStrings.Get("Main.BackoffSaveFailed", store.State.Display);
        }
    }
    private async Task<Credential> RenewAsync(Account account, CancellationToken ct)
    {
        var credential = await login.RefreshAsync(account.Kind, account.Credential, ct);
        var latest = store.State.Accounts.FirstOrDefault(a => a.Id == account.Id);
        if (latest is not null) store.Replace(latest with { Credential = credential });
        return credential;
    }
    private void Notify(Account account, UsageSnapshot snapshot)
    {
        foreach (var alert in alertTracker.Evaluate(store, account, snapshot, DateTimeOffset.UtcNow))
        {
            if (mini is not null && store.State.Display.MiniWidget) mini.ShowAlert(account.Kind, alert.Title, alert.Body, alert.Critical);
            else tray.ShowBalloonTip(8000, alert.Title, alert.Body, alert.Critical ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
    }
    internal static int AlertLevel(double remaining) => UsageAlertTracker.AlertLevel(remaining);
    internal void Render()
    {
        if (IsDisposed) return;
        if (Visible)
        {
            pendingRender = false;
            shell.Render(statuses, refreshing, statusText);
        }
        else
        {
            pendingRender = true;
        }
        SyncMini();
        foreach (ToolStripItem item in trayMenu.Items.Cast<ToolStripItem>().ToList()) item.Dispose();
        trayMenu.Items.Clear();
        trayMenu.Items.Add(AppStrings.Get("Main.Tray.Open", store.State.Display), null, (_, _) => ShowPanel());
        trayMenu.Items.Add(AppStrings.Get("Main.Tray.Refresh", store.State.Display), null, (_, _) => _ = RefreshAsync(force: true));
        trayMenu.Items.Add(AppStrings.Get(store.State.Display.MiniWidget ? "Main.Tray.HideMini" : "Main.Tray.ShowMini", store.State.Display), null, (_, _) => ToggleMini());
        trayMenu.Items.Add(new ToolStripSeparator());
        var favorites = new List<string>();
        foreach (var account in store.State.Accounts)
            if (statuses.GetValueOrDefault(account.Id)?.Snapshot is UsageSnapshot snapshot)
                foreach (var metric in store.Ordered(account, snapshot).Where(m => store.IsPinned(account, m)))
                {
                    var text = $"{account.Kind.Name()} · {MetricPresentation.AccountName(account, store.State.Accounts, store.State.Display.HideAccountNames, store.State.Display)} · {metric.Label}: {MetricPresentation.Value(metric, store.State.Display)}";
                    favorites.Add(text);
                    trayMenu.Items.Add(text, null, (_, _) => ShowPanel());
                }
        if (favorites.Count != 0) trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(AppStrings.Get("Main.Tray.Exit", store.State.Display), null, (_, _) => { exiting = true; Close(); });
        var summary = favorites.Count == 0 ? "OpenUsage" : string.Join(" | ", favorites);
        tray.Text = summary.Length > 63 ? summary[..60] + "…" : summary;
    }
    private void Toggle() { if (Visible) Hide(); else ShowPanel(); }
    private void ToggleMini() => EditMini(d => d.MiniWidget = !d.MiniWidget);
    private void EditMini(Action<DisplayPreferences> change)
    {
        try { store.Edit(state => change(state.Display)); shell.RefreshPreferences(); Render(); }
        catch (Exception error) { AppLog.Error("MiniWidget", error); ShowError(error); }
    }
    private void SyncMini()
    {
        if (!store.State.Display.MiniWidget) { if (mini is not null) { mini.Dispose(); mini = null; } return; }
        if (mini is null)
        {
            mini = new MiniWidgetForm(store);
            mini.OpenRequested += ShowPanel; mini.RefreshRequested += () => _ = RefreshAsync(force: true);
            mini.HideRequested += ToggleMini; mini.PreferenceChanged += EditMini;
        }
        mini.Render(statuses, statusText);
    }
    private void ShowPanel()
    {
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
        shell.Render(statuses, refreshing, statusText);
        ApplyAppearance();
    }
    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible) FlushPendingRender();
    }
    private void OnUserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        PresentationTheme.InvalidateSystemThemeCache();
        if (IsDisposed) return;
        if (!IsHandleCreated) { pendingRender = true; return; }
        BeginInvoke(() =>
        {
            if (IsDisposed) return;
            if (Visible)
            {
                shell.Render(statuses, refreshing, statusText);
                ApplyAppearance();
            }
            else
            {
                pendingRender = true;
            }
        });
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        hotkeyRegistered = WindowsIntegration.RegisterHotKey(Handle, 1, 0x4003, (uint)Keys.U);
        statusText = IdleStatusText();
        WindowsIntegration.RoundWindow(Handle);
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam == 1) Toggle();
        base.WndProc(ref m);
        if (m.Msg == 0x0084 && (int)m.Result == 1)
        {
            var point = PointToClient(Cursor.Position);
            var edge = Math.Max(4, DeviceDpi / 24);
            var left = point.X < edge; var right = point.X >= ClientSize.Width - edge;
            var top = point.Y < edge; var bottom = point.Y >= ClientSize.Height - edge;
            if (top && left) m.Result = 13; else if (top && right) m.Result = 14;
            else if (bottom && left) m.Result = 16; else if (bottom && right) m.Result = 17;
            else if (left) m.Result = 10; else if (right) m.Result = 11;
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
    private string IdleStatusText() => hotkeyRegistered
        ? AppStrings.Get("Status.RefreshesEveryFiveMinutes", store.State.Display)
        : AppStrings.Get("Status.ShortcutInUse", store.State.Display);
    private void ShowError(Exception error) => MessageBox.Show(this, AppLog.Friendly(error, store.State.Display), "OpenUsage", MessageBoxButtons.OK, MessageBoxIcon.Error);
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            companionBridge.Dispose();
            bluetoothCompanion.Dispose();
            lanCompanion.Dispose();
            lifetime.Cancel(); timer.Stop(); timer.Dispose(); secondaryTimer.Stop(); secondaryTimer.Dispose();
            if (hotkeyRegistered) WindowsIntegration.UnregisterHotKey(Handle, 1);
            mini?.Dispose();
            tray.Visible = false; tray.Dispose(); trayMenu.Dispose(); lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
