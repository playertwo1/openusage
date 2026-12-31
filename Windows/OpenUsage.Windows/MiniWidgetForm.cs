using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Windows.Forms.Integration;

namespace OpenUsage.Windows;

// A small borderless window the user docks to an edge: drag it, hover for the flyout, right-click for the menu.
public sealed class MiniWidgetForm : Form
{
    private readonly AccountStore store;
    private readonly Func<TimeSpan?>? effectiveRefreshInterval;
    private readonly MiniWidgetView view = new();
    private readonly ElementHost host;
    private readonly FlyoutForm flyout;
    private readonly AlertForm alert = new();
    private const int MaxQueuedAlerts = 10;
    private readonly Queue<PendingAlert> alertQueue = new();
    private PendingAlert? currentAlert;
    private readonly System.Windows.Forms.Timer hover = new() { Interval = 300 };
    private readonly System.Windows.Forms.Timer leave = new() { Interval = 200 };
    private IReadOnlyList<MiniRow> rows = [];
    private DateTimeOffset? updated;
    private string status;
    private bool refreshing;
    private DateTime suppressHoverUntil;
    private (AppLanguage Language, ColorTheme Theme, bool MiniOnTop, bool MiniCollapsed, bool MiniLocked, bool MiniVertical, bool HighContrast, int TextSize, int ThemeVersion)? menuSignature;
    private string? contentSignature;
    private (string? Monitor, double X, double Y, bool Collapsed, bool Enabled, int Dpi, string? ScreenName, Rectangle WorkArea)? placementSignature;
    private (int Width, int Height, int Radius, bool MiniCollapsed, MiniDockEdges DockedEdges)? regionSignature;
    internal int FitCount { get; private set; }
    internal int RegionReplaceCount { get; private set; }
    internal System.Windows.Controls.UserControl? AlertView => alert.CurrentView;
    internal int QueuedAlertCount => alertQueue.Count;
    internal bool IsAlertVisible => alert.Visible;
    internal bool IsFlyoutVisible => flyout.Visible;
    internal bool IsFlyoutKeyboardFocused => flyout.HasKeyboardFocus;
    internal bool IsLeaveTimerEnabled => leave.Enabled;
    internal bool IsHoverTimerEnabled => hover.Enabled;
    internal Rectangle FlyoutBounds => flyout.Bounds;
    internal MiniFlyoutView FlyoutView => flyout.View;
    internal Color FlyoutBackColor => flyout.BackColor;
    internal Color AlertBackColor => alert.BackColor;
    internal int WidgetCreateParamsExStyle => CreateParams.ExStyle;
    internal int FlyoutCreateParamsExStyle => flyout.CreateParamsExStyle;
    internal int AlertCreateParamsExStyle => alert.CreateParamsExStyle;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<Rectangle>? WorkingAreaOverride { get; set; }
    internal DateTimeOffset? LastUpdated => updated;
    internal void SimulateAlertTimeout() => alert.TriggerTimeout();
    internal void SimulateLeaveTick() => OnLeaveTick();
    internal void SimulateFlyoutDeactivate() => flyout.HandleDeactivate();
    public event Action? OpenRequested;
    public event Action? RefreshRequested;
    public event Action? HideRequested;
    public event Action<Action<DisplayPreferences>>? PreferenceChanged;
    public event Action<Account>? SignInAgainRequested;
    public event Action<IReadOnlySet<Guid>>? RefreshAccountsRequested;
    public event Action? ManageRequested;

    public MiniWidgetForm(AccountStore store, Func<TimeSpan?>? effectiveRefreshInterval = null)
    {
        this.store = store;
        this.effectiveRefreshInterval = effectiveRefreshInterval;
        status = AppStrings.RefreshStatusText(store.State.Display, effectiveRefreshInterval?.Invoke());
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
        PresentationTheme.Apply(view, store.State.Display);
        host = new ElementHost { Dock = DockStyle.Fill, Child = view };
        SyncHostSurface(this, host, view);
        Controls.Add(host);
        flyout = new FlyoutForm(store, WidgetWorkingArea);
        alert.Clicked += () => { ClearAlertQueue(); alert.Hide(); OpenRequested?.Invoke(); };
        alert.Expired += OnAlertExpired;
        flyout.OpenRequested += () => { flyout.Hide(); OpenRequested?.Invoke(); };
        flyout.SignInAgainRequested += account => { flyout.Hide(); if (SignInAgainRequested is not null) SignInAgainRequested.Invoke(account); else OpenRequested?.Invoke(); };
        flyout.RefreshAccountsRequested += ids => { flyout.Hide(); if (RefreshAccountsRequested is not null) RefreshAccountsRequested.Invoke(ids); else RefreshRequested?.Invoke(); };
        flyout.ManageRequested += () => { flyout.Hide(); if (ManageRequested is not null) ManageRequested.Invoke(); else OpenRequested?.Invoke(); };
        flyout.RefreshRequested += () => RefreshRequested?.Invoke();
        flyout.CloseRequested += CloseFlyoutFromKeyboard;
        flyout.ContentChanged += () => { if (flyout.Visible) PositionFlyout(); };
        flyout.VisibleChanged += (_, _) => { if (flyout.Visible && !flyout.HasKeyboardFocus) leave.Start(); else leave.Stop(); };
        view.PressStarted += BeginDrag;
        view.CollapseRequested += ToggleCollapsed;
        view.FlyoutRequested += () => ShowFlyout(focus: true);
        view.FlyoutCloseRequested += () =>
        {
            if (!flyout.Visible) return false;
            flyout.Hide();
            return true;
        };
        view.HoverStarted += () => { if (Visible && !IsDisposed && !flyout.Visible && DateTime.UtcNow >= suppressHoverUntil) { hover.Stop(); hover.Start(); } };
        hover.Tick += (_, _) => { hover.Stop(); if (Visible && !IsDisposed && Bounds.Contains(Cursor.Position)) ShowFlyout(); };
        leave.Tick += (_, _) => OnLeaveTick();
        menuSignature = MenuSignature(store.State.Display);
        view.ContextMenu = BuildMenu();
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
    }

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x00000080; return p; } }

    private void OnLeaveTick()
    {
        if (!flyout.Visible) { leave.Stop(); return; }
        if (flyout.HasKeyboardFocus) { leave.Stop(); return; }
        if (!Bounds.Contains(Cursor.Position) && !flyout.Bounds.Contains(Cursor.Position))
        {
            flyout.Hide();
            leave.Stop();
        }
    }

    private void CloseFlyoutFromKeyboard()
    {
        var wasFocused = flyout.HasKeyboardFocus;
        flyout.Hide();
        if (wasFocused && Visible && !IsDisposed) Activate();
    }

    internal void InvalidateSignatures()
    {
        menuSignature = null;
        contentSignature = null;
        placementSignature = null;
        regionSignature = null;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        InvalidateSignatures();
    }

    public void Render(IReadOnlyDictionary<Guid, AccountStatus> statuses, string statusText, bool refreshing = false)
        => Render(statuses, statusText, DateTimeOffset.UtcNow, refreshing);

    internal void Render(IReadOnlyDictionary<Guid, AccountStatus> statuses, string statusText, DateTimeOffset now, bool refreshing = false)
    {
        var builtRows = AmbientProjection.BuildRows(store, statuses, now, effectiveRefreshInterval?.Invoke());
        var newestFetchedAt = builtRows
            .Select(r => r.FetchedAt)
            .Where(t => t.HasValue)
            .DefaultIfEmpty(null)
            .Max();
        Render(builtRows, statusText, newestFetchedAt, refreshing);
    }

    internal void Render(IReadOnlyList<MiniRow> prebuiltRows, string statusText, DateTimeOffset? newestFetchedAt, bool refreshing = false)
    {
        var display = store.State.Display;
        var opacity = display.SoftTransparency && !System.Windows.SystemParameters.HighContrast ? .90 : 1;
        if (Opacity != opacity) Opacity = opacity;
        rows = prebuiltRows;
        updated = newestFetchedAt;
        status = statusText;
        this.refreshing = refreshing;
        var screen = SavedScreen();
        var dockedEdges = display.MiniCollapsed && screen is not null
            ? SavedDockEdges(display, screen.WorkingArea, Size, DeviceDpi / 96d)
            : MiniDockEdges.None;
        var signature = MenuSignature(display);
        if (signature != menuSignature)
        {
            menuSignature = signature;
            view.ContextMenu = BuildMenu();
        }
        if (TopMost != display.MiniOnTop) TopMost = display.MiniOnTop;
        var nextContentSignature = BuildContentSignature(rows, display, dockedEdges, DeviceDpi);
        var nextPlacementSignature = PlacementSignature(display, screen, DeviceDpi);
        if (nextContentSignature != contentSignature)
        {
            contentSignature = nextContentSignature;
            view.Render(rows, display, dockedEdges);
            SyncHostSurface(this, host, view);
            Fit(dockedEdges);
            placementSignature = nextPlacementSignature;
        }
        else if (nextPlacementSignature != placementSignature || (!Visible && display.MiniWidget))
        {
            placementSignature = nextPlacementSignature;
            Place(Visible || display.MiniWidget);
        }
        if (flyout.Visible)
        {
            var area = WidgetWorkingArea();
            flyout.Render(rows, updated, status, area, this.refreshing);
            PositionFlyout(area);
        }
    }

    // Sizes the window to its content and puts it back inside the work area.
    private void Fit(MiniDockEdges dockedEdges)
    {
        FitCount++;
        view.UpdateLayout();
        view.InvalidateMeasure();
        view.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var scale = DeviceDpi / 96d; var textScale = store.State.Display.TextSize / 100d; var size = view.DesiredSize;
        var wasVisible = Visible;
        var targetSize = new Size((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale));
        if (ClientSize != targetSize) ClientSize = targetSize;
        var radius = (int)Math.Round(16 * scale * textScale);
        var nextRegion = (Width, Height, radius, store.State.Display.MiniCollapsed, dockedEdges);
        if (regionSignature != nextRegion)
        {
            using var path = store.State.Display.MiniCollapsed
                ? DockedPath(new Rectangle(0, 0, Width, Height), radius, dockedEdges)
                : RoundedPath(new Rectangle(0, 0, Width, Height), radius);
            ReplaceRegion(this, path);
            regionSignature = nextRegion;
            RegionReplaceCount++;
        }
        Place(wasVisible || store.State.Display.MiniWidget);
    }

    private static void ReplaceRegion(Form form, GraphicsPath path)
    {
        var previous = form.Region;
        form.Region = new Region(path);
        previous?.Dispose();
    }

    private static Color SurfaceBackColor(System.Windows.FrameworkElement element)
    {
        var brush = PresentationTheme.Brush(element, "Surface") as System.Windows.Media.SolidColorBrush;
        return brush is not null
            ? Color.FromArgb(brush.Color.R, brush.Color.G, brush.Color.B)
            : Color.FromArgb(0x10, 0x11, 0x16);
    }

    private static void SyncHostSurface(Form form, ElementHost host, System.Windows.FrameworkElement element)
    {
        var color = SurfaceBackColor(element);
        if (form.BackColor != color) form.BackColor = color;
        if (host.BackColor != color) host.BackColor = color;
    }

    private static (AppLanguage Language, ColorTheme Theme, bool MiniOnTop, bool MiniCollapsed, bool MiniLocked, bool MiniVertical, bool HighContrast, int TextSize, int ThemeVersion) MenuSignature(DisplayPreferences display) =>
        (display.Language, display.Theme, display.MiniOnTop, display.MiniCollapsed, display.MiniLocked, display.MiniVertical, System.Windows.SystemParameters.HighContrast, display.TextSize, PresentationTheme.SystemThemeVersion);

    private static (string? Monitor, double X, double Y, bool Collapsed, bool Enabled, int Dpi, string? ScreenName, Rectangle WorkArea) PlacementSignature(
        DisplayPreferences display, Screen? screen, int dpi) =>
        (display.MiniMonitor, display.MiniX, display.MiniY, display.MiniCollapsed, display.MiniWidget, dpi, screen?.DeviceName, screen?.WorkingArea ?? Rectangle.Empty);

    internal static string BuildContentSignature(IReadOnlyList<MiniRow> rows, DisplayPreferences display, MiniDockEdges dockedEdges, int dpi)
    {
        const char field = '\u001f';
        const char record = '\u001e';
        var culture = AppStrings.CultureFor(display);
        var sb = new StringBuilder(256);
        sb.Append(AppStrings.ResolveLanguage(display.Language)).Append(field)
          .Append((int)display.Theme).Append(field)
          .Append((int)display.Usage).Append(field)
          .Append(display.TextSize).Append(field)
          .Append(display.MiniCollapsed ? '1' : '0').Append(field)
          .Append(display.MiniVertical ? '1' : '0').Append(field)
          .Append(display.FavoritesOnly ? '1' : '0').Append(field)
          .Append(display.UnifyAccounts ? '1' : '0').Append(field)
          .Append(display.HideAccountNames ? '1' : '0').Append(field)
          .Append((int)display.RefreshInterval).Append(field)
          .Append(display.WarningLeft).Append(field)
          .Append(display.CriticalLeft).Append(field)
          .Append(display.WorkScheduleEnabled ? '1' : '0').Append(field)
          .Append(display.ExcludeWeekends ? '1' : '0').Append(field)
          .Append(display.WorkStartHour).Append(field)
          .Append(display.WorkEndHour).Append(field)
          .Append((int)dockedEdges).Append(field)
          .Append(System.Windows.SystemParameters.HighContrast ? '1' : '0').Append(field)
          .Append(PresentationTheme.SystemThemeVersion).Append(field)
          .Append(dpi);

        static void AppendMetric(StringBuilder builder, Metric? metric, DisplayPreferences prefs)
        {
            if (metric is null) { builder.Append('-'); return; }
            var fill = MetricPresentation.Fill(metric, prefs);
            builder.Append(metric.Label).Append('|')
                   .Append(metric.Value.ToString("R", CultureInfo.InvariantCulture)).Append('|')
                   .Append(metric.Limit?.ToString("R", CultureInfo.InvariantCulture) ?? "").Append('|')
                   .Append(metric.Unit).Append('|')
                   .Append(metric.Text ?? "").Append('|')
                   .Append(fill is double percent ? percent.ToString("0.#", CultureInfo.InvariantCulture) : "").Append('|')
                   .Append(MetricPresentation.Value(metric, prefs));
        }

        foreach (var row in rows)
        {
            sb.Append(record)
              .Append(row.Account.Id.ToString("N")).Append(field)
              .Append((int)row.Account.Kind).Append(field)
              .Append(row.Short).Append(field)
              .Append(row.Alert).Append(field)
              .Append(row.Pace?.RunsOut == true ? '1' : '0').Append(field)
              .Append(row.Error ?? "").Append(field)
              .Append(row.NeedsReauth ? '1' : '0').Append(field)
              .Append(row.IsStale ? '1' : '0').Append(field)
              .Append(row.FetchedAt is DateTimeOffset fetched ? fetched.ToLocalTime().ToString("HH:mm", culture) : "").Append(field)
              .Append(row.Unified?.Count ?? 0).Append(field)
              .Append(row.ErrorCount).Append(field)
              .Append(row.NeedsReauthCount).Append(field)
              .Append(row.StaleCount).Append(field);
            AppendMetric(sb, row.Session, display);
            sb.Append(field);
            AppendMetric(sb, row.Weekly, display);
        }
        return sb.ToString();
    }

    private static GraphicsPath RoundedPath(Rectangle area, int radius)
    {
        return RoundedPath(area, radius, radius, radius, radius);
    }

    private static GraphicsPath DockedPath(Rectangle area, int radius, MiniDockEdges edges)
    {
        var topLeft = radius; var topRight = radius; var bottomRight = radius; var bottomLeft = radius;
        if ((edges & MiniDockEdges.Top) != 0) topLeft = topRight = 0;
        if ((edges & MiniDockEdges.Bottom) != 0) bottomLeft = bottomRight = 0;
        if ((edges & MiniDockEdges.Left) != 0) topLeft = bottomLeft = 0;
        if ((edges & MiniDockEdges.Right) != 0) topRight = bottomRight = 0;
        return RoundedPath(area, topLeft, topRight, bottomRight, bottomLeft);
    }

    private static GraphicsPath RoundedPath(Rectangle area, int topLeft, int topRight, int bottomRight, int bottomLeft)
    {
        var limit = Math.Min(area.Width, area.Height) / 2;
        topLeft = Math.Clamp(topLeft, 0, limit); topRight = Math.Clamp(topRight, 0, limit);
        bottomRight = Math.Clamp(bottomRight, 0, limit); bottomLeft = Math.Clamp(bottomLeft, 0, limit);
        var path = new GraphicsPath();
        path.StartFigure();
        path.AddLine(area.Left + topLeft, area.Top, area.Right - topRight, area.Top);
        if (topRight > 0) path.AddArc(area.Right - 2 * topRight, area.Top, 2 * topRight, 2 * topRight, 270, 90);
        path.AddLine(area.Right, area.Top + topRight, area.Right, area.Bottom - bottomRight);
        if (bottomRight > 0) path.AddArc(area.Right - 2 * bottomRight, area.Bottom - 2 * bottomRight, 2 * bottomRight, 2 * bottomRight, 0, 90);
        path.AddLine(area.Right - bottomRight, area.Bottom, area.Left + bottomLeft, area.Bottom);
        if (bottomLeft > 0) path.AddArc(area.Left, area.Bottom - 2 * bottomLeft, 2 * bottomLeft, 2 * bottomLeft, 90, 90);
        path.AddLine(area.Left, area.Bottom - bottomLeft, area.Left, area.Top + topLeft);
        if (topLeft > 0) path.AddArc(area.Left, area.Top, 2 * topLeft, 2 * topLeft, 180, 90);
        path.CloseFigure(); return path;
    }

    private Screen? SavedScreen()
    {
        var screens = Screen.AllScreens;
        if (screens.Length == 0) return Screen.PrimaryScreen;
        var name = store.State.Display.MiniMonitor;
        return screens.FirstOrDefault(s => s.DeviceName == name) ?? Screen.PrimaryScreen ?? screens[0];
    }

    // Restores the saved spot relative to its monitor's work area, so a changed resolution keeps it on screen.
    public void Place(bool show)
    {
        var screen = SavedScreen();
        if (screen is null) return;
        var display = store.State.Display; var area = screen.WorkingArea;
        var defaultPosition = display.MiniX < 0 && display.MiniY < 0;
        var x = display.MiniCollapsed && defaultPosition ? area.Left + (area.Width - Width) / 2
            : display.MiniX < 0 ? area.Right - Width - 16 : area.Left + (int)Math.Round(display.MiniX * Math.Max(0, area.Width - Width));
        var y = display.MiniCollapsed && defaultPosition ? area.Top
            : display.MiniY < 0 ? area.Top + 16 : area.Top + (int)Math.Round(display.MiniY * Math.Max(0, area.Height - Height));
        if (display.MiniCollapsed)
        {
            var edges = SavedDockEdges(display, area, Size, DeviceDpi / 96d);
            if ((edges & MiniDockEdges.Left) != 0) x = area.Left;
            else if ((edges & MiniDockEdges.Right) != 0) x = area.Right - Width;
            if ((edges & MiniDockEdges.Top) != 0) y = area.Top;
            else if ((edges & MiniDockEdges.Bottom) != 0) y = area.Bottom - Height;
        }
        Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        if (show && !Visible) Show();
    }

    private static MiniDockEdges SavedDockEdges(DisplayPreferences display, Rectangle area, Size size, double scale)
    {
        if (display.MiniX < 0 && display.MiniY < 0) return MiniDockEdges.Top;
        var edges = MiniDockEdges.None;
        var reach = 32 * scale;
        var xRange = Math.Max(1, area.Width - size.Width);
        var yRange = Math.Max(1, area.Height - size.Height);
        if (display.MiniX is >= 0 and <= 1)
        {
            if (display.MiniX * xRange <= reach) edges |= MiniDockEdges.Left;
            else if ((1 - display.MiniX) * xRange <= reach) edges |= MiniDockEdges.Right;
        }
        if (display.MiniY is >= 0 and <= 1)
        {
            if (display.MiniY * yRange <= reach) edges |= MiniDockEdges.Top;
            else if ((1 - display.MiniY) * yRange <= reach) edges |= MiniDockEdges.Bottom;
        }
        return edges;
    }

    private void OnDisplaysChanged(object? sender, EventArgs e)
    {
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke(() => { try { Place(Visible); } catch (Exception error) { AppLog.Error("MiniDisplaysChanged", error); } });
    }

    private void BeginDrag()
    {
        flyout.Hide();
        if (store.State.Display.MiniLocked) { ClickWidget(); return; }
        var before = Location;
        WindowsIntegration.ReleaseCapture(); WindowsIntegration.SendMessage(Handle, 0x00A1, 2, 0);
        if (Location == before) { ClickWidget(); return; }
        Snap(); SavePosition();
    }

    private void ClickWidget() => ToggleCollapsed();
    private void ToggleCollapsed()
    {
        hover.Stop(); flyout.Hide();
        suppressHoverUntil = DateTime.UtcNow.AddSeconds(1);
        PreferenceChanged?.Invoke(d => d.MiniCollapsed = !d.MiniCollapsed);
    }

    // Apply magnetism during native dragging, not just after the mouse is released.
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x0216 || m.LParam == IntPtr.Zero) return; // WM_MOVING
        var left = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 0);
        var top = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 4);
        var right = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 8);
        var bottom = System.Runtime.InteropServices.Marshal.ReadInt32(m.LParam, 12);
        var bounds = Rectangle.FromLTRB(left, top, right, bottom);
        var snapped = SnapBounds(bounds, Screen.FromRectangle(bounds).WorkingArea, DeviceDpi / 96d, store.State.Display.MiniCollapsed);
        System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 0, snapped.Left);
        System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 4, snapped.Top);
        System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 8, snapped.Right);
        System.Runtime.InteropServices.Marshal.WriteInt32(m.LParam, 12, snapped.Bottom);
        m.Result = (IntPtr)1;
    }

    public static Rectangle SnapBounds(Rectangle bounds, Rectangle area, double scale, bool flushToEdge = false)
    {
        var reach = (int)Math.Round(32 * scale);
        var gap = flushToEdge ? 0 : (int)Math.Round(6 * scale);
        var x = bounds.Left; var y = bounds.Top;
        if (Math.Abs(x - area.Left) <= reach) x = area.Left + gap;
        else if (Math.Abs(area.Right - bounds.Right) <= reach) x = area.Right - bounds.Width - gap;
        if (Math.Abs(y - area.Top) <= reach) y = area.Top + gap;
        else if (Math.Abs(area.Bottom - bounds.Bottom) <= reach) y = area.Bottom - bounds.Height - gap;
        return new Rectangle(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - bounds.Width)),
            Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height)), bounds.Width, bounds.Height);
    }

    private void Snap()
    {
        Bounds = SnapBounds(Bounds, Screen.FromRectangle(Bounds).WorkingArea, DeviceDpi / 96d, store.State.Display.MiniCollapsed);
    }

    private void SavePosition()
    {
        var screen = Screen.FromRectangle(Bounds); var area = screen.WorkingArea;
        var x = area.Width <= Width ? 0 : (double)(Left - area.Left) / (area.Width - Width);
        var y = area.Height <= Height ? 0 : (double)(Top - area.Top) / (area.Height - Height);
        PreferenceChanged?.Invoke(d => { d.MiniMonitor = screen.DeviceName; d.MiniX = Math.Clamp(x, 0, 1); d.MiniY = Math.Clamp(y, 0, 1); });
    }

    // Opens beside the widget on whichever side has room, always inside the work area.
    public void ShowFlyout(bool focus = false)
    {
        ClearAlertQueue();
        alert.Hide();
        var now = DateTimeOffset.UtcNow;
        var display = store.State.Display;
        var effectiveInterval = effectiveRefreshInterval?.Invoke();
        var currentRows = rows.Select(r =>
            r.FetchedAt is DateTimeOffset fetched
                ? r with { IsStale = r.IsStale || display.IsStale(fetched, now, effectiveInterval) }
                : r).ToList();
        var area = WidgetWorkingArea();
        flyout.Render(currentRows, updated, status, area, refreshing);
        PositionFlyout(area);
        if (focus)
        {
            flyout.Show();
            flyout.FocusContent();
            leave.Stop();
        }
        else
        {
            flyout.ClearKeyboardFocus();
            if (!flyout.Visible) flyout.Show();
            if (flyout.ContainsFocus) flyout.ClearKeyboardFocus();
            leave.Start();
        }
    }

    // A low-usage or quota-reset alert that grows out of the widget, in the widget's own look. Gives way to the hover flyout.
    public void ShowAlert(ProviderKind kind, string title, string text, bool danger)
        => ShowAlert(kind, title, text, danger ? UsageAlertSeverity.Critical : UsageAlertSeverity.Warning);

    public void ShowAlert(ProviderKind kind, string title, string text, UsageAlertSeverity severity)
    {
        var item = new PendingAlert(kind, title, text, severity);
        if (alert.Visible)
        {
            if (currentAlert == item || alertQueue.Contains(item)) return;
            if (alertQueue.Count >= MaxQueuedAlerts) return;
            alertQueue.Enqueue(item);
            return;
        }
        PresentAlert(item);
    }

    private void PresentAlert(PendingAlert item)
    {
        if (flyout.Visible) flyout.Hide();
        currentAlert = item;
        alert.Present(item.Kind, item.Title, item.Text, item.Severity, store.State.Display);
        PositionBeside(alert);
        alert.Show();
    }

    private void OnAlertExpired()
    {
        currentAlert = null;
        if (IsDisposed || alertQueue.Count == 0) return;
        PresentAlert(alertQueue.Dequeue());
    }

    private void ClearAlertQueue()
    {
        alertQueue.Clear();
        currentAlert = null;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible)
        {
            hover.Stop();
            leave.Stop();
            flyout.Hide();
            ClearAlertQueue();
            alert.Hide();
        }
    }

    private Rectangle WidgetWorkingArea() => WorkingAreaOverride?.Invoke() ?? Screen.FromRectangle(Bounds).WorkingArea;

    private void PositionFlyout(Rectangle? workingArea = null) => PositionBeside(flyout, workingArea);

    private void PositionBeside(Form popup, Rectangle? workingArea = null)
    {
        var area = workingArea ?? WidgetWorkingArea(); var size = popup.Size;
        var display = store.State.Display;
        var edges = display.MiniCollapsed ? SavedDockEdges(display, area, Size, DeviceDpi / 96d) : MiniDockEdges.None;
        var vertical = MiniWidgetView.VerticalFor(display, edges);
        int x, y;
        if (vertical)
        {
            x = Right + 8 + size.Width <= area.Right ? Right + 8 : Left - 8 - size.Width; y = Top;
        }
        else
        {
            y = Bottom + 8 + size.Height <= area.Bottom ? Bottom + 8 : Top - 8 - size.Height; x = Left;
        }
        popup.Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - size.Width)), Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - size.Height)));
        popup.TopMost = popup is AlertForm || TopMost;
    }

    private System.Windows.Controls.ContextMenu BuildMenu()
    {
        var display = store.State.Display;
        var menu = new System.Windows.Controls.ContextMenu();
        MiniParts.Apply(menu, display);
        menu.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Raised"); menu.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Foreground");
        System.Windows.Controls.MenuItem Item(string title, Action action, bool? check = null, string? gesture = null)
        {
            var item = new System.Windows.Controls.MenuItem { Header = title, IsCheckable = check.HasValue, IsChecked = check ?? false, InputGestureText = gesture };
            item.Click += (_, _) => action(); return item;
        }
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.AlwaysOnTop", display), () => PreferenceChanged?.Invoke(d => d.MiniOnTop = !d.MiniOnTop), display.MiniOnTop));
        menu.Items.Add(Item(AppStrings.Get(display.MiniCollapsed ? "Mini.Menu.ExpandWidget" : "Mini.Menu.CollapseToIcons", display), ToggleCollapsed));
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.LockPosition", display), () => PreferenceChanged?.Invoke(d => d.MiniLocked = !d.MiniLocked), display.MiniLocked));
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.VerticalLayout", display), () => PreferenceChanged?.Invoke(d => d.MiniVertical = !d.MiniVertical), display.MiniVertical));
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.ShowFlyout", display), () => ShowFlyout(focus: true)));
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.OpenApp", display), () => OpenRequested?.Invoke()));
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.RefreshNow", display), () => RefreshRequested?.Invoke()));
        menu.Items.Add(new System.Windows.Controls.Separator());
        menu.Items.Add(Item(AppStrings.Get("Mini.Menu.HideWidget", display), () => HideRequested?.Invoke()));
        menu.Opened += (_, _) => flyout.Hide();
        return menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { ClearAlertQueue(); Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged; hover.Dispose(); leave.Dispose(); flyout.Dispose(); alert.Dispose(); }
        base.Dispose(disposing);
    }

    private sealed record PendingAlert(ProviderKind Kind, string Title, string Text, UsageAlertSeverity Severity);

    // The flyout shows without stealing focus on hover, and accepts keyboard focus when explicitly activated.
    private sealed class FlyoutForm : Form
    {
        private readonly AccountStore store;
        private readonly Func<Rectangle> workingAreaProvider;
        private readonly MiniFlyoutView content = new();
        private readonly ElementHost host;
        private bool keyboardFocusActive;
        public MiniFlyoutView View => content;
        public bool HasKeyboardFocus => Visible && (ContainsFocus || keyboardFocusActive);
        public int CreateParamsExStyle => CreateParams.ExStyle;
        public event Action? OpenRequested;
        public event Action? RefreshRequested;
        public event Action? ContentChanged;
        public event Action<Account>? SignInAgainRequested;
        public event Action<IReadOnlySet<Guid>>? RefreshAccountsRequested;
        public event Action? ManageRequested;
        public event Action? CloseRequested;
        public FlyoutForm(AccountStore store, Func<Rectangle> workingAreaProvider)
        {
            this.store = store;
            this.workingAreaProvider = workingAreaProvider;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
            PresentationTheme.Apply(content, store.State.Display);
            host = new ElementHost { Dock = DockStyle.Fill, Child = content };
            SyncHostSurface(this, host, content);
            Controls.Add(host);
            content.OpenRequested += () => OpenRequested?.Invoke();
            content.SignInAgainRequested += account => SignInAgainRequested?.Invoke(account);
            content.RefreshAccountsRequested += ids => RefreshAccountsRequested?.Invoke(ids);
            content.ManageRequested += () => ManageRequested?.Invoke();
            content.RefreshRequested += () => RefreshRequested?.Invoke();
            content.CloseRequested += () => CloseRequested?.Invoke();
            content.ContentChanged += () => { FitContent(workingAreaProvider()); ContentChanged?.Invoke(); };
            Deactivate += (_, _) => HandleDeactivate();
            VisibleChanged += (_, _) => { if (!Visible) keyboardFocusActive = false; };
        }
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x00000080; return p; } }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                CloseRequested?.Invoke();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        public void FocusContent()
        {
            keyboardFocusActive = true;
            Activate();
            host.Focus();
            content.FocusFirst();
        }
        public void ClearKeyboardFocus()
        {
            keyboardFocusActive = false;
            ActiveControl = null;
            System.Windows.Input.Keyboard.ClearFocus();
            _ = WindowsIntegration.SetFocus(IntPtr.Zero);
        }
        public void HandleDeactivate()
        {
            var wasFocused = HasKeyboardFocus;
            keyboardFocusActive = false;
            if (Visible && wasFocused) Hide();
        }
        public void Render(IReadOnlyList<MiniRow> rows, DateTimeOffset? updated, string status, Rectangle? workingArea = null, bool refreshing = false)
        {
            content.Render(store, rows, updated, status, refreshing);
            SyncHostSurface(this, host, content);
            FitContent(workingArea ?? workingAreaProvider());
        }
        private void FitContent(Rectangle workingArea)
        {
            var dpiScale = DeviceDpi / 96d;
            var textScale = store.State.Display.TextSize / 100d;
            var maxPixelWidth = Math.Max(1, workingArea.Width - 16);
            var maxPixelHeight = Math.Max(1, workingArea.Height - 16);
            content.MaxHeight = Math.Max(1, maxPixelHeight / (dpiScale * textScale));
            content.MaxWidth = Math.Max(1, maxPixelWidth / (dpiScale * textScale));
            content.UpdateLayout();
            content.InvalidateMeasure();
            content.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = Math.Min(maxPixelWidth, (int)Math.Ceiling(content.DesiredSize.Width * dpiScale));
            var height = Math.Min(maxPixelHeight, (int)Math.Ceiling(content.DesiredSize.Height * dpiScale));
            ClientSize = new Size(Math.Max(1, width), Math.Max(1, height));
            using var path = RoundedPath(new Rectangle(0, 0, Width, Height), (int)Math.Round(14 * dpiScale * textScale)); ReplaceRegion(this, path);
        }
    }

    // The alert bubble: same dark pill, hairline border and type as the widget, with a Success, Warning, or Danger accent. Never takes focus.
    private sealed class AlertForm : Form
    {
        private readonly ElementHost host = new() { Dock = DockStyle.Fill };
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 8000 };
        public event Action? Clicked;
        public event Action? Expired;
        public AlertForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.FromArgb(0x10, 0x11, 0x16); host.BackColor = BackColor; Controls.Add(host);
            timer.Tick += (_, _) => TriggerTimeout();
            VisibleChanged += (_, _) => { timer.Stop(); if (Visible) timer.Start(); };
            _ = Handle; // DeviceDpi is only correct once the window exists, and Present sizes from it
        }
        public void TriggerTimeout()
        {
            timer.Stop();
            Hide();
            Expired?.Invoke();
        }
        public System.Windows.Controls.UserControl? CurrentView { get; private set; }
        public int CreateParamsExStyle => CreateParams.ExStyle;
        protected override bool ShowWithoutActivation => true;
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; } }
        public void Present(ProviderKind kind, string title, string text, UsageAlertSeverity severity, DisplayPreferences display)
        {
            var view = new System.Windows.Controls.UserControl(); MiniParts.Apply(view, display);
            SyncHostSurface(this, host, view);
            var accent = new System.Windows.Controls.Border { Width = 3, CornerRadius = new System.Windows.CornerRadius(2), Margin = new System.Windows.Thickness(0, 1, 10, 1) };
            var accentBrush = severity switch
            {
                UsageAlertSeverity.Critical => "Danger",
                UsageAlertSeverity.Success => "Success",
                _ => "Warning"
            };
            accent.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, accentBrush);
            var iconBadge = new System.Windows.Controls.Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new System.Windows.CornerRadius(7),
                BorderThickness = new System.Windows.Thickness(1),
                Margin = new System.Windows.Thickness(0, 0, 8, 0),
                VerticalAlignment = System.Windows.VerticalAlignment.Top,
                Child = PresentationTheme.ProviderIcon(kind, 14)
            };
            iconBadge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Raised");
            iconBadge.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "MiniDivider");
            var heading = new System.Windows.Controls.StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            heading.Children.Add(MiniParts.Text(title, 11.5, "Foreground", true));
            var body = MiniParts.Text(text, 10.5, "Muted"); body.TextTrimming = System.Windows.TextTrimming.None; body.TextWrapping = System.Windows.TextWrapping.Wrap; body.MaxWidth = 240; body.VerticalAlignment = System.Windows.VerticalAlignment.Top; body.Margin = new System.Windows.Thickness(0, 3, 0, 0);
            var stack = new System.Windows.Controls.StackPanel(); stack.Children.Add(heading); stack.Children.Add(body);
            var row = new System.Windows.Controls.Grid();
            row.ColumnDefinitions.Add(new() { Width = System.Windows.GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = System.Windows.GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = System.Windows.GridLength.Auto });
            System.Windows.Controls.Grid.SetColumn(iconBadge, 1);
            System.Windows.Controls.Grid.SetColumn(stack, 2);
            row.Children.Add(accent);
            row.Children.Add(iconBadge);
            row.Children.Add(stack);
            var pill = new System.Windows.Controls.Border { CornerRadius = new System.Windows.CornerRadius(12), BorderThickness = new System.Windows.Thickness(1), Padding = new System.Windows.Thickness(12, 10, 12, 10), Child = row, Cursor = System.Windows.Input.Cursors.Hand };
            pill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "Surface");
            pill.SetResourceReference(System.Windows.Controls.Border.BorderBrushProperty, "Border");
            pill.MouseLeftButtonDown += (_, _) => Clicked?.Invoke();
            System.Windows.Automation.AutomationProperties.SetName(pill, $"{title}. {text}");
            view.Content = pill; CurrentView = view; host.Child = view;
            var dpiScale = DeviceDpi / 96d;
            var textScale = display.TextSize / 100d;
            view.UpdateLayout();
            view.InvalidateMeasure();
            view.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            ClientSize = new Size((int)Math.Ceiling(view.DesiredSize.Width * dpiScale), (int)Math.Ceiling(view.DesiredSize.Height * dpiScale));
            using var path = RoundedPath(new Rectangle(0, 0, Width, Height), (int)Math.Round(12 * dpiScale * textScale)); ReplaceRegion(this, path);
            timer.Stop(); if (Visible) timer.Start();
        }
        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }
}
