using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using C = System.Windows.Controls;
using P = System.Windows.Controls.Primitives;

namespace OpenUsage.Windows;

public static class UiChecks
{
    public static void Run(string directory, string? renderPath = null)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { CheckUi(directory, renderPath); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("Windows UI Regression Checks Failed", failure);
    }

    // Opens the real MainForm over an empty store, so no account data is touched, and photographs the screen under it.
    public static void WindowSmoke(string directory, string path)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var api = new Api();
                using var form = new MainForm(new AccountStore(Path.Combine(directory, "window")), api);
                form.StartPosition = System.Windows.Forms.FormStartPosition.Manual; form.Location = new System.Drawing.Point(80, 80);
                form.TopMost = true; form.Show(); form.Activate();
                for (var i = 0; i < 30; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(50); }
                Check(form.Height <= System.Windows.Forms.Screen.FromRectangle(form.Bounds).WorkingArea.Height, "Content Fit Must Stay Inside The Monitor");
                var host = form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
                var shell = (ShellView)host.Child;
                Check(!Descendants(shell).OfType<C.ScrollViewer>().Any(s => s.ScrollableHeight > 1), "A Fitting Empty Panel Must Not Require Scrolling");
                using var shot = new System.Drawing.Bitmap(form.Width, form.Height);
                using (var graphics = System.Drawing.Graphics.FromImage(shot)) graphics.CopyFromScreen(form.Location, System.Drawing.Point.Empty, form.Size);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!); shot.Save(path);
                Console.WriteLine($"Window Smoke: Size={form.Width}x{form.Height}");
                var miniStore = new AccountStore(Path.Combine(directory, "mini"));
                var one = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only"));
                miniStore.Add(one); miniStore.Edit(s => { s.Display.MiniWidget = true; s.Display.MiniCollapsed = false; s.Display.MiniX = .5; s.Display.MiniY = .3; });
                var miniStatuses = new Dictionary<Guid, AccountStatus> { [one.Id] = new() { Snapshot = new("Max", [new("Session", 34, ResetsAt: DateTimeOffset.UtcNow.AddHours(3)), new("Weekly", 83, ResetsAt: DateTimeOffset.UtcNow.AddDays(4))]), FetchedAt = DateTimeOffset.UtcNow } };
                using var widget = new MiniWidgetForm(miniStore);
                widget.PreferenceChanged += change => { miniStore.Edit(s => change(s.Display)); widget.Render(miniStatuses, "Fixture usage"); };
                widget.Render(miniStatuses, "Refreshes every five minutes"); widget.ShowFlyout();
                for (var i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(50); }
                var union = System.Drawing.Rectangle.Union(widget.Bounds, System.Drawing.Rectangle.FromLTRB(widget.Left, widget.Bottom, widget.Left + 420, widget.Bottom + 260));
                using var miniShot = new System.Drawing.Bitmap(union.Width, union.Height);
                using (var graphics = System.Drawing.Graphics.FromImage(miniShot)) graphics.CopyFromScreen(union.Location, System.Drawing.Point.Empty, union.Size);
                miniShot.Save(Path.ChangeExtension(path, ".mini.png"));
                Console.WriteLine($"Mini Widget Smoke: Visible={widget.Visible} Bounds={widget.Bounds}");
                var widgetView = (MiniWidgetView)widget.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                Click(Descendants(widgetView).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Collapse Mini Widget"));
                Check(miniStore.State.Display.MiniCollapsed && widget.Width > widget.Height, "The Real Widget Must Resize To A Horizontal Icon Pill When Collapsed");
                widget.ShowFlyout();
                Check(miniStore.State.Display.MiniCollapsed && widget.Width > widget.Height, "Opening The Hover Panel Must Keep The Icon Pill Collapsed");
                Console.WriteLine($"Collapsed Widget Smoke: Size={widget.Width}x{widget.Height}");
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) throw new Exception("Window Smoke Failed", failure);
    }

    private static void CheckUi(string directory, string? renderPath)
    {
        var toggleStore = new AccountStore(directory);
        toggleStore.Edit(s => { s.Display.MiniCollapsed = true; s.Display.MiniLocked = true; s.Display.Language = AppLanguage.En; });
        using (var widget = new MiniWidgetForm(toggleStore))
        {
            widget.PreferenceChanged += change => { toggleStore.Edit(s => change(s.Display)); widget.Render(new Dictionary<Guid, AccountStatus>(), "Fixture"); };
            widget.Render(new Dictionary<Guid, AccountStatus>(), "Fixture");
            var host = widget.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
            var view = (MiniWidgetView)host.Child;
            void Press()
            {
                if (view.Content is C.Button button)
                {
                    var args = new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
                    button.RaiseEvent(args);
                    Check(args.Handled, "Mouse Press On Collapsed Icon Pill Must Be Handled By Drag Handler");
                    return;
                }
                ((C.Border)view.Content).RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            }
            Press();
            Check(!toggleStore.State.Display.MiniCollapsed, "Clicking The Icon Pill Must Expand The Widget");
            Check(widget.Width > widget.Height, "Expansion Must Resize The Visible Widget Without A Refresh");
            Press();
            Check(toggleStore.State.Display.MiniCollapsed && widget.Width > widget.Height,
                "Clicking The Expanded Widget Must Restore The Icon Pill");
            var expand = view.ContextMenu.Items.OfType<C.MenuItem>().Single(item => Equals(item.Header, "Expand widget"));
            expand.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
            Check(!toggleStore.State.Display.MiniCollapsed && widget.Width > widget.Height,
                "Expand Widget Menu Must Resize Immediately Without Refresh Now");
            var menuBeforeNoOpRender = view.ContextMenu;
            widget.Render(new Dictionary<Guid, AccountStatus>(), "Fixture");
            Check(ReferenceEquals(menuBeforeNoOpRender, view.ContextMenu),
                "Repeated MiniWidgetForm.Render With Unchanged Preferences Must Not Rebuild ContextMenu");
            Click(Descendants(view).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Collapse Mini Widget"));
            Check(toggleStore.State.Display.MiniCollapsed && widget.Width > widget.Height,
                "Minus Button Must Immediately Restore The Icon Pill Size");
            Check(!ReferenceEquals(menuBeforeNoOpRender, view.ContextMenu),
                "MiniWidgetForm.Render Must Rebuild ContextMenu When Menu Preferences Change");
        }
        var closeStore = new AccountStore(Path.Combine(directory, "close"));
        closeStore.Edit(s => s.Display.Language = AppLanguage.En);
        using (var api = new Api())
        using (var form = new MainForm(closeStore, api))
        {
            form.Show();
            var host = form.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
            var close = Descendants((ShellView)host.Child).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == "Hide OpenUsage");
            close.RaiseEvent(new RoutedEventArgs(C.Button.ClickEvent));
            Check(!form.Visible && !form.IsDisposed, "Close Button Must Hide The Window Without Exiting");
            form.Show();
            form.Close();
            Check(!form.Visible && !form.IsDisposed, "System Close Must Keep The App Available In The Tray");
            form.Show();
            Check(form.Visible && form.Icon is not null, "Hidden Window Must Reopen With Its Application Icon");
        }
        var workArea = new System.Drawing.Rectangle(-1920, 0, 1920, 1040);
        var corner = MiniWidgetForm.SnapBounds(new(-1910, 20, 200, 60), workArea, 1);
        Check(corner.Left == -1914 && corner.Top == 6, "Mini Must Snap To Both Edges At A Corner On A Negative-Origin Monitor");
        var bottom = MiniWidgetForm.SnapBounds(new(-225, 950, 200, 60), workArea, 1.5);
        Check(bottom.Right == -9 && bottom.Bottom == 1031, "Mini Magnetism Must Respect DPI And The Taskbar Work Area");
        var flushCorner = MiniWidgetForm.SnapBounds(new(-1910, 20, 140, 40), workArea, 1, flushToEdge: true);
        Check(flushCorner.Left == workArea.Left && flushCorner.Top == workArea.Top, "The Icon Notch Must Touch Both Edges At A Corner");
        var flushRight = MiniWidgetForm.SnapBounds(new(-50, 500, 40, 130), workArea, 1, flushToEdge: true);
        Check(flushRight.Right == workArea.Right, "A Side Icon Pill Must Touch The Screen Edge");
        var free = new System.Drawing.Rectangle(-1000, 400, 200, 60);
        Check(MiniWidgetForm.SnapBounds(free, workArea, 1) == free, "Mini Must Move Freely Away From Edges");
        var dockStore = new AccountStore(Path.Combine(directory, "docks"));
        var dockAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Fixture", new Credential("fixture-only"));
        dockStore.Add(dockAccount);
        dockStore.Edit(s => { s.Display.MiniCollapsed = true; s.Display.MiniX = 0; s.Display.MiniY = 0.5; });
        var dockStatuses = new Dictionary<Guid, AccountStatus>
        {
            [dockAccount.Id] = new() { Snapshot = new("Max", [new("Session", 20), new("Weekly", 40)]) }
        };
        using (var dockWidget = new MiniWidgetForm(dockStore))
        {
            dockWidget.Render(dockStatuses, "Fixture");
            var dockArea = System.Windows.Forms.Screen.FromRectangle(dockWidget.Bounds).WorkingArea;
            Check(dockWidget.Left == dockArea.Left && dockWidget.Height > dockWidget.Width, "Saved Left Dock Must Be Fully Visible And Vertical");
            void PlaceAt(double x, double y)
            {
                dockStore.Edit(s => { s.Display.MiniX = x; s.Display.MiniY = y; });
                dockWidget.Render(dockStatuses, "Fixture");
            }
            PlaceAt(1, 0.5);
            Check(dockWidget.Right == dockArea.Right && dockWidget.Height > dockWidget.Width, "Saved Right Dock Must Be Fully Visible And Vertical");
            PlaceAt(0.5, 0);
            Check(dockWidget.Top == dockArea.Top && dockWidget.Width > dockWidget.Height, "Saved Top Dock Must Be Horizontal And Flush");
            PlaceAt(0.5, 1);
            Check(dockWidget.Bottom == dockArea.Bottom && dockWidget.Width > dockWidget.Height, "Saved Bottom Dock Must Be Horizontal And Flush");
            PlaceAt(0, 0);
            Check(dockWidget.Left == dockArea.Left && dockWidget.Top == dockArea.Top && dockWidget.Width > dockWidget.Height,
                "Saved Top-Left Corner Must Attach On Both Edges");
            PlaceAt(1, 1);
            Check(dockWidget.Right == dockArea.Right && dockWidget.Bottom == dockArea.Bottom && dockWidget.Width > dockWidget.Height,
                "Saved Bottom-Right Corner Must Attach On Both Edges");
        }
        var store = new AccountStore(directory);
        foreach (var existing in store.State.Accounts.ToArray()) store.Remove(existing.Id);
        var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "Personal", new Credential("fixture-only"));
        var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only-claude"));
        store.Add(codex); store.Add(claude);
        store.Edit(s => { s.Display.Theme = ColorTheme.Light; s.Display.Usage = UsageDisplay.Used; s.Display.Language = AppLanguage.En; });
        var now = DateTimeOffset.UtcNow;
        var snapshot = new UsageSnapshot("Pro", [new("Session", 23, ResetsAt: now.AddHours(3)), new("Weekly", 64, ResetsAt: now.AddDays(4)), new("Extra Usage", 100, Unit: "credits")]);
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [codex.Id] = new() { Snapshot = snapshot, FetchedAt = DateTimeOffset.UtcNow },
            [claude.Id] = new() { Snapshot = new("Max", [new("Session", 34), new("Weekly", 83)]), FetchedAt = DateTimeOffset.UtcNow }
        };
        var week = now.AddDays(-3);
        store.Edit(s => s.History[codex.Id] = [new(week.AddHours(8), 9), new(week.AddDays(1).AddHours(8), 30), new(week.AddDays(2).AddHours(8), 52), new(DateTimeOffset.UtcNow.AddHours(-1), 64)]);
        Check(WeeklyPace.From(snapshot.Metrics[1], store.State.History[codex.Id], now)!.Days[1].Used == 21, "Daily Use Must Be The Difference Between Days");
        var shell = new ShellView(store, false);
        shell.Render(statuses, false, "Updated just now · Refreshes every 5 min");
        shell.Dashboard.LayoutChanged += () => { shell.RefreshPreferences(); shell.Render(statuses, false, "Updated just now"); };
        Render(shell, 440, 700, null);
        shell.Measure(new System.Windows.Size(440, double.PositiveInfinity));
        var open = Descendants(shell).OfType<C.Button>().First(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
        Check(open.Focusable && open.IsTabStop && ReferenceEquals(open.FocusVisualStyle, shell.TryFindResource("FocusRing")),
            "Overview Account Header Must Be A Focusable Button With FocusRing");
        Check(open.ContextMenu is not null, "Overview Account Header Must Preserve Its Row Context Menu");
        Check(AutomationProperties.GetItemStatus(open) == "Expanded", "Initially Expanded Overview Header Must Report Expanded ItemStatus");
        var secondHeader = Descendants(shell).OfType<C.Button>().First(b => AutomationProperties.GetName(b) == "Claude Work");
        Check(secondHeader.Focusable && secondHeader.IsTabStop && ReferenceEquals(secondHeader.FocusVisualStyle, shell.TryFindResource("FocusRing")),
            "Every Overview Account Header Must Be A Focusable Button With FocusRing");
        Check(AutomationProperties.GetItemStatus(secondHeader) == "Collapsed", "Collapsed Overview Header Must Report Collapsed ItemStatus");
        Click(open);
        shell.Measure(new System.Windows.Size(440, double.PositiveInfinity));
        var collapsedHeight = shell.MeasureContentHeight(440);
        open = Descendants(shell).OfType<C.Button>().First(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
        Check(AutomationProperties.GetItemStatus(open) == "Collapsed", "Collapsing An Overview Header Must Update ItemStatus To Collapsed");
        Click(open);
        shell.Measure(new System.Windows.Size(440, double.PositiveInfinity));
        Check(shell.MeasureContentHeight(440) > collapsedHeight, "Opening A Chart Must Increase The Natural Window Height");
        open = Descendants(shell).OfType<C.Button>().First(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
        Check(AutomationProperties.GetItemStatus(open) == "Expanded", "Re-Expanding An Overview Header Must Update ItemStatus To Expanded");
        Render(shell, 440, shell.MeasureContentHeight(440), renderPath);
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "23%"), "Usage Values Must Render");
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "Weekly Pace"), "Expanding A Row Must Show The Weekly Pace");
        Check(Descendants(shell).OfType<C.Button>().Count(b => AutomationProperties.GetName(b).Contains(" Personal") || AutomationProperties.GetName(b).Contains(" Work")) == 2, "Every Account Must Have One Row");
        var card = Descendants(shell).OfType<C.Border>().First(b => AutomationProperties.GetName(b) == "Accounts");
        Check(card.ActualWidth >= 370, "Account List Must Fill Available Width");
        Click(Descendants(shell).OfType<C.Button>().First(b => Equals(b.Content, "Remaining")));
        Check(store.State.Display.Usage == UsageDisplay.Remaining, "Remaining Toggle Must Change Display Mode");
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "77%"), "Remaining Must Show Correct Complement");
        Check(new AccountStore(directory).State.Display.Usage == UsageDisplay.Remaining, "Display Mode Must Persist");
        var behind = WeeklyPace.From(new Metric("Weekly", 3, ResetsAt: now.AddHours(77)), [], now)!;
        Check(Math.Round(behind.Expected) == 54 && Math.Round(behind.Delta) == -51 && !behind.RunsOut && behind.Trend == "-51%", "Pace Behind The Even Line");
        var ahead = WeeklyPace.From(new Metric("Weekly", 55, ResetsAt: now.AddHours(115)), [], now)!;
        Check(Math.Round(ahead.Expected) == 32 && Math.Round(ahead.Delta) == 23 && Math.Round(ahead.Projection) == 174 && ahead.RunsOut && Math.Round(ahead.PerDayLeft) == 9, "Pace Ahead Of The Even Line");
        var gravity = MetricPresentation.Window([new("Gemini 5h", 10), new("Gemini", 20), new("Claude 5h", 30), new("Claude Weekly", 40)], false);
        Check(gravity?.Label == "Gemini 5h" && MetricPresentation.Window([new("Gemini 5h", 10), new("Gemini", 20)], true)?.Label == "Gemini", "Antigravity Windows Must Fill The Rings");
        var miniRows = MiniRow.Build(store, statuses);
        Check(miniRows.Select(r => r.Short).SequenceEqual(new[] { "Cx", "C" }), "Mini Widget Labels Must Follow Provider And Account Order");
        Check(new MiniRow(codex, "Cx", new Metric("Session", 90), null, null).Alert == "Danger", "Mini Widget Must Flag Use From 85 Percent");
        store.Edit(s => s.Display.MiniCollapsed = true);
        var iconPill = new MiniWidgetView(); iconPill.Render(miniRows, store.State.Display, MiniDockEdges.Top);
        iconPill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(iconPill.DesiredSize.Width > iconPill.DesiredSize.Height, "A Top Icon Pill Must Stay Horizontal");
        Check(Descendants(iconPill).OfType<C.Viewbox>().Count() == 2 && !Descendants(iconPill).OfType<C.TextBlock>().Any(),
            "Collapsed Mini Must Show One Provider Icon Per Provider Without Text");
        Render(iconPill, iconPill.DesiredSize.Width, iconPill.DesiredSize.Height, Variant(renderPath, "mini-icons"));
        iconPill.Render(miniRows, store.State.Display, MiniDockEdges.Left);
        iconPill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(iconPill.DesiredSize.Height > iconPill.DesiredSize.Width, "A Side Icon Pill Must Turn Vertical");
        var sidePill = Descendants(iconPill).OfType<C.Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Expand Mini Widget"));
        Check(sidePill.Focusable && sidePill.IsTabStop && ReferenceEquals(sidePill.FocusVisualStyle, iconPill.TryFindResource("FocusRing")),
            "Collapsed Icon Pill Must Be A Focusable Button With FocusRing");
        var sideChrome = Descendants(sidePill).OfType<C.Border>().First();
        Check(sideChrome.CornerRadius.TopLeft == 0 && sideChrome.CornerRadius.BottomLeft == 0 && sidePill.BorderThickness.Left == 0,
            "A Side Icon Pill Must Meet The Screen Edge Without A Gap");
        Render(iconPill, iconPill.DesiredSize.Width, iconPill.DesiredSize.Height, Variant(renderPath, "mini-icons-side"));
        store.Edit(s => s.Display.MiniCollapsed = false);
        var pill = new MiniWidgetView(); pill.Render(miniRows, store.State.Display);
        pill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(pill.DesiredSize.Width < 340 && pill.DesiredSize.Height < 65, "Two-Account Mini Must Stay Compact Without Hiding Either Window");
        Render(pill, pill.DesiredSize.Width, pill.DesiredSize.Height, Variant(renderPath, "mini"));
        Check(Descendants(pill).OfType<C.TextBlock>().Any(t => t.Text == "ChatGPT") && Descendants(pill).OfType<C.TextBlock>().Any(t => t.Text == "Claude"), "Mini Widget Must Label Every Account");
        store.Edit(s => s.Display.MiniVertical = true); pill.Render(miniRows, store.State.Display); Render(pill, 200, 180, Variant(renderPath, "mini-vertical")); store.Edit(s => s.Display.MiniVertical = false);
        var flyout = new MiniFlyoutView(); flyout.Render(store, miniRows, DateTimeOffset.UtcNow, "Refreshes every five minutes");
        Render(flyout, 420, 220, Variant(renderPath, "mini-flyout"));
        Check(Descendants(flyout).OfType<C.TextBlock>().Any(t => t.Text == "Open OpenUsage ↗"), "Flyout Must Offer To Open The App");
        var openAppButton = Descendants(flyout).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Open OpenUsage");
        Check(openAppButton.Focusable && openAppButton.IsTabStop && openAppButton.FocusVisualStyle is not null, "Flyout Open App Control Must Be Focusable With Visible Focus Ring");
        var flyoutOpenRequested = false;
        flyout.OpenRequested += () => flyoutOpenRequested = true;
        Click(openAppButton);
        Check(flyoutOpenRequested, "Clicking Flyout Open App Button Must Trigger OpenRequested");
        flyout.Measure(new System.Windows.Size(402, double.PositiveInfinity));
        var closedFlyoutHeight = flyout.DesiredSize.Height;
        var codexFlyoutButton = Descendants(flyout).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Weekly Chart Personal");
        Check(!Descendants(flyout).OfType<C.Button>().Any(b => AutomationProperties.GetName(b).Contains(codex.Id.ToString(), StringComparison.OrdinalIgnoreCase) || AutomationProperties.GetName(b).Contains(claude.Id.ToString(), StringComparison.OrdinalIgnoreCase)),
            "Flyout Row Accessible Names Must Never Expose Account GUIDs");
        Check(AutomationProperties.GetItemStatus(codexFlyoutButton) == "Collapsed", "Collapsed Flyout Row Must Report Collapsed ItemStatus");
        Click(codexFlyoutButton);
        Render(flyout, 402, 420, null);
        flyout.Measure(new System.Windows.Size(402, double.PositiveInfinity));
        Check(flyout.DesiredSize.Height > closedFlyoutHeight && Descendants(flyout).OfType<C.Canvas>().Any(c => AutomationProperties.GetName(c).StartsWith("Weekly pace chart:")), "Clicking A Flyout Account Must Expand Its Real Weekly Chart");
        Check(AutomationProperties.GetItemStatus(Descendants(flyout).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Weekly Chart Personal")) == "Expanded", "Expanded Flyout Row Must Report Expanded ItemStatus");
        Render(flyout, 402, flyout.DesiredSize.Height, Variant(renderPath, "flyout-chart"));
        Click(Descendants(flyout).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Weekly Chart Work"));
        Render(flyout, 402, 420, null);
        Check(!Descendants(flyout).OfType<C.Canvas>().Any(c => AutomationProperties.GetName(c).StartsWith("Weekly pace chart:")) && Descendants(flyout).OfType<C.TextBlock>().Any(t => t.Text.StartsWith("No weekly window with")), "A Second Account Must Replace The Open Chart And Explain Missing Reset Data");
        store.Edit(s => s.Display.HideAccountNames = true);
        flyout.Render(store, miniRows, DateTimeOffset.UtcNow, "Refreshes every five minutes");
        Render(flyout, 420, 220, null);
        Check(Descendants(flyout).OfType<C.Button>().Count(b => AutomationProperties.GetName(b) == "Weekly Chart Account 1") == 2,
            "Flyout Row Accessible Names Must Use Anonymized Labels When HideAccountNames Is Enabled");
        Check(!Descendants(flyout).OfType<C.Button>().Any(b => AutomationProperties.GetName(b).Contains("Personal") || AutomationProperties.GetName(b).Contains("Work") || AutomationProperties.GetName(b).Contains(codex.Id.ToString(), StringComparison.OrdinalIgnoreCase)),
            "Flyout Row Accessible Names Must Hide Real Account Names And GUIDs When HideAccountNames Is Enabled");
        store.Edit(s => s.Display.HideAccountNames = false);
        var balance = new Metric("Balance", 12, Unit: "usd");
        Check(MetricPresentation.Value(balance, store.State.Display) == balance.Display, "Balance Must Not Be Reversed Or Estimated");
        Check(MetricPresentation.Value(new("Cost", 12, 20, "usd"), store.State.Display) == "$8.00 left", "Bounded Usage Can Show Remaining");
        Check(MetricPresentation.Fill(new("Session", 23), store.State.Display) == 77, "Bar Must Match Remaining Value");
        Check(MetricPresentation.Reset(now.AddMinutes(30), new() { Language = AppLanguage.En }, now) == "Resets in 30m", "Reset Countdown");
        Check(MetricPresentation.Reset(now.AddMinutes(-1), new() { Language = AppLanguage.En }, now) == "Reset due", "Expired Reset Label");
        Check(Descendants(pill).OfType<C.TextBlock>().Any(t => t.Text == "5h") && Descendants(pill).OfType<C.TextBlock>().Any(t => t.Text == "Week"), "Expanded Mini Must Label Its Usage Windows");
        Check(!Descendants(pill).OfType<System.Windows.Shapes.Ellipse>().Any(), "Mini Must Not Draw Alert Dots");
        var collapsed = false;
        pill.CollapseRequested += () => { store.Edit(s => s.Display.MiniCollapsed = !s.Display.MiniCollapsed); collapsed = true; };
        Click(Descendants(pill).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Collapse Mini Widget"));
        Check(collapsed && new AccountStore(directory).State.Display.MiniCollapsed, "Collapse Button Must Persist The Provider Icon Mode");
        pill.Render(miniRows, store.State.Display, MiniDockEdges.Top);
        pill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(pill, pill.DesiredSize.Width, pill.DesiredSize.Height, Variant(renderPath, "mini-icons-accounts"));
        Check(Descendants(pill).OfType<C.Viewbox>().Count() == 2 && !Descendants(pill).OfType<C.TextBlock>().Any(), "Provider Icon Mode Must Show Marks Without Usage Text");
        var iconPillButton = Descendants(pill).OfType<C.Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Expand Mini Widget"));
        Check(iconPillButton.Focusable && iconPillButton.IsTabStop && ReferenceEquals(iconPillButton.FocusVisualStyle, pill.TryFindResource("FocusRing")),
            "Collapsed Icon Pill Must Be A Focusable Button With FocusRing");
        var pillHovered = false; pill.HoverStarted += () => pillHovered = true;
        iconPillButton.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.MouseEnterEvent });
        Check(pillHovered, "Hovering The Icon Pill Must Request The Usage Panel");
        var pressCount = 0; var collapseCount = 0;
        pill.PressStarted += () => pressCount++;
        pill.CollapseRequested += () => collapseCount++;
        var mouseDown = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        iconPillButton.RaiseEvent(mouseDown);
        Check(pressCount == 1 && mouseDown.Handled && collapseCount == 0 && store.State.Display.MiniCollapsed,
            "Mouse Press On Icon Pill Must Trigger Drag Handling Without Double-Toggling Via Click");
        using (var inputSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Fixture Input")))
        {
            iconPillButton.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
            Check(!store.State.Display.MiniCollapsed && collapseCount == 1, "The Icon Pill Must Expand With Enter Activation");
            store.Edit(s => s.Display.MiniCollapsed = true);
            pill.Render(miniRows, store.State.Display, MiniDockEdges.Top);
            pill.UpdateLayout();
            pill.InvalidateMeasure();
            pill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            iconPillButton = Descendants(pill).OfType<C.Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Expand Mini Widget"));
            iconPillButton.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Space) { RoutedEvent = UIElement.KeyDownEvent });
            iconPillButton.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Space) { RoutedEvent = UIElement.KeyUpEvent });
            Check(!store.State.Display.MiniCollapsed && collapseCount == 2, "The Icon Pill Must Expand With Space Activation");
            store.Edit(s => s.Display.MiniCollapsed = true);
            pill.Render(miniRows, store.State.Display, MiniDockEdges.Top);
            pill.UpdateLayout();
            pill.InvalidateMeasure();
            pill.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            iconPillButton = Descendants(pill).OfType<C.Button>().Single(b => AutomationProperties.GetName(b).StartsWith("Expand Mini Widget"));
            Click(iconPillButton);
            Check(!store.State.Display.MiniCollapsed && collapseCount == 3, "The Icon Pill Must Expand With UIA Click Invocation");
        }
        shell.Navigate("Settings"); Render(shell, 440, 700, Variant(renderPath, "settings"));
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "Settings") && !Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "Make It Yours"), "Settings Must Use The Short Title");
        shell.Navigate("Settings", SettingsTab.Display); Render(shell, 440, 700, null);
        var resetTimes = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Reset Times");
        resetTimes.SelectedIndex = 1;
        Check(store.State.Display.Reset == ResetDisplay.Exact, "Settings Must Persist Reset Times");
        var warningChoice = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Warning");
        var criticalChoice = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Critical");
        criticalChoice.SelectedIndex = 4; // 25%
        warningChoice.SelectedIndex = 0; // 20% -> pushes Critical to 15%
        Check(store.State.Display.WarningLeft == 20 && store.State.Display.CriticalLeft == 15, "Priority Limits Must Persist And Push");
        Check(MetricPresentation.Severity(81, store.State.Display) == "Warning" && MetricPresentation.Severity(86, store.State.Display) == "Danger", "Configured Priority Limits Must Drive Severity");
        store.Edit(s => { s.Display.SetWarningLeft(DisplayPreferences.DefaultWarningLeft); s.Display.SetCriticalLeft(DisplayPreferences.DefaultCriticalLeft); });
        shell.RefreshPreferences();
        Render(shell, 440, 700, null);
        var workScheduleToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Use Work Schedule");
        var excludeWeekendsToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Exclude Weekends");
        var workStartChoice = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Workday Starts");
        var workEndChoice = Descendants(shell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Workday Ends");
        FrameworkElement[] workScheduleDependents = [excludeWeekendsToggle, workStartChoice, workEndChoice];
        Check(workScheduleToggle.IsEnabled && workScheduleToggle.IsChecked == false, "Work Schedule Toggle Must Start Enabled And Off");
        Check(workScheduleDependents.All(c => !c.IsEnabled) && workScheduleDependents.All(c => c.Parent is C.Grid row && !row.IsEnabled && row.Children[0].Opacity < 1.0),
            "Dependent Work Schedule Controls Must Render Disabled And Muted When Off");
        workScheduleToggle.IsChecked = true;
        Check(store.State.Display.WorkScheduleEnabled, "Enabling Work Schedule Must Persist");
        Check(workScheduleDependents.All(c => c.IsEnabled) && workScheduleDependents.All(c => c.Parent is C.Grid row && row.IsEnabled && row.Children[0].Opacity == 1.0),
            "Enabling Work Schedule Must Immediately Enable And Unmute Dependent Controls");
        workStartChoice.SelectedIndex = 17; // 17:00 -> pushes WorkEndHour to 18:00
        Check(store.State.Display.WorkStartHour == 17 && store.State.Display.WorkEndHour == 18, "Setting Workday Starts At Workday Ends Must Push Workday Ends Up");
        workEndChoice.SelectedIndex = 8; // 09:00 -> pushes WorkStartHour to 08:00
        Check(store.State.Display.WorkStartHour == 8 && store.State.Display.WorkEndHour == 9, "Setting Workday Ends Below Workday Starts Must Push Workday Starts Down");
        workScheduleToggle.IsChecked = false;
        Check(!store.State.Display.WorkScheduleEnabled && workScheduleDependents.All(c => !c.IsEnabled),
            "Disabling Work Schedule Must Persist And Disable Dependent Controls");
        store.Edit(s => { s.Display.ExcludeWeekends = true; s.Display.SetWorkStartHour(DisplayPreferences.DefaultWorkStartHour); s.Display.SetWorkEndHour(DisplayPreferences.DefaultWorkEndHour); });
        shell.RefreshPreferences();
        Render(shell, 440, 700, null);
        var privacy = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Hide Account Names");
        privacy.IsChecked = true;
        Check(store.State.Display.HideAccountNames, "Privacy Toggle Must Persist");
        shell.Navigate("Overview"); shell.Navigate("Accounts"); shell.Navigate("Overview");
        Check(!Descendants(shell.Dashboard).OfType<C.TextBlock>().Any(t => t.Text == "Personal"), "Privacy Must Hide Dashboard Account Names");
        Check(MetricPresentation.AccountName(codex, store.State.Accounts, true, store.State.Display) == "Account 1", "Overview, Tray And Notifications Must Share Anonymous Labels");
        Check(MetricPresentation.AccountName(codex, store.State.Accounts, false, store.State.Display) == "Personal", "Account Label Must Remain Available In Management");
        shell.Navigate("Accounts"); Render(shell, 440, 700, null);
        var providerActions = Descendants(shell.Accounts).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "ChatGPT Provider Actions");
        Check(providerActions.Focusable && providerActions.IsTabStop && providerActions.FocusVisualStyle is not null, "Provider Reordering Must Be Keyboard Reachable With Visible Focus");
        var moveDown = providerActions.ContextMenu.Items.OfType<C.MenuItem>().Single(m => Equals(m.Header, "Move Provider Down"));
        moveDown.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        Check(store.State.Accounts[0].Kind == ProviderKind.Claude, "Provider Menu Commands Must Work Without Mouse Input");
        store.MoveProvider(ProviderKind.Codex, -1);
        shell.Navigate("Accounts"); Render(shell, 440, 700, Variant(renderPath, "accounts"));
        Check(Descendants(shell.Accounts).OfType<C.Button>().Count(b => AutomationProperties.GetName(b).StartsWith("Unstar ")) == 4, "Pin Defaults Must Survive Redesign");
        var shown = Descendants(shell.Accounts).OfType<C.CheckBox>().Where(c => AutomationProperties.GetName(c).EndsWith(" On Dashboard")).ToArray();
        Check(shown.Length == 5 && shown.All(c => c.IsChecked == true), "Every Metric Must Start Shown");
        shown[0].IsChecked = false;
        Check(store.State.Hidden.Count == 1, "Visibility Must Still Be Saved");
        store.Edit(s => { s.Display.Theme = ColorTheme.Dark; s.Display.HideAccountNames = false; s.Hidden.Clear(); });
        shell.RefreshPreferences(); shell.Navigate("Overview"); Render(shell, 440, shell.MeasureContentHeight(440), Variant(renderPath, "dark"));
        Check(((SolidColorBrush)PresentationTheme.Brush(shell, "Background")).Color.R < 80, "Dark Theme Must Actually Apply");
        store.Edit(s => { s.Display.Layout = DashboardLayout.List; s.Display.FavoritesOnly = true; });
        shell.RefreshPreferences(); shell.Render(statuses, false, "Updated just now"); Render(shell, 400, 600, Variant(renderPath, "compact"));
        Check(!Descendants(shell.Dashboard).OfType<C.TextBlock>().Any(t => t.Text == "Extra Usage"), "Favorites Filter Must Exclude Unstarred Metrics");
        store.Edit(s => { s.Display.Theme = ColorTheme.Light; s.Display.TextSize = 125; s.Display.FavoritesOnly = false; s.Display.Layout = DashboardLayout.Cards; });
        shell.RefreshPreferences(); shell.Navigate("Settings"); Render(shell, 500, 700, Variant(renderPath, "large-settings"));
        Check(((ScaleTransform)shell.LayoutTransform).ScaleX == 1.25, "Text Size Must Scale Exactly Once");
        var longAccount = store.State.Accounts.First(a => a.Id == codex.Id) with { Label = "A Very Long Personal Account Name That Must Stay Inside Its Card" };
        store.Replace(longAccount); statuses[codex.Id].Error = "Could not reach the provider. Check your connection and try again.";
        shell.Navigate("Overview"); Render(shell, 500, 700, Variant(renderPath, "error"));
        using (var api = new Api())
        using (var dialog = new AddAccountForm(store, api))
        {
            var surface = dialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render((FrameworkElement)surface, 540, 590, Variant(renderPath, "add-account"));
            Check(Descendants(surface).OfType<C.ComboBox>().Single().Items.Count == Enum.GetValues<ProviderKind>().Length, "Every Provider Must Remain Available In Account Setup");
            Check(Descendants(surface).OfType<C.TextBlock>().Any(t => t.Text == "Claude"), "Closed Provider Selector Must Name Its Default Selection");
            var provider = Descendants(surface).OfType<C.ComboBox>().Single();
            provider.SelectedIndex = Array.IndexOf(Enum.GetValues<ProviderKind>(), ProviderKind.OpenRouter);
            Render((FrameworkElement)surface, 540, 590, Variant(renderPath, "add-api-key"));
            Check(Descendants(surface).OfType<C.TextBlock>().Any(t => t.Text == "OpenRouter"), "Closed Provider Selector Must Show A Changed Selection");
        }
        using (var cancellation = new CancellationTokenSource())
        using (var prompt = new LoginPromptForm(new LoginPrompt("Complete sign-in in your browser, then return here.", AcceptsPastedCode: true), cancellation.Token, store.State.Display))
        {
            var surface = prompt.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render((FrameworkElement)surface, 550, 470, Variant(renderPath, "sign-in"));
            Check(Descendants(surface).OfType<C.TextBox>().Any(t => AutomationProperties.GetName(t) == "Authorization Code"), "Pasted Authorization Code Must Remain Accessible");
            cancellation.Cancel();
            Check(prompt.Result.IsCanceled, "Cancelling Sign-In Must Cancel The Pending UI Task");
        }
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var icon = PresentationTheme.ProviderIcon(kind, 24); PresentationTheme.Apply(icon, store.State.Display);
            Render(icon, 24, 24, null);
        }
        CheckThemeContrast(ColorTheme.Light);
        CheckThemeContrast(ColorTheme.Dark);
        foreach (var account in store.State.Accounts.ToArray()) store.Remove(account.Id);
        store.Edit(s => { s.Display.TextSize = 100; s.Display.Theme = ColorTheme.Light; });
        shell.RefreshPreferences(); shell.Render(statuses, false, "No accounts yet"); Render(shell, 440, 600, Variant(renderPath, "empty"));
        Check(Descendants(shell.Dashboard).OfType<C.Button>().Any(b => Equals(b.Content, "Add Account")), "Empty View Must Offer Account Setup");
        CheckReauthenticationAndInlineRecovery(directory, renderPath);
        CheckSettingsConfirmationsAndAccessibility(directory);
        CheckAccountsMetricActionsSeverityAndDialogDefaults(directory);
        CheckMiniWidgetSettingsAndPairingReliability(directory);
        CheckHighContrastResetsFavoritesAndTooltips(directory);
        CheckOverviewFavoritesAndWindowPriority(directory);
        CheckSettingsDialogsAndMiniWidgetUx(directory);
        CheckSettingsTabsAndCompanionCopy(directory);
        CheckMiniWidgetSeverityCues();
        CheckDialogPolishAccountsLayoutAndOverviewRecovery(directory);
        CheckAmbientHealthAndFlyoutRecovery(directory);
        CheckMiniWidgetKeyboardErrorsAndSizing(directory, renderPath);
        CheckSecretFieldCopyableCodesAndSettingsGuards(directory, renderPath);
        CheckSwitchAndPaceAnimationGating(directory);
        CheckCompanionInPlaceSyncAndUnifiedRevoke(directory, renderPath);
        CheckLowUsageAlertSettingsUi(directory);
        CheckMiniWidgetThemeAutoSizeAndFlyoutRefresh(directory);
    }

    private static void CheckReauthenticationAndInlineRecovery(string directory, string? renderPath)
    {
        var reauthStore = new AccountStore(Path.Combine(directory, "reauth"));
        reauthStore.Edit(s => { s.Display.Theme = ColorTheme.Light; s.Display.Language = AppLanguage.En; });
        var accountsByKind = new Dictionary<ProviderKind, Account>();
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            var account = new Account(Guid.NewGuid(), kind, $"{kind.Name()} Profile", new Credential($"token-{kind}"));
            reauthStore.Add(account);
            accountsByKind[kind] = account;
        }

        // 1. AccountMenu exposes Sign In Again (OAuth) or Update API Key (API key) for all ten providers.
        var reauthShell = new ShellView(reauthStore, false);
        var reauthStatuses = accountsByKind.Values.ToDictionary(
            a => a.Id,
            a => new AccountStatus { Snapshot = new("Pro", [new("Session", 23), new("Weekly", 64)]), FetchedAt = DateTimeOffset.UtcNow });
        reauthShell.Navigate("Accounts");
        reauthShell.Render(reauthStatuses, false, "Fixture");
        Render(reauthShell, 440, 1200, null);
        var accountActionButtons = Descendants(reauthShell.Accounts).OfType<C.Button>()
            .Where(b => AutomationProperties.GetName(b) == "Account Actions").ToArray();
        Check(accountActionButtons.Length == Enum.GetValues<ProviderKind>().Length, "Every Provider Account Must Have An Account Actions Menu");
        var menuTriggered = new List<Account>();
        reauthShell.Accounts.SignInAgainRequested += account => menuTriggered.Add(account);
        for (var i = 0; i < reauthStore.State.Accounts.Count; i++)
        {
            var account = reauthStore.State.Accounts[i];
            var expectedHeader = account.Kind.UsesApiKey() ? "Update API Key" : "Sign In Again";
            var menuItems = accountActionButtons[i].ContextMenu.Items.OfType<C.MenuItem>().ToArray();
            var reauthItem = menuItems.SingleOrDefault(m => Equals(m.Header, expectedHeader));
            Check(reauthItem is not null, $"AccountMenu For {account.Kind} Must Include '{expectedHeader}'");
            reauthItem!.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
            Check(menuTriggered.Last().Id == account.Id, $"AccountMenu Re-Auth For {account.Kind} Must Target The Selected Account");
        }

        // 2. Inline 401 recovery button in both Overview and Accounts views.
        var expiredOAuth = accountsByKind[ProviderKind.Codex];
        var expiredApiKey = accountsByKind[ProviderKind.OpenRouter];
        var nonReauthError = accountsByKind[ProviderKind.Claude];
        reauthStatuses[expiredOAuth.Id].Error = AppStrings.Get("Error.ReauthOAuth", reauthStore.State.Display);
        reauthStatuses[expiredOAuth.Id].NeedsReauth = true;
        reauthStatuses[expiredApiKey.Id].Error = AppStrings.Get("Error.ReauthApiKey", reauthStore.State.Display);
        reauthStatuses[expiredApiKey.Id].NeedsReauth = true;
        reauthStatuses[nonReauthError.Id].Error = AppStrings.Get("Error.HttpRequest", reauthStore.State.Display);
        reauthStatuses[nonReauthError.Id].NeedsReauth = false;

        var overviewTriggered = new List<Account>();
        reauthShell.Dashboard.SignInAgainRequested += account => overviewTriggered.Add(account);
        reauthShell.Navigate("Overview");
        reauthShell.Render(reauthStatuses, false, "Fixture");
        Render(reauthShell, 440, 1400, Variant(renderPath, "reauth-overview"));
        static bool IsInlineRecoveryButton(C.Button button, string label)
            => AutomationProperties.GetName(button) is var name
                && (name == $"Sign In Again: {label}" || name == $"Update API Key: {label}");

        var overviewOAuthButton = Descendants(reauthShell.Dashboard).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == $"Sign In Again: {expiredOAuth.Label}");
        var overviewKeyButton = Descendants(reauthShell.Dashboard).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == $"Update API Key: {expiredApiKey.Label}");
        Check(!Descendants(reauthShell.Dashboard).OfType<C.Button>().Any(b => IsInlineRecoveryButton(b, nonReauthError.Label)),
            "Non-401 Errors Must Not Render Inline Recovery Button In Overview");
        Click(overviewOAuthButton);
        Click(overviewKeyButton);
        Check(overviewTriggered.Select(a => a.Id).SequenceEqual([expiredOAuth.Id, expiredApiKey.Id]),
            "Overview Inline Recovery Buttons Must Fire SignInAgainRequested For The Target Account");

        menuTriggered.Clear();
        reauthShell.Navigate("Accounts");
        reauthShell.Render(reauthStatuses, false, "Fixture");
        Render(reauthShell, 440, 1400, Variant(renderPath, "reauth-accounts"));
        var accountsOAuthButton = Descendants(reauthShell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == $"Sign In Again: {expiredOAuth.Label}");
        var accountsKeyButton = Descendants(reauthShell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == $"Update API Key: {expiredApiKey.Label}");
        Check(!Descendants(reauthShell.Accounts).OfType<C.Button>().Any(b => IsInlineRecoveryButton(b, nonReauthError.Label)),
            "Non-401 Errors Must Not Render Inline Recovery Button In Accounts");
        Click(accountsOAuthButton);
        Click(accountsKeyButton);
        Check(menuTriggered.Select(a => a.Id).SequenceEqual([expiredOAuth.Id, expiredApiKey.Id]),
            "Accounts Inline Recovery Buttons Must Fire SignInAgainRequested For The Target Account");

        // 3. Dedicated ReauthenticateForm: read-only identity, localization (En & PtBr), and retry immutability.
        var attempts = 0;
        using (var oauthDialog = new ReauthenticateForm(reauthStore, expiredOAuth, (kind, _, _) =>
        {
            Check(kind == ProviderKind.Codex, "ReauthenticateForm Must Always Sign In Using The Locked ProviderKind");
            attempts++;
            if (attempts == 1) return Task.FromException<LoginResult>(new OperationCanceledException());
            if (attempts == 2) return Task.FromException<LoginResult>(new ProviderException("Temporary network failure."));
            return Task.FromResult(new LoginResult("Ignored Label", new Credential("fresh-oauth-token", "fresh-refresh")));
        }))
        {
            var surface = (FrameworkElement)oauthDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 420, 320, Variant(renderPath, "reauth-oauth"));
            Check(!Descendants(surface).OfType<C.ComboBox>().Any(), "ReauthenticateForm Must Not Include A Provider ComboBox");
            Check(!Descendants(surface).OfType<C.TextBox>().Any(), "ReauthenticateForm Must Not Include An Editable Account Name Input");
            Check(Descendants(surface).OfType<C.TextBlock>().Any(t => t.Text == "Sign In Again to ChatGPT"), "OAuth ReauthenticateForm Must Show Localized Provider Heading");
            Check(Descendants(surface).OfType<C.Border>().Any(b => AutomationProperties.GetName(b) == $"ChatGPT · {expiredOAuth.Label}"), "ReauthenticateForm Must Render Locked Summary Row");

            oauthDialog.SubmitAsync().GetAwaiter().GetResult();
            Check(oauthDialog.Result is null && !oauthDialog.IsDisposed, "Cancelled Sign-In Must Keep ReauthenticateForm Open For Retry");
            var retryButton = Descendants(surface).OfType<C.Button>().Single(b => Equals(b.Content, "Sign In Again"));
            Check(retryButton.IsEnabled && !Descendants(surface).OfType<C.ComboBox>().Any(), "Cancelled Sign-In Must Re-Enable Action Button Without Unlocking Provider");

            oauthDialog.SubmitAsync().GetAwaiter().GetResult();
            Check(oauthDialog.Result is null && retryButton.IsEnabled, "Failed Sign-In Must Keep Target Immutable And Allow Retry");

            oauthDialog.SubmitAsync().GetAwaiter().GetResult();
            Check(oauthDialog.Result is { Kind: ProviderKind.Codex, Credential.AccessToken: "fresh-oauth-token" },
                "Retrying Inside ReauthenticateForm Must Return Typed ProviderKind And Credential");
        }

        // API-key ReauthenticateForm in Brazilian Portuguese + validation & retry.
        reauthStore.Edit(s => s.Display.Language = AppLanguage.PtBr);
        using (var apiKeyApi = new Api())
        using (var apiKeyDialog = new ReauthenticateForm(reauthStore, apiKeyApi, expiredApiKey))
        {
            var surface = (FrameworkElement)apiKeyDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 420, 420, Variant(renderPath, "reauth-apikey-ptbr"));
            Check(!Descendants(surface).OfType<C.ComboBox>().Any(), "API-Key ReauthenticateForm Must Not Include A Provider ComboBox");
            Check(!Descendants(surface).OfType<C.TextBox>().Any(), "API-Key ReauthenticateForm Must Not Include An Editable Account Name Input");
            Check(Descendants(surface).OfType<C.TextBlock>().Any(t => t.Text == "Atualizar chave de API de OpenRouter"), "API-Key ReauthenticateForm Must Localize Heading In pt-BR");

            var keyBox = Descendants(surface).OfType<C.PasswordBox>().Single();
            keyBox.Password = "   ";
            apiKeyDialog.SubmitAsync().GetAwaiter().GetResult();
            Check(apiKeyDialog.Result is null && keyBox.IsEnabled, "Invalid API Key Must Show Error And Allow Retry");

            keyBox.Password = "sk-or-v1-updated-key";
            apiKeyDialog.SubmitAsync().GetAwaiter().GetResult();
            Check(apiKeyDialog.Result is { Kind: ProviderKind.OpenRouter, Credential.AccessToken: "sk-or-v1-updated-key" },
                "Valid API Key Update Must Return Typed ProviderKind And New Credential");
        }

        // 4. Contrast >= 4.5:1 for error text on Raised banner and OnAccent on Accent in both light and dark themes.
        foreach (var theme in new[] { ColorTheme.Light, ColorTheme.Dark })
        {
            var probe = new C.Border();
            PresentationTheme.Apply(probe, new DisplayPreferences { Theme = theme });
            var danger = ((SolidColorBrush)PresentationTheme.Brush(probe, "Danger")).Color;
            var raised = ((SolidColorBrush)PresentationTheme.Brush(probe, "Raised")).Color;
            var accent = ((SolidColorBrush)PresentationTheme.Brush(probe, "Accent")).Color;
            var onAccent = ((SolidColorBrush)PresentationTheme.Brush(probe, "OnAccent")).Color;
            Check(Contrast(danger, raised) >= 4.5, $"{theme} Danger Text On Inline Banner Must Meet 4.5:1 Contrast");
            Check(Contrast(onAccent, accent) >= 4.5, $"{theme} Primary Recovery Button Must Meet 4.5:1 Contrast");
        }
    }

    private static void CheckSettingsConfirmationsAndAccessibility(string directory)
    {
        var settingsStore = new AccountStore(Path.Combine(directory, "settings-confirm"));
        settingsStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Companion.Enabled = true;
            s.Companion.LanEnabled = false;
            s.Companion.PairedDevices.Clear();
        });
        var settingsShell = new ShellView(settingsStore, false);
        settingsShell.CompanionRevokeRequested = () => settingsStore.Edit(s => s.Companion.PairedDevices.Clear());
        settingsShell.CompanionRevokeDeviceRequested = id => settingsStore.Edit(s => s.Companion.PairedDevices.RemoveAll(d => d.Id == id));
        var confirmCalls = new List<(string Message, string Title)>();
        var confirmAnswer = false;
        settingsShell.ConfirmRequested = (message, title) => { confirmCalls.Add((message, title)); return confirmAnswer; };
        var companionChangedCount = 0;
        settingsShell.CompanionChanged += () => companionChangedCount++;

        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);

        // ThemeChoice UI Automation ItemStatus on initial build and after click.
        var themeButtons = Descendants(settingsShell).OfType<C.Button>().Where(b => b.DataContext is ColorTheme).ToArray();
        Check(themeButtons.Length == Enum.GetValues<ColorTheme>().Length, "Theme Selector Must Render One Button Per Theme");
        Check(themeButtons.All(b => AutomationProperties.GetItemStatus(b) == ((ColorTheme)b.DataContext == ColorTheme.Light ? "Selected" : "")),
            "Only The Active Theme Button Must Report Selected ItemStatus Initially");
        Click(themeButtons.Single(b => (ColorTheme)b.DataContext == ColorTheme.Dark));
        Check(settingsStore.State.Display.Theme == ColorTheme.Dark, "Clicking Dark Theme Must Persist Theme Choice");
        Check(themeButtons.All(b => AutomationProperties.GetItemStatus(b) == ((ColorTheme)b.DataContext == ColorTheme.Dark ? "Selected" : "")),
            "Only The Newly Active Theme Button Must Report Selected ItemStatus After Switching");

        // Bulk Revoke (0) must be disabled at zero paired devices.
        settingsShell.Navigate("Settings", SettingsTab.Companion);
        Render(settingsShell, 440, 700, null);
        var revokeZero = Descendants(settingsShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke (0)");
        Check(!revokeZero.IsEnabled, "Bulk Revoke Button Must Be Disabled When Zero Devices Are Paired");

        // Per-device revoke cancel and confirm paths.
        var httpsDevice = new CompanionDevice("dev-https-1", "hash-https-1", DateTimeOffset.UtcNow, "https", "Pixel 9");
        var bleDevice = new CompanionDevice("dev-ble-1", "hash-ble-1", DateTimeOffset.UtcNow, "bluetooth", "Galaxy S24");
        settingsStore.Edit(s => { s.Companion.PairedDevices.Add(httpsDevice); s.Companion.PairedDevices.Add(bleDevice); });
        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);

        var qrImage = Descendants(settingsShell).OfType<C.Image>().Single(i => AutomationProperties.GetName(i) == "Android pairing QR code");
        Check(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(qrImage)), "Pairing QR Image Must Expose A Localized Accessible Name");

        var revokeButtons = Descendants(settingsShell).OfType<C.Button>().Where(b => Equals(b.Content, "Revoke")).ToArray();
        Check(revokeButtons.Length == 2, "Each Paired Device Must Render A Revoke Button");
        Check(AutomationProperties.GetName(revokeButtons[0]) == "Revoke Pixel 9 (dev-https-1)"
            && AutomationProperties.GetName(revokeButtons[1]) == "Revoke Galaxy S24 (dev-ble-1)",
            "Each Paired Device Revoke Button Must Include Its Device Label In AutomationProperties.Name");
        confirmAnswer = false;
        Click(revokeButtons[0]);
        Check(confirmCalls.Count == 1 && confirmCalls[0].Message.Contains("Pixel 9"), "Per-Device Revoke Must Prompt With Device Name");
        Check(settingsStore.State.Companion.PairedDevices.Count == 2, "Cancelling Per-Device Revoke Must Leave PairedDevices Untouched");

        confirmAnswer = true;
        Click(revokeButtons[0]);
        Check(confirmCalls.Count == 2 && settingsStore.State.Companion.PairedDevices.Count == 1 && settingsStore.State.Companion.PairedDevices[0].Id == bleDevice.Id,
            "Confirming Per-Device Revoke Must Remove Only The Target Device");

        // Bulk revoke cancel and confirm paths.
        settingsStore.Edit(s => s.Companion.PairedDevices.Insert(0, httpsDevice));
        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);
        var bulkRevoke = Descendants(settingsShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke (2)");
        Check(bulkRevoke.IsEnabled, "Bulk Revoke Button Must Be Enabled When Devices Are Paired");
        confirmCalls.Clear();
        confirmAnswer = false;
        Click(bulkRevoke);
        Check(confirmCalls.Count == 1 && settingsStore.State.Companion.PairedDevices.Count == 2, "Cancelling Bulk Revoke Must Leave PairedDevices Untouched");
        confirmAnswer = true;
        Click(bulkRevoke);
        Check(confirmCalls.Count == 2 && settingsStore.State.Companion.PairedDevices.Count == 0, "Confirming Bulk Revoke Must Clear PairedDevices");
        Render(settingsShell, 440, 700, null);
        Check(!Descendants(settingsShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke (0)").IsEnabled,
            "Bulk Revoke Button Must Become Disabled After Clearing All Paired Devices");

        // LocalBridge disable with LanEnabled=false and active HTTPS device: cancel then confirm.
        settingsStore.Edit(s => { s.Companion.Enabled = true; s.Companion.LanEnabled = false; s.Companion.PairedDevices.Add(httpsDevice); s.Companion.PairedDevices.Add(bleDevice); });
        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);
        confirmCalls.Clear();
        companionChangedCount = 0;
        confirmAnswer = false;
        var localBridge = Descendants(settingsShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Remote Sync via Tailscale");
        localBridge.IsChecked = false;
        Check(confirmCalls.Count == 1, "Disabling LocalBridge With HTTPS Devices And LanEnabled Off Must Prompt");
        Check(localBridge.IsChecked == true && settingsStore.State.Companion.Enabled && settingsStore.State.Companion.PairedDevices.Count == 2 && companionChangedCount == 0,
            "Cancelling LocalBridge Disable Must Revert Toggle Without Mutating State");

        confirmAnswer = true;
        localBridge.IsChecked = false;
        Check(confirmCalls.Count == 2 && !settingsStore.State.Companion.Enabled && companionChangedCount == 1,
            "Confirming LocalBridge Disable Must Turn Off Bridge");
        Check(settingsStore.State.Companion.PairedDevices.Count == 1 && settingsStore.State.Companion.PairedDevices[0].Id == bleDevice.Id,
            "Confirming LocalBridge Disable Must Remove Only HTTPS Paired Devices");

        // LocalBridge disable without prompt when LanEnabled=true.
        settingsStore.Edit(s => { s.Companion.Enabled = true; s.Companion.LanEnabled = true; s.Companion.PairedDevices.Add(httpsDevice); });
        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);
        confirmCalls.Clear();
        Descendants(settingsShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Remote Sync via Tailscale").IsChecked = false;
        Check(confirmCalls.Count == 0 && !settingsStore.State.Companion.Enabled && settingsStore.State.Companion.PairedDevices.Any(d => d.Id == httpsDevice.Id),
            "Disabling LocalBridge While LanEnabled Is On Must Not Prompt Or Clear HTTPS Devices");

        // LocalBridge disable without prompt when zero HTTPS devices exist.
        settingsStore.Edit(s => { s.Companion.Enabled = true; s.Companion.LanEnabled = false; s.Companion.PairedDevices.RemoveAll(d => d.Channel == "https"); });
        settingsShell.Navigate("Settings");
        Render(settingsShell, 440, 700, null);
        confirmCalls.Clear();
        Descendants(settingsShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Remote Sync via Tailscale").IsChecked = false;
        Check(confirmCalls.Count == 0 && !settingsStore.State.Companion.Enabled && settingsStore.State.Companion.PairedDevices.Single().Id == bleDevice.Id,
            "Disabling LocalBridge With Zero HTTPS Devices Must Not Prompt");
    }

    private static void CheckAccountsMetricActionsSeverityAndDialogDefaults(string directory)
    {
        var testStore = new AccountStore(Path.Combine(directory, "metric-actions-severity"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Personal", new Credential("fixture-only"));
        testStore.Add(account);
        testStore.Edit(s =>
        {
            s.Display.Theme = ColorTheme.Light;
            s.Display.Usage = UsageDisplay.Used;
            s.Display.Language = AppLanguage.En;
            s.Display.SetWarningLeft(40);
            s.Display.SetCriticalLeft(20);
        });

        var now = DateTimeOffset.UtcNow;
        var snapshot = new UsageSnapshot("Pro",
        [
            new("Session", 80, ResetsAt: now.AddHours(3)),
            new("Sonnet", 60, ResetsAt: now.AddHours(4)),
            new("Opus", 30, ResetsAt: now.AddHours(4)),
            new("Weekly", 55, ResetsAt: now.AddHours(115)),
            new("Extra Usage", 100, Unit: "credits")
        ]);
        var testStatuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new() { Snapshot = snapshot, FetchedAt = now }
        };

        var testShell = new ShellView(testStore, false);
        testShell.Accounts.LayoutChanged += () => testShell.Render(testStatuses, false, "Fixture");
        testShell.Navigate("Accounts");
        testShell.Render(testStatuses, false, "Fixture");
        Render(testShell, 440, 700, null);

        // 1. Every metric row exposes a focusable, tab-reachable action button with FocusRing and preserves row right-click menu.
        foreach (var metric in snapshot.Metrics)
        {
            var actionButton = Descendants(testShell.Accounts).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == $"{metric.Label} Metric Actions");
            Check(actionButton.Focusable && actionButton.IsTabStop && ReferenceEquals(actionButton.FocusVisualStyle, testShell.TryFindResource("FocusRing")),
                $"Metric Action Button For {metric.Label} Must Be Focusable, Tab-Reachable, And Use FocusRing");
            Check(actionButton.ContextMenu is not null, $"Metric Action Button For {metric.Label} Must Open MetricMenu");
            var rowGrid = VisualTreeHelper.GetParent(actionButton) as C.Grid;
            Check(rowGrid?.ContextMenu is not null, $"Metric Row For {metric.Label} Must Preserve Right-Click ContextMenu");
        }

        // 2. Reordering metrics via the metric action button menu persists through AccountStore.MoveMetric.
        var sessionActions = Descendants(testShell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Session Metric Actions");
        var moveMetricDown = sessionActions.ContextMenu.Items.OfType<C.MenuItem>().Single(m => Equals(m.Header, "Move Metric Down"));
        moveMetricDown.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        Check(testStore.Ordered(account, snapshot).Select(m => m.Label).SequenceEqual(["Sonnet", "Session", "Opus", "Weekly", "Extra Usage"]),
            "Move Metric Down Must Reorder Metrics Via AccountStore.MoveMetric");

        Render(testShell, 440, 700, null);
        sessionActions = Descendants(testShell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Session Metric Actions");
        var moveMetricUp = sessionActions.ContextMenu.Items.OfType<C.MenuItem>().Single(m => Equals(m.Header, "Move Metric Up"));
        moveMetricUp.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        Check(testStore.Ordered(account, snapshot).Select(m => m.Label).SequenceEqual(["Session", "Sonnet", "Opus", "Weekly", "Extra Usage"]),
            "Move Metric Up Must Restore Metric Order Via AccountStore.MoveMetric");

        // 3. Accounts view percent values use MetricPresentation.Severity (WarningLeft, CriticalLeft, and weekly pace).
        Render(testShell, 440, 700, null);
        System.Windows.Media.Color BrushColor(string key) => ((SolidColorBrush)PresentationTheme.Brush(testShell.Accounts, key)).Color;
        System.Windows.Media.Color MetricValueColor(string text)
            => ((SolidColorBrush)Descendants(testShell.Accounts).OfType<C.TextBlock>().Single(t => t.Text == text).Foreground).Color;
        Check(MetricValueColor("80%") == BrushColor("Danger"), "80% Used With CriticalLeft=20 Must Render As Danger In Accounts");
        Check(MetricValueColor("60%") == BrushColor("Warning"), "60% Used With WarningLeft=40 Must Render As Warning In Accounts");
        Check(MetricValueColor("30%") == BrushColor("Foreground"), "30% Used Above Thresholds Must Render As Foreground In Accounts");
        Check(MetricValueColor("55%") == BrushColor("Warning"), "Weekly Metric Above Pace Must Render As Warning In Accounts");

        testStore.Edit(s => { s.Display.SetWarningLeft(25); s.Display.SetCriticalLeft(10); });
        testShell.RefreshPreferences();
        testShell.Render(testStatuses, false, "Fixture");
        Render(testShell, 440, 700, null);
        Check(MetricValueColor("80%") == BrushColor("Warning"), "Lowering CriticalLeft To 10 Must Downgrade 80% Used To Warning");
        Check(MetricValueColor("60%") == BrushColor("Foreground"), "Lowering WarningLeft To 25 Must Clear Warning On 60% Used");

        // 4. Compact row layout at 125% text scale keeps labels, switches, and metric action buttons visible.
        testStore.Edit(s => s.Display.TextSize = 125);
        testShell.RefreshPreferences();
        testShell.Render(testStatuses, false, "Fixture");
        Render(testShell, 500, 700, null);
        foreach (var metric in snapshot.Metrics)
        {
            var actionButton = Descendants(testShell.Accounts).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == $"{metric.Label} Metric Actions");
            var showSwitch = Descendants(testShell.Accounts).OfType<C.CheckBox>()
                .Single(c => AutomationProperties.GetName(c) == $"Show {metric.Label} On Dashboard");
            Check(actionButton.ActualWidth > 0 && actionButton.ActualHeight > 0, $"Metric Action Button For {metric.Label} Must Not Clip At 125% Text Scale");
            Check(showSwitch.ActualWidth > 0 && showSwitch.ActualHeight > 0, $"Metric Switch For {metric.Label} Must Not Clip At 125% Text Scale");
        }

        // 5. Metric action button automation names localize in Brazilian Portuguese.
        testStore.Edit(s => { s.Display.TextSize = 100; s.Display.Language = AppLanguage.PtBr; });
        testShell.RefreshPreferences();
        testShell.Render(testStatuses, false, "Fixture");
        Render(testShell, 440, 700, null);
        Check(Descendants(testShell.Accounts).OfType<C.Button>().Any(b => AutomationProperties.GetName(b) == "Ações da métrica Session"),
            "Metric Action Button Automation Name Must Localize In pt-BR");

        // 6. Account dialogs expose exactly one IsDefault submit button.
        testStore.Edit(s => s.Display.Language = AppLanguage.En);
        using (var api = new Api())
        using (var addDialog = new AddAccountForm(testStore, api))
        {
            var surface = (FrameworkElement)addDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 430, 470, null);
            var defaults = Descendants(surface).OfType<C.Button>().Where(b => b.IsDefault).ToArray();
            Check(defaults.Length == 1 && Equals(defaults[0].Content, "Sign In"), "AddAccountForm Must Have Exactly One IsDefault Submit Button");
        }

        using (var ct = new CancellationTokenSource())
        using (var pastedPrompt = new LoginPromptForm(new LoginPrompt("Complete sign-in.", Url: "https://example.com/auth", AcceptsPastedCode: true), ct.Token, testStore.State.Display))
        {
            var surface = (FrameworkElement)pastedPrompt.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 440, 375, null);
            var defaults = Descendants(surface).OfType<C.Button>().Where(b => b.IsDefault).ToArray();
            Check(defaults.Length == 1 && Equals(defaults[0].Content, "Continue"), "LoginPromptForm With AcceptsPastedCode Must Mark Only Continue As IsDefault");
            Check(!Descendants(surface).OfType<C.Button>().Single(b => Equals(b.Content, "Open Browser")).IsDefault,
                "LoginPromptForm Open Browser Button Must Not Be Marked IsDefault");
        }

        using (var ct = new CancellationTokenSource())
        using (var browserPrompt = new LoginPromptForm(new LoginPrompt("Complete sign-in.", Url: "https://example.com/auth", AcceptsPastedCode: false), ct.Token, testStore.State.Display))
        {
            var surface = (FrameworkElement)browserPrompt.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 440, 320, null);
            Check(!Descendants(surface).OfType<C.Button>().Any(b => b.IsDefault),
                "LoginPromptForm Without Pasted Code Must Not Mark Open Browser Or Cancel As IsDefault");
        }

        var (renameDialog, _) = MainForm.CreateRenameDialog(account, testStore.State.Display);
        using (renameDialog)
        {
            var surface = (FrameworkElement)renameDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 390, 185, null);
            var defaults = Descendants(surface).OfType<C.Button>().Where(b => b.IsDefault).ToArray();
            Check(defaults.Length == 1 && Equals(defaults[0].Content, "Save"), "Rename Dialog Must Have Exactly One IsDefault Save Button");
        }

        using (var api = new Api())
        using (var reauthOAuth = new ReauthenticateForm(testStore, api, account))
        {
            var surface = (FrameworkElement)reauthOAuth.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 420, 320, null);
            var defaults = Descendants(surface).OfType<C.Button>().Where(b => b.IsDefault).ToArray();
            Check(defaults.Length == 1 && Equals(defaults[0].Content, "Sign In Again"), "OAuth ReauthenticateForm Must Have Exactly One IsDefault Action Button");
        }

        var apiKeyAccount = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Router", new Credential("sk-fixture"));
        using (var api = new Api())
        using (var reauthKey = new ReauthenticateForm(testStore, api, apiKeyAccount))
        {
            var surface = (FrameworkElement)reauthKey.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 420, 420, null);
            var defaults = Descendants(surface).OfType<C.Button>().Where(b => b.IsDefault).ToArray();
            Check(defaults.Length == 1 && Equals(defaults[0].Content, "Update API Key"), "API-Key ReauthenticateForm Must Have Exactly One IsDefault Action Button");
        }
    }

    private static void CheckMiniWidgetSettingsAndPairingReliability(string directory)
    {
        static void WaitUntil(System.Windows.Threading.Dispatcher dispatcher, Func<bool> condition, string failureMessage)
        {
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                if (condition()) return;
                Thread.Sleep(10);
            }
            Check(condition(), failureMessage);
        }

        // 1. Mini Widget off disables & mutes dependent controls; toggling updates in place without resetting scroll or pairing state.
        var miniStore = new AccountStore(Path.Combine(directory, "settings-mini-state"));
        miniStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.MiniWidget = false;
            s.Companion.Enabled = true;
        });
        var fixedExpires = new DateTimeOffset(2026, 12, 22, 12, 30, 0, TimeSpan.Zero);
        var miniShell = new ShellView(miniStore, false)
        {
            FindServeHttpsUrlAsync = (_, _) => Task.FromResult<string?>("https://host.tail.ts.net:8444"),
            CompanionPairRequested = () => ("123456", fixedExpires),
        };
        miniShell.Navigate("Settings", SettingsTab.Display);
        Render(miniShell, 440, 400, null);

        var miniTexts = Descendants(miniShell).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(miniTexts.Contains(AppStrings.Get("Settings.Group.MiniWidget", miniStore.State.Display)),
            "Settings Must Render A Dedicated Mini Widget Group");
        Check(miniTexts.Contains(AppStrings.Get("Settings.Orientation.Hint", miniStore.State.Display))
            && miniTexts.Contains(AppStrings.Get("Settings.AlwaysOnTop.Hint", miniStore.State.Display))
            && miniTexts.Contains(AppStrings.Get("Settings.LockPosition.Hint", miniStore.State.Display)),
            "Mini Widget Sub-Settings Must Render Localized Hints");

        var miniToggle = Descendants(miniShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Mini Widget");
        var styleControl = Descendants(miniShell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Mini Widget Style");
        var orientationControl = Descendants(miniShell).OfType<C.ComboBox>().Single(c => AutomationProperties.GetName(c) == "Orientation");
        var onTopControl = Descendants(miniShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Always On Top");
        var lockControl = Descendants(miniShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Lock Position");
        FrameworkElement[] dependents = [styleControl, orientationControl, onTopControl, lockControl];

        Check(miniToggle.IsEnabled && miniToggle.IsChecked == false, "Mini Widget Toggle Must Start Enabled And Off");
        Check(dependents.All(c => !c.IsEnabled), "Dependent Mini Widget Controls Must Render Disabled When Mini Widget Is Off");
        Check(dependents.All(c => c.Parent is C.Grid row && !row.IsEnabled && row.Children[0].Opacity < 1.0),
            "Dependent Mini Widget Rows Must Render Muted And Disabled When Mini Widget Is Off");

        var scroll = Descendants(miniShell).OfType<C.ScrollViewer>().First();
        scroll.ScrollToVerticalOffset(120);
        Render(miniShell, 440, 400, null);
        Check(scroll.VerticalOffset >= 100, "Settings ScrollViewer Must Scroll Before Mini Widget Toggle");

        miniToggle.IsChecked = true;
        Render(miniShell, 440, 400, null);
        Check(miniStore.State.Display.MiniWidget, "Toggling Mini Widget On Must Persist");
        Check(dependents.All(c => c.IsEnabled) && dependents.All(c => c.Parent is C.Grid row && row.IsEnabled && row.Children[0].Opacity == 1.0),
            "Turning Mini Widget On Must Immediately Enable And Unmute Dependent Controls");
        Check(ReferenceEquals(scroll, Descendants(miniShell).OfType<C.ScrollViewer>().First()) && scroll.VerticalOffset >= 100,
            "Toggling Mini Widget Must Preserve Settings Page Instance And Scroll Position");

        miniToggle.IsChecked = false;
        Check(dependents.All(c => !c.IsEnabled) && dependents.All(c => c.Parent is C.Grid row && !row.IsEnabled && row.Children[0].Opacity < 1.0),
            "Turning Mini Widget Off Must Immediately Disable And Mute Dependent Controls");

        miniShell.Navigate("Settings", SettingsTab.Companion);
        Render(miniShell, 440, 400, null);
        WaitUntil(miniShell.Dispatcher,
            () => Descendants(miniShell).OfType<C.TextBlock>().Any(t => t.Text == "https://host.tail.ts.net:8444"),
            "Serve Status Discovery Must Populate Discovered HTTPS URL");
        var generateButton = Descendants(miniShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Code");
        Click(generateButton);
        var qrImage = Descendants(miniShell).OfType<C.Image>().Single(i => AutomationProperties.GetName(i) == "Android pairing QR code");
        var qrCard = (C.Border)qrImage.Parent;
        Check(qrCard.Visibility == Visibility.Visible && qrImage.Source is not null && Descendants(miniShell).OfType<C.TextBlock>().Any(t => t.Text.Contains("123456")),
            "Generate Code Must Render Visible QR Card And Active Code When Serve URL Is Known");

        // 2. Repeated Generate Code clicks while Serve setup is in flight debounce Serve calls, never overwrite with stale code, and show CodeWithQr.
        var raceStore = new AccountStore(Path.Combine(directory, "settings-pair-race"));
        raceStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Companion.Enabled = true; });
        var codeSeq = 0;
        var ensureCalls = 0;
        var serveTcs = new TaskCompletionSource<(bool Ok, string? Url, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var raceShell = new ShellView(raceStore, false)
        {
            FindServeHttpsUrlAsync = (_, _) => Task.FromResult<string?>(null),
            EnsureServeHttpsUrlAsync = (_, _) => { ensureCalls++; return serveTcs.Task; },
            CompanionPairRequested = () => ($"{++codeSeq:D6}", fixedExpires),
        };
        raceShell.Navigate("Settings", SettingsTab.Companion);
        Render(raceShell, 440, 700, null);
        WaitUntil(raceShell.Dispatcher,
            () => Descendants(raceShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Enable HTTPS").Visibility == Visibility.Visible,
            "Missing Serve URL Must Show Enable HTTPS Button");

        var raceGenerate = Descendants(raceShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Code");
        var raceExpose = Descendants(raceShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Enable HTTPS");
        var raceQrImage = Descendants(raceShell).OfType<C.Image>().Single(i => AutomationProperties.GetName(i) == "Android pairing QR code");
        var raceQrCard = (C.Border)raceQrImage.Parent;

        Click(raceGenerate); // 000001
        Click(raceGenerate); // 000002
        Check(ensureCalls == 1, "Overlapping Generate Code Clicks Must Debounce EnsureServeHttpsUrlAsync");
        Check(!raceExpose.IsEnabled, "Enable HTTPS Button Must Be Disabled While Serve Setup Is In Flight");
        Check(Descendants(raceShell).OfType<C.TextBlock>().Any(t => t.Text.Contains("000002") && t.Text.Contains("preparing QR")),
            "Latest Generate Code Click Must Immediately Replace Older Code In Preparing Text");

        serveTcs.SetResult((true, "https://pair.tail.ts.net:8444", null));
        WaitUntil(raceShell.Dispatcher, () => raceQrCard.Visibility == Visibility.Visible && raceExpose.IsEnabled,
            "Completing Serve Setup Must Display QR Card And Re-Enable Serve Button");

        var expectedExpires = fixedExpires.ToLocalTime().ToString("HH:mm", AppStrings.CultureFor(raceStore.State.Display));
        var expectedWithQr = AppStrings.Format("Settings.Companion.CodeWithQr", raceStore.State.Display, "000002", expectedExpires);
        Check(Descendants(raceShell).OfType<C.TextBlock>().Any(t => t.Text == expectedWithQr),
            "Successful PreparePairingQrAsync Must Show CodeWithQr For Latest Active Code");
        Check(!Descendants(raceShell).OfType<C.TextBlock>().Any(t => t.Text.Contains("000001")),
            "Stale Pairing Generation Must Never Overwrite Latest Pairing Code");
        Check(raceQrImage.Source is not null, "Successful PreparePairingQrAsync Must Render QR Image");

        // 3. No Serve URL falls back to CodeOnly without QR card.
        var noUrlStore = new AccountStore(Path.Combine(directory, "settings-pair-nourl"));
        noUrlStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Companion.Enabled = true; });
        var noUrlShell = new ShellView(noUrlStore, false)
        {
            FindServeHttpsUrlAsync = (_, _) => Task.FromResult<string?>(null),
            EnsureServeHttpsUrlAsync = (_, _) => Task.FromResult<(bool, string?, string?)>((false, null, "Tailscale CLI was not found.")),
            CompanionPairRequested = () => ("654321", fixedExpires),
        };
        noUrlShell.Navigate("Settings", SettingsTab.Companion);
        Render(noUrlShell, 440, 700, null);
        Click(Descendants(noUrlShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Code"));
        var expectedCodeOnly = AppStrings.Format("Settings.Companion.CodeOnly", noUrlStore.State.Display, "654321", expectedExpires);
        WaitUntil(noUrlShell.Dispatcher,
            () => Descendants(noUrlShell).OfType<C.TextBlock>().Any(t => t.Text == expectedCodeOnly),
            "Missing Serve URL Must Fall Back To CodeOnly Text");
        var noUrlQrCard = (C.Border)Descendants(noUrlShell).OfType<C.Image>().Single(i => AutomationProperties.GetName(i) == "Android pairing QR code").Parent;
        Check(noUrlQrCard.Visibility == Visibility.Collapsed, "Missing Serve URL Must Keep QR Card Collapsed");

        // 4. Unexpected exceptions in LoadServeStatusAsync, exposeServeButton.Click, and PreparePairingQrAsync clear loading text and show friendly fallback.
        var errStore = new AccountStore(Path.Combine(directory, "settings-pair-errors"));
        errStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Companion.Enabled = true; });
        var errLogDir = Path.Combine(directory, "settings-pair-errors-log");
        Directory.CreateDirectory(errLogDir);
        var originalLogDir = AppLog.LogDirectoryOverride;
        AppLog.LogDirectoryOverride = errLogDir;
        try
        {
            var friendlyGeneric = AppStrings.Get("Error.Generic", errStore.State.Display);
            var errShell = new ShellView(errStore, false)
            {
                FindServeHttpsUrlAsync = (_, _) => Task.FromException<string?>(new InvalidOperationException("status boom")),
                EnsureServeHttpsUrlAsync = (_, _) => Task.FromException<(bool, string?, string?)>(new InvalidOperationException("serve boom")),
                CompanionPairRequested = () => ("777888", fixedExpires),
            };
            errShell.Navigate("Settings", SettingsTab.Companion);
            Render(errShell, 440, 700, null);

            WaitUntil(errShell.Dispatcher,
                () => Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == friendlyGeneric),
                "LoadServeStatusAsync Exception Must Clear Checking Text And Show Friendly Fallback");
            Check(!Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == AppStrings.Get("Settings.Companion.CheckingServe", errStore.State.Display)),
                "Checking Tailscale Serve Loading Text Must Not Remain Stuck After Exception");

            var errExpose = Descendants(errShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Enable HTTPS");
            Check(errExpose.Visibility == Visibility.Visible && errExpose.IsEnabled, "Enable HTTPS Must Be Available After Status Exception");
            Click(errExpose);
            WaitUntil(errShell.Dispatcher,
                () => errExpose.IsEnabled && Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == friendlyGeneric),
                "Enable HTTPS Exception Must Clear Configuring Text And Re-Enable Button");
            Check(!Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == AppStrings.Get("Settings.Companion.ConfiguringServe", errStore.State.Display)),
                "Configuring Tailscale Serve Loading Text Must Not Remain Stuck After Exception");

            var errGenerate = Descendants(errShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Code");
            Click(errGenerate);
            var expectedErrCodeOnly = AppStrings.Format("Settings.Companion.CodeOnly", errStore.State.Display, "777888", expectedExpires);
            var expectedServeRunHint = AppStrings.Format("Settings.Companion.ServeRunHint", errStore.State.Display, friendlyGeneric);
            WaitUntil(errShell.Dispatcher,
                () => Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == expectedErrCodeOnly)
                    && Descendants(errShell).OfType<C.TextBlock>().Any(t => t.Text == expectedServeRunHint),
                "PreparePairingQrAsync Exception Must Clear Preparing QR Text And Show Actionable Fallback");
        }
        finally
        {
            AppLog.LogDirectoryOverride = originalLogDir;
        }
    }

    private static void CheckHighContrastResetsFavoritesAndTooltips(string directory)
    {
        var fixStore = new AccountStore(Path.Combine(directory, "ux-fixes"));
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work", new Credential("fixture-only"));
        fixStore.Add(account);
        fixStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Dark;
            s.Display.Reset = ResetDisplay.Exact;
            s.Display.Usage = UsageDisplay.Remaining;
        });

        var now = DateTimeOffset.UtcNow;
        var sessionReset = now.AddHours(3);
        var weeklyReset = now.AddDays(4);
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new()
            {
                Snapshot = new("Pro", [
                    new("Session", 25, ResetsAt: sessionReset),
                    new("Weekly", 60, ResetsAt: weeklyReset)
                ]),
                FetchedAt = now
            }
        };

        // 1. Overview and Mini Flyout honor ResetDisplay.Exact, and Mini Flyout localizes due resets.
        var shell = new ShellView(fixStore, false);
        shell.Render(statuses, false, "Fixture");
        Render(shell, 440, 600, null);
        var expectedSessionExact = DashboardView.FormatReset(sessionReset, fixStore.State.Display);
        var expectedWeeklyExact = DashboardView.FormatReset(weeklyReset, fixStore.State.Display);
        var overviewTexts = Descendants(shell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(overviewTexts.Contains(expectedSessionExact) && overviewTexts.Contains(expectedWeeklyExact),
            "Overview Must Render Exact Localized Reset Times When ResetDisplay.Exact Is Selected");

        var miniRows = MiniRow.Build(fixStore, statuses);
        var flyout = new MiniFlyoutView();
        flyout.Render(fixStore, miniRows, now, "Fixture");
        Render(flyout, 420, 220, null);
        var flyoutTexts = Descendants(flyout).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(flyoutTexts.Contains(expectedSessionExact) && flyoutTexts.Contains(expectedWeeklyExact),
            "Mini Flyout Must Render Exact Localized Reset Times When ResetDisplay.Exact Is Selected");

        var dueStatuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 25, ResetsAt: now.AddMinutes(-5))]),
                FetchedAt = now
            }
        };
        fixStore.Edit(s => { s.Display.Reset = ResetDisplay.Countdown; s.Display.Language = AppLanguage.PtBr; });
        var dueRows = MiniRow.Build(fixStore, dueStatuses);
        flyout.Render(fixStore, dueRows, now, "Fixture");
        Render(flyout, 420, 220, null);
        var ptDueTexts = Descendants(flyout).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(ptDueTexts.Contains("agora") && !ptDueTexts.Contains("due"),
            "Mini Flyout Must Render Localized 'agora' For Due Resets In pt-BR");

        // 2. MiniWidgetView and MiniFlyoutView bind container Background to the Surface dynamic resource.
        fixStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.MiniCollapsed = false; });
        var miniWidget = new MiniWidgetView();
        miniWidget.Render(miniRows, fixStore.State.Display);
        Render(miniWidget, 220, 64, null);
        var pillBorder = (C.Border)miniWidget.Content;
        var pillLocalBg = pillBorder.ReadLocalValue(C.Border.BackgroundProperty);
        Check(pillLocalBg != DependencyProperty.UnsetValue && pillLocalBg is not SolidColorBrush,
            "MiniWidgetView Pill Background Must Use DynamicResource Instead Of A Hardcoded SolidColorBrush");
        var highContrastSurface = new SolidColorBrush(Colors.White);
        miniWidget.Resources["Surface"] = highContrastSurface;
        Check(ReferenceEquals(pillBorder.Background, highContrastSurface),
            "MiniWidgetView Pill Background Must Dynamically Resolve Surface Resource");

        flyout.Render(fixStore, miniRows, now, "Fixture");
        Render(flyout, 420, 220, null);
        var flyoutSurface = (C.Border)((C.ScrollViewer)flyout.Content).Content;
        var flyoutLocalBg = flyoutSurface.ReadLocalValue(C.Border.BackgroundProperty);
        Check(flyoutLocalBg != DependencyProperty.UnsetValue && flyoutLocalBg is not SolidColorBrush,
            "MiniFlyoutView Surface Background Must Use DynamicResource Instead Of A Hardcoded SolidColorBrush");
        flyout.Resources["Surface"] = highContrastSurface;
        Check(ReferenceEquals(flyoutSurface.Background, highContrastSurface),
            "MiniFlyoutView Surface Background Must Dynamically Resolve Surface Resource");

        // 3. Empty Favorites recovery actions: Show All Accounts and Open Accounts.
        fixStore.Edit(s =>
        {
            s.Pins[AccountStore.MetricKey(account.Id, "Session")] = false;
            s.Pins[AccountStore.MetricKey(account.Id, "Weekly")] = false;
            s.Display.FavoritesOnly = true;
        });
        shell.Navigate("Overview");
        shell.Render(statuses, false, "Fixture");
        Render(shell, 440, 600, null);
        var showAllButton = Descendants(shell.Dashboard).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Show All Accounts");
        var openAccountsButton = Descendants(shell.Dashboard).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Open Accounts");
        Click(showAllButton);
        Check(!fixStore.State.Display.FavoritesOnly,
            "Show All Accounts Button Must Clear FavoritesOnly");
        Render(shell, 440, 600, null);
        Check(Descendants(shell.Dashboard).OfType<C.Button>().Any(b => AutomationProperties.GetName(b) == "ChatGPT Work"),
            "Show All Accounts Button Must Restore Account Rows In Overview");

        fixStore.Edit(s => s.Display.FavoritesOnly = true);
        shell.Render(statuses, false, "Fixture");
        Render(shell, 440, 600, null);
        openAccountsButton = Descendants(shell.Dashboard).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Open Accounts");
        Click(openAccountsButton);
        Render(shell, 440, 600, null);
        var accountsNav = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Accounts");
        Check(Equals(accountsNav.Tag, "selected") && AutomationProperties.GetItemStatus(accountsNav) == "Selected",
            "Open Accounts Button Must Navigate To The Accounts Page");

        // 4. Icon-only buttons expose non-empty localized ToolTip matching AutomationProperties.Name.
        foreach (var headerName in new[] { "Hide OpenUsage", "Refresh Usage", "Settings" })
        {
            var button = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == headerName);
            Check(Equals(button.ToolTip, headerName), $"Shell Icon Button '{headerName}' Must Have Matching ToolTip");
        }
        var starButtons = Descendants(shell.Accounts).OfType<C.Button>()
            .Where(b => AutomationProperties.GetName(b).StartsWith("Star ") || AutomationProperties.GetName(b).StartsWith("Unstar "))
            .ToArray();
        Check(starButtons.Length == 2 && starButtons.All(b => Equals(b.ToolTip, AutomationProperties.GetName(b))),
            "Star/Unstar Icon Buttons Must Have ToolTips Matching AutomationProperties.Name");
        var providerMore = Descendants(shell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "ChatGPT Provider Actions");
        Check(Equals(providerMore.ToolTip, AutomationProperties.GetName(providerMore)),
            "Provider Actions Button Must Have Matching ToolTip");
        var accountMore = Descendants(shell.Accounts).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Account Actions");
        Check(Equals(accountMore.ToolTip, AutomationProperties.GetName(accountMore)),
            "Account Actions Button Must Have Matching ToolTip");

        var collapseGrip = Descendants(miniWidget).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Collapse Mini Widget");
        Check(Equals(collapseGrip.ToolTip, AutomationProperties.GetName(collapseGrip)),
            "Mini Widget Collapse Grip Must Have Matching ToolTip");

        fixStore.Edit(s => s.Display.MiniCollapsed = true);
        miniWidget.Render(miniRows, fixStore.State.Display);
        miniWidget.UpdateLayout();
        miniWidget.InvalidateMeasure();
        miniWidget.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        var collapsedPill = (C.Button)miniWidget.Content;
        Check(!string.IsNullOrWhiteSpace(collapsedPill.ToolTip as string)
            && Equals(collapsedPill.ToolTip, AutomationProperties.GetName(collapsedPill)),
            "Collapsed Mini Widget Icon Pill Must Have Matching ToolTip");
    }

    private static void CheckOverviewFavoritesAndWindowPriority(string directory)
    {
        var now = DateTimeOffset.UtcNow;

        // 1. MetricPresentation.Window prefers matching preferred metrics before falling back, while preserving default behavior.
        Metric[] gravityMetrics =
        [
            new("Gemini 5h", 10, ResetsAt: now.AddHours(3)),
            new("Gemini", 20, ResetsAt: now.AddDays(4)),
            new("Claude 5h", 30, ResetsAt: now.AddHours(3)),
            new("Claude Weekly", 40, ResetsAt: now.AddDays(4))
        ];
        Check(MetricPresentation.Window(gravityMetrics, false)?.Label == "Gemini 5h"
            && MetricPresentation.Window(gravityMetrics, true)?.Label == "Gemini",
            "MetricPresentation.Window Without Prefer Must Preserve Default Label Order");
        Check(MetricPresentation.Window(gravityMetrics, false, prefer: m => m.Label.StartsWith("Claude", StringComparison.Ordinal))?.Label == "Claude 5h"
            && MetricPresentation.Window(gravityMetrics, true, prefer: m => m.Label.StartsWith("Claude", StringComparison.Ordinal))?.Label == "Claude Weekly",
            "MetricPresentation.Window Must Prefer Starred Secondary Windows Over Primary Labels");
        Check(MetricPresentation.Window(gravityMetrics, false, prefer: _ => false)?.Label == "Gemini 5h"
            && MetricPresentation.Window(gravityMetrics, true, prefer: _ => false)?.Label == "Gemini",
            "MetricPresentation.Window Must Fall Back To Usable Match When No Preferred Metric Matches");
        Check(MetricPresentation.Window(gravityMetrics, false, usable: m => m.Label != "Claude 5h", prefer: m => m.Label.StartsWith("Claude", StringComparison.Ordinal))?.Label == "Gemini 5h",
            "MetricPresentation.Window Must Not Select Unusable Preferred Metrics");

        // 2. Single-window Favorites: shows only 5h bar, omits Week bar and weekly pace warning, and preserves row width.
        var singleStore = new AccountStore(Path.Combine(directory, "overview-favorites-single"));
        var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only"));
        singleStore.Add(claude);
        singleStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.Usage = UsageDisplay.Remaining;
            s.Display.FavoritesOnly = true;
            s.Pins[AccountStore.MetricKey(claude.Id, "Session")] = true;
            s.Pins[AccountStore.MetricKey(claude.Id, "Weekly")] = false;
        });
        var singleStatuses = new Dictionary<Guid, AccountStatus>
        {
            [claude.Id] = new()
            {
                Snapshot = new("Max", [
                    new("Session", 25, ResetsAt: now.AddHours(3)),
                    new("Weekly", 85, ResetsAt: now.AddHours(120))
                ]),
                FetchedAt = now
            }
        };
        var singleShell = new ShellView(singleStore, false);
        singleShell.Render(singleStatuses, false, "Fixture");
        Render(singleShell, 440, 600, null);
        var favTexts = Descendants(singleShell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        var favCellNames = Descendants(singleShell.Dashboard).OfType<C.Grid>().Select(AutomationProperties.GetName).Where(n => !string.IsNullOrEmpty(n)).ToArray();
        Check(favTexts.Contains("5h") && !favTexts.Contains("Week"),
            "Favorites Mode With Only Session Starred Must Render 5h Bar And Omit Week Bar");
        Check(favCellNames.Any(n => n.StartsWith("Session:", StringComparison.Ordinal))
            && !favCellNames.Any(n => n.StartsWith("Weekly:", StringComparison.Ordinal)),
            "Favorites Mode With Only Session Starred Must Render Only Session Cell");
        Check(!favTexts.Contains("Weekly usage above pace"),
            "Favorites Mode With Unstarred Weekly Must Omit Weekly Pace Warning");
        var favoritesCardWidth = Descendants(singleShell.Dashboard).OfType<C.Border>().First(b => AutomationProperties.GetName(b) == "Accounts").ActualWidth;

        singleStore.Edit(s => s.Display.FavoritesOnly = false);
        singleShell.Render(singleStatuses, false, "Fixture");
        Render(singleShell, 440, 600, null);
        var allTexts = Descendants(singleShell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(allTexts.Contains("5h") && allTexts.Contains("Week") && allTexts.Contains("Weekly usage above pace"),
            "All Mode Must Restore Week Bar And Weekly Pace Warning");
        var allCardWidth = Descendants(singleShell.Dashboard).OfType<C.Border>().First(b => AutomationProperties.GetName(b) == "Accounts").ActualWidth;
        Check(Math.Abs(favoritesCardWidth - allCardWidth) < 0.5,
            "Toggling Between Favorites And All Must Not Shift Row Width");

        // 3. Antigravity Claude star priority in Overview (both All and Favorites modes).
        var gravityStore = new AccountStore(Path.Combine(directory, "overview-favorites-antigravity"));
        var gravityAccount = new Account(Guid.NewGuid(), ProviderKind.Antigravity, "Studio", new Credential("fixture-only"));
        gravityStore.Add(gravityAccount);
        gravityStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.Usage = UsageDisplay.Remaining;
            s.Display.FavoritesOnly = false;
            s.Pins[AccountStore.MetricKey(gravityAccount.Id, "Gemini 5h")] = false;
            s.Pins[AccountStore.MetricKey(gravityAccount.Id, "Gemini")] = false;
            s.Pins[AccountStore.MetricKey(gravityAccount.Id, "Claude 5h")] = true;
            s.Pins[AccountStore.MetricKey(gravityAccount.Id, "Claude Weekly")] = true;
        });
        var gravityStatuses = new Dictionary<Guid, AccountStatus>
        {
            [gravityAccount.Id] = new()
            {
                Snapshot = new("Pro", gravityMetrics),
                FetchedAt = now
            }
        };
        var gravityShell = new ShellView(gravityStore, false);
        gravityShell.Render(gravityStatuses, false, "Fixture");
        Render(gravityShell, 440, 600, null);
        var gravityAllCells = Descendants(gravityShell.Dashboard).OfType<C.Grid>().Select(AutomationProperties.GetName).Where(n => !string.IsNullOrEmpty(n)).ToArray();
        Check(gravityAllCells.Any(n => n.StartsWith("Claude 5h:", StringComparison.Ordinal))
            && gravityAllCells.Any(n => n.StartsWith("Claude Weekly:", StringComparison.Ordinal))
            && !gravityAllCells.Any(n => n.StartsWith("Gemini", StringComparison.Ordinal)),
            "Antigravity Overview Must Prioritize Starred Claude Windows Over Unstarred Gemini Windows In All Mode");

        gravityStore.Edit(s => s.Display.FavoritesOnly = true);
        gravityShell.Render(gravityStatuses, false, "Fixture");
        Render(gravityShell, 440, 600, null);
        var gravityFavCells = Descendants(gravityShell.Dashboard).OfType<C.Grid>().Select(AutomationProperties.GetName).Where(n => !string.IsNullOrEmpty(n)).ToArray();
        Check(gravityFavCells.Any(n => n.StartsWith("Claude 5h:", StringComparison.Ordinal))
            && gravityFavCells.Any(n => n.StartsWith("Claude Weekly:", StringComparison.Ordinal))
            && !gravityFavCells.Any(n => n.StartsWith("Gemini", StringComparison.Ordinal)),
            "Antigravity Overview Must Display Starred Claude Windows In Favorites Mode");

        // 4. Non-window provider Favorites summary respects store.Ordered and hides unstarred/hidden metrics.
        var cursorStore = new AccountStore(Path.Combine(directory, "overview-favorites-cursor"));
        var cursor = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Team", new Credential("fixture-only"));
        cursorStore.Add(cursor);
        cursorStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.Usage = UsageDisplay.Remaining;
            s.Display.FavoritesOnly = true;
            s.MetricOrder[cursor.Id] = ["On-Demand", "Other Models", "Cursor Models"];
            s.Pins[AccountStore.MetricKey(cursor.Id, "Cursor Models")] = true;
            s.Pins[AccountStore.MetricKey(cursor.Id, "Other Models")] = false;
            s.Pins[AccountStore.MetricKey(cursor.Id, "On-Demand")] = true;
        });
        var cursorStatuses = new Dictionary<Guid, AccountStatus>
        {
            [cursor.Id] = new()
            {
                Snapshot = new("Pro", [
                    new("Cursor Models", 20),
                    new("Other Models", 40),
                    new("On-Demand", 12, Limit: 50, Unit: "usd")
                ]),
                FetchedAt = now
            }
        };
        var cursorShell = new ShellView(cursorStore, false);
        cursorShell.Render(cursorStatuses, false, "Fixture");
        Render(cursorShell, 440, 600, null);
        var cursorTexts = Descendants(cursorShell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(cursorTexts.Contains("On-Demand $38.00 left · Cursor Models 80% left"),
            "Non-Window Provider Favorites Summary Must Join Only Starred Metrics In Store.Ordered Order");

        cursorStore.Edit(s => s.Hidden.Add(AccountStore.MetricKey(cursor.Id, "On-Demand")));
        cursorShell.Render(cursorStatuses, false, "Fixture");
        Render(cursorShell, 440, 600, null);
        var cursorAfterHideTexts = Descendants(cursorShell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(cursorAfterHideTexts.Contains("Cursor Models 80% left")
            && !cursorAfterHideTexts.Any(t => t.Contains("On-Demand", StringComparison.Ordinal)),
            "Non-Window Provider Favorites Summary Must Omit Hidden Metrics Even When Starred");

        // 5. Mixed starred window + non-window metric in Favorites mode renders remaining starred metric below the window bar.
        var mixedStore = new AccountStore(Path.Combine(directory, "overview-favorites-mixed"));
        var mixedAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Plus", new Credential("fixture-only"));
        mixedStore.Add(mixedAccount);
        mixedStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.Usage = UsageDisplay.Remaining;
            s.Display.FavoritesOnly = true;
            s.Pins[AccountStore.MetricKey(mixedAccount.Id, "Session")] = true;
            s.Pins[AccountStore.MetricKey(mixedAccount.Id, "Weekly")] = false;
            s.Pins[AccountStore.MetricKey(mixedAccount.Id, "Extra Usage")] = true;
        });
        var mixedStatuses = new Dictionary<Guid, AccountStatus>
        {
            [mixedAccount.Id] = new()
            {
                Snapshot = new("Pro", [
                    new("Session", 25, ResetsAt: now.AddHours(2)),
                    new("Weekly", 60, ResetsAt: now.AddDays(4)),
                    new("Extra Usage", 10, Limit: 50, Unit: "usd")
                ]),
                FetchedAt = now
            }
        };
        var mixedShell = new ShellView(mixedStore, false);
        mixedShell.Render(mixedStatuses, false, "Fixture");
        Render(mixedShell, 440, 600, null);
        var mixedTexts = Descendants(mixedShell.Dashboard).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(mixedTexts.Contains("5h") && !mixedTexts.Contains("Week") && mixedTexts.Contains("Extra Usage $40.00 left"),
            "Favorites Mode Must Render Remaining Starred Non-Window Metrics Below The Starred Window Bar");

        // 6. Initial row expansion in Favorites mode picks first visible account with a starred weekly window, or none if none exists.
        var expandStore = new AccountStore(Path.Combine(directory, "overview-favorites-expand"));
        var sessionOnly = new Account(Guid.NewGuid(), ProviderKind.Claude, "SessionOnly", new Credential("fixture-only"));
        var weeklyStarred = new Account(Guid.NewGuid(), ProviderKind.Codex, "WeeklyStarred", new Credential("fixture-only"));
        expandStore.Add(sessionOnly);
        expandStore.Add(weeklyStarred);
        expandStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.FavoritesOnly = true;
            s.Pins[AccountStore.MetricKey(sessionOnly.Id, "Session")] = true;
            s.Pins[AccountStore.MetricKey(sessionOnly.Id, "Weekly")] = false;
            s.Pins[AccountStore.MetricKey(weeklyStarred.Id, "Session")] = false;
            s.Pins[AccountStore.MetricKey(weeklyStarred.Id, "Weekly")] = true;
        });
        var expandStatuses = new Dictionary<Guid, AccountStatus>
        {
            [sessionOnly.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 20, ResetsAt: now.AddHours(3)), new("Weekly", 40, ResetsAt: now.AddDays(4))]),
                FetchedAt = now
            },
            [weeklyStarred.Id] = new()
            {
                Snapshot = new("Plus", [new("Session", 15, ResetsAt: now.AddHours(3)), new("Weekly", 35, ResetsAt: now.AddDays(4))]),
                FetchedAt = now
            }
        };
        var expandShell = new ShellView(expandStore, false);
        expandShell.Render(expandStatuses, false, "Fixture");
        Render(expandShell, 440, 600, null);
        var firstHeader = Descendants(expandShell.Dashboard).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Claude SessionOnly");
        var secondHeader = Descendants(expandShell.Dashboard).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "ChatGPT WeeklyStarred");
        Check(AutomationProperties.GetItemStatus(firstHeader) == "Collapsed" && AutomationProperties.GetItemStatus(secondHeader) == "Expanded",
            "Initial Expansion In Favorites Mode Must Select First Visible Account With A Starred Weekly Window");

        var noneExpandStore = new AccountStore(Path.Combine(directory, "overview-favorites-expand-none"));
        noneExpandStore.Add(sessionOnly);
        noneExpandStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.FavoritesOnly = true;
            s.Pins[AccountStore.MetricKey(sessionOnly.Id, "Session")] = true;
            s.Pins[AccountStore.MetricKey(sessionOnly.Id, "Weekly")] = false;
        });
        var noneExpandShell = new ShellView(noneExpandStore, false);
        noneExpandShell.Render(new Dictionary<Guid, AccountStatus> { [sessionOnly.Id] = expandStatuses[sessionOnly.Id] }, false, "Fixture");
        Render(noneExpandShell, 440, 600, null);
        var onlyHeader = Descendants(noneExpandShell.Dashboard).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Claude SessionOnly");
        Check(AutomationProperties.GetItemStatus(onlyHeader) == "Collapsed",
            "Initial Expansion In Favorites Mode Must Leave Rows Collapsed When No Visible Account Has A Starred Weekly Window");
    }

    private static void CheckSettingsDialogsAndMiniWidgetUx(string directory)
    {
        // 1. Settings preserves ScrollViewer.VerticalOffset on Companion toggles and RefreshPreferences,
        //    and resets scroll offset when navigating fresh from Overview.
        var settingsDir = Path.Combine(directory, "settings-ux");
        var settingsStore = new AccountStore(settingsDir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only"));
        settingsStore.Add(account);
        settingsStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Companion.Enabled = true;
            s.Companion.LanEnabled = false;
            s.Companion.PairedDevices.Add(new CompanionDevice("dev-1", "hash-1", DateTimeOffset.UtcNow, "https", "Pixel 9"));
        });
        var errors = new List<(string Message, string Title)>();
        var shell = new ShellView(settingsStore, false);
        shell.ErrorRequested = (message, title) => errors.Add((message, title));
        shell.Navigate("Settings", SettingsTab.Companion);
        Render(shell, 440, 400, null);
        var scroll = Descendants(shell).OfType<C.ScrollViewer>().First();
        Check(scroll.ScrollableHeight > 120, "Settings Page Must Be Scrollable In Compact Viewport");
        scroll.ScrollToVerticalOffset(120);
        Render(shell, 440, 400, null);
        Check(scroll.VerticalOffset >= 100, "Settings ScrollViewer Must Scroll To Target Offset");

        var lanToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi");
        lanToggle.IsChecked = true;
        Render(shell, 440, 400, null);
        var afterToggleScroll = Descendants(shell).OfType<C.ScrollViewer>().First();
        Check(afterToggleScroll.VerticalOffset >= 100, "Toggling Companion Setting Must Preserve Settings Scroll Offset");

        shell.RefreshPreferences();
        Render(shell, 440, 400, null);
        var afterRefreshScroll = Descendants(shell).OfType<C.ScrollViewer>().First();
        Check(afterRefreshScroll.VerticalOffset >= 100, "RefreshPreferences On Settings Must Preserve Scroll Offset");

        shell.Navigate("Overview");
        shell.Navigate("Settings");
        Render(shell, 440, 400, null);
        var freshScroll = Descendants(shell).OfType<C.ScrollViewer>().First();
        Check(freshScroll.VerticalOffset == 0 && shell.CurrentSettingsTab == SettingsTab.General, "Fresh Navigation To Settings Must Start At Top Of General Tab");

        // 2. Per-account Companion share toggle reverts and shows localized error when persistence throws.
        shell.Navigate("Settings", SettingsTab.Companion);
        Render(shell, 440, 400, null);
        var shareToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Share Work");
        Check(shareToggle.IsChecked == false, "New Account Must Start Unshared In Companion Settings");
        errors.Clear();
        using (new FileStream(Path.Combine(settingsDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            shareToggle.IsChecked = true;
        }
        Check(shareToggle.IsChecked == false && !settingsStore.State.Companion.SharedAccounts.Contains(account.Id),
            "Failed Companion Share Toggle Must Revert CheckBox To Persisted State");
        Check(errors.Count == 1 && errors[0].Message == AppStrings.Get("Error.Storage", settingsStore.State.Display),
            "Failed Companion Share Toggle Must Report Friendly Localized Storage Error");

        // 2b. Settings toggle and EditDisplay errors route through ErrorRequested and reset UI state.
        shell.Navigate("Settings", SettingsTab.General);
        Render(shell, 440, 400, null);
        var notificationsToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Low Usage Alerts");
        Check(notificationsToggle.IsChecked == false && !settingsStore.State.Notifications,
            "Low Usage Alerts Must Start Disabled");
        errors.Clear();
        using (new FileStream(Path.Combine(settingsDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            notificationsToggle.IsChecked = true;
        }
        Render(shell, 440, 400, null);
        var resetNotificationsToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Low Usage Alerts");
        Check(resetNotificationsToggle.IsChecked == false && !settingsStore.State.Notifications,
            "Failed Notifications Toggle Must Reset CheckBox And Keep Persisted State");
        Check(errors.Count == 1
            && errors[0].Title == "OpenUsage"
            && errors[0].Message == AppStrings.Get("Error.Storage", settingsStore.State.Display),
            "Failed Notifications Toggle Must Route Friendly Storage Error Through ErrorRequested");

        Action<bool> failingLaunchHandler = _ => throw new InvalidOperationException("Launch registration failed");
        shell.LaunchAtLoginChanged += failingLaunchHandler;
        try
        {
            var launchToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Launch At Sign-In");
            Check(launchToggle.IsChecked == false, "Launch At Sign-In Must Start Disabled");
            errors.Clear();
            launchToggle.IsChecked = true;
            Render(shell, 440, 400, null);
            var resetLaunchToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Launch At Sign-In");
            Check(resetLaunchToggle.IsChecked == false,
                "Failed Launch At Sign-In Toggle Must Reset CheckBox To Persisted State");
            Check(errors.Count == 1
                && errors[0].Title == "OpenUsage"
                && errors[0].Message == AppStrings.Get("Error.Generic", settingsStore.State.Display),
                "Failed Launch At Sign-In Toggle Must Route Friendly Error Through ErrorRequested");
        }
        finally
        {
            shell.LaunchAtLoginChanged -= failingLaunchHandler;
        }

        shell.Navigate("Settings", SettingsTab.Display);
        Render(shell, 440, 400, null);
        var favoritesToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Favorites Only");
        Check(favoritesToggle.IsChecked == false && !settingsStore.State.Display.FavoritesOnly,
            "Favorites Only Must Start Disabled");
        errors.Clear();
        using (new FileStream(Path.Combine(settingsDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            favoritesToggle.IsChecked = true;
        }
        Render(shell, 440, 400, null);
        var resetFavoritesToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Favorites Only");
        Check(resetFavoritesToggle.IsChecked == false && !settingsStore.State.Display.FavoritesOnly,
            "Failed EditDisplay On Settings Must Reset CheckBox And Keep Persisted State");
        Check(errors.Count == 1
            && errors[0].Title == "OpenUsage"
            && errors[0].Message == AppStrings.Get("Error.Storage", settingsStore.State.Display),
            "Failed EditDisplay On Settings Must Route Friendly Storage Error Through ErrorRequested");

        shell.Navigate("Overview");
        Render(shell, 440, 400, null);
        var quickFavoritesButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Favorites");
        errors.Clear();
        using (new FileStream(Path.Combine(settingsDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Click(quickFavoritesButton);
        }
        Render(shell, 440, 400, null);
        var afterErrorFavoritesButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Favorites");
        Check(afterErrorFavoritesButton.Tag is null && !settingsStore.State.Display.FavoritesOnly,
            "Failed EditDisplay On Overview Must Keep Overview Active And Preserve Unselected Favorites State");
        Check(errors.Count == 1
            && errors[0].Title == "OpenUsage"
            && errors[0].Message == AppStrings.Get("Error.Storage", settingsStore.State.Display),
            "Failed EditDisplay On Overview Must Route Friendly Storage Error Through ErrorRequested");

        // 3. LoginPromptForm Copy Link and Copy Code confirm inline and survive COMException.
        var originalClipboardWriter = WindowsIntegration.ClipboardTextWriter;
        try
        {
            var copiedValues = new List<string>();
            WindowsIntegration.ClipboardTextWriter = text => copiedValues.Add(text);
            using var cts = new CancellationTokenSource();
            using var prompt = new LoginPromptForm(
                new LoginPrompt("Sign in to continue.", Url: "https://example.com/device", Code: "ABCD-1234"),
                cts.Token,
                new DisplayPreferences { Language = AppLanguage.En });
            var promptSurface = (FrameworkElement)prompt.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(promptSurface, 440, 320, null);

            var copyLink = Descendants(promptSurface).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Copy Link");
            var copyCode = Descendants(promptSurface).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Copy Code");
            Click(copyLink);
            Check(copiedValues.Last() == "https://example.com/device" && Equals(copyLink.Content, "Copied"),
                "Copy Link Must Copy URL And Show Inline Copied Confirmation");
            Click(copyCode);
            Check(copiedValues.Last() == "ABCD-1234" && Equals(copyCode.Content, "Copied"),
                "Copy Code Must Copy Device Code And Show Inline Copied Confirmation");

            WindowsIntegration.ClipboardTextWriter = _ => throw new System.Runtime.InteropServices.COMException("CLIPBRD_E_CANT_OPEN", unchecked((int)0x800401D0));
            Click(copyLink);
            Render(promptSurface, 440, 320, null);
            var expectedClipboardError = AppStrings.Get("Error.Clipboard", new DisplayPreferences { Language = AppLanguage.En });
            var errorBlock = Descendants(promptSurface).OfType<C.TextBlock>().SingleOrDefault(t => t.Text == expectedClipboardError);
            Check(errorBlock is not null && errorBlock.Visibility == Visibility.Visible,
                "Clipboard COMException Must Be Handled Without Crashing And Show Inline Error");
            Check(ReferenceEquals(errorBlock!.Foreground, promptSurface.TryFindResource("Danger")),
                "Clipboard Error In LoginPromptForm Must Use Danger Foreground");
        }
        finally
        {
            WindowsIntegration.ClipboardTextWriter = originalClipboardWriter;
        }

        // 4. AddAccountForm styles validation errors with Danger and neutral status with Muted.
        using (var api = new Api())
        using (var addDialog = new AddAccountForm(settingsStore, api))
        {
            var addSurface = (FrameworkElement)addDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(addSurface, 430, 470, null);
            var providerCombo = Descendants(addSurface).OfType<C.ComboBox>().Single();
            providerCombo.SelectedIndex = 8; // OpenRouter (API key)
            Render(addSurface, 430, 470, null);
            var neutralStatus = Descendants(addSurface).OfType<C.TextBlock>()
                .Single(t => t.Text == AppStrings.Get("AddAccount.StatusApiKey", settingsStore.State.Display));
            Check(ReferenceEquals(neutralStatus.Foreground, addSurface.TryFindResource("Muted")),
                "AddAccountForm Neutral Status Must Use Muted Foreground");

            addDialog.SubmitAsync().GetAwaiter().GetResult();
            Render(addSurface, 430, 470, null);
            var invalidStatus = Descendants(addSurface).OfType<C.TextBlock>()
                .Single(t => t.Text == AppStrings.Get("AddAccount.InvalidApiKey", settingsStore.State.Display));
            Check(ReferenceEquals(invalidStatus.Foreground, addSurface.TryFindResource("Danger")),
                "AddAccountForm Validation Error Must Use Danger Foreground");

            providerCombo.SelectedIndex = 0; // OAuth provider resets to neutral
            Render(addSurface, 430, 470, null);
            var resetStatus = Descendants(addSurface).OfType<C.TextBlock>()
                .Single(t => t.Text == AppStrings.Get("AddAccount.StatusBrowser", settingsStore.State.Display));
            Check(ReferenceEquals(resetStatus.Foreground, addSurface.TryFindResource("Muted")),
                "Switching Provider In AddAccountForm Must Restore Muted Foreground");
        }

        // 5. Mini Widget TextSize scaling, MenuSignature rebuild, AlertForm Surface brush, and Flyout empty state.
        var miniStore = new AccountStore(Path.Combine(directory, "mini-ux"));
        miniStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.TextSize = 100; s.Display.MiniCollapsed = false; });
        var emptyFlyout = new MiniFlyoutView();
        emptyFlyout.Render(miniStore, [], null, "No accounts yet");
        Render(emptyFlyout, 420, 200, null);
        Check(Descendants(emptyFlyout).OfType<C.TextBlock>().Any(t => t.Text == "No usage yet"),
            "MiniFlyoutView Must Render Localized Empty State When No Usage Rows Exist");

        miniStore.Edit(s => s.Display.TextSize = 125);
        emptyFlyout.Render(miniStore, [], null, "No accounts yet");
        Check(((ScaleTransform)emptyFlyout.LayoutTransform).ScaleX == 1.25,
            "MiniFlyoutView Must Apply TextSize ScaleTransform On Render");

        using (var miniWidgetForm = new MiniWidgetForm(miniStore))
        {
            miniStore.Edit(s => s.Display.TextSize = 100);
            miniWidgetForm.Render(new Dictionary<Guid, AccountStatus>(), "Fixture");
            var miniView = (MiniWidgetView)miniWidgetForm.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            var menuAt100 = miniView.ContextMenu;
            Check(((ScaleTransform)miniView.LayoutTransform).ScaleX == 1.0,
                "MiniWidgetView Must Scale At 1.0 For TextSize 100");

            miniStore.Edit(s => s.Display.TextSize = 125);
            miniWidgetForm.Render(new Dictionary<Guid, AccountStatus>(), "Fixture");
            Check(((ScaleTransform)miniView.LayoutTransform).ScaleX == 1.25,
                "MiniWidgetView Must Re-Apply TextSize ScaleTransform On Render");
            Check(!ReferenceEquals(menuAt100, miniView.ContextMenu),
                "MiniWidgetForm Must Rebuild ContextMenu When TextSize Changes");
            Check(((ScaleTransform)miniView.ContextMenu.LayoutTransform).ScaleX == 1.25,
                "MiniWidgetForm ContextMenu Must Apply TextSize ScaleTransform");

            miniWidgetForm.ShowAlert(ProviderKind.Claude, "Claude · Work", "Session: 10% left", UsageAlertSeverity.Critical);
            var alertView = miniWidgetForm.AlertView!;
            Check(((ScaleTransform)alertView.LayoutTransform).ScaleX == 1.25,
                "AlertForm Must Apply TextSize ScaleTransform");
            var alertBorder = (C.Border)alertView.Content;
            var alertLocalBg = alertBorder.ReadLocalValue(C.Border.BackgroundProperty);
            Check(alertLocalBg != DependencyProperty.UnsetValue && alertLocalBg is not SolidColorBrush,
                "AlertForm Pill Background Must Use DynamicResource Surface Instead Of Hardcoded Brushes.Black");
            var highContrastSurface = new SolidColorBrush(Colors.White);
            alertView.Resources["Surface"] = highContrastSurface;
            Check(ReferenceEquals(alertBorder.Background, highContrastSurface),
                "AlertForm Pill Background Must Dynamically Resolve Surface Resource");

            // Queueing, deduplication, FIFO advance, Success brush, cap at 10, and flyout clearing.
            miniWidgetForm.ShowAlert(ProviderKind.Claude, "Claude · Work", "Session: 10% left", UsageAlertSeverity.Critical); // duplicate of active
            Check(miniWidgetForm.QueuedAlertCount == 0, "Duplicate of active alert must not enqueue");
            miniWidgetForm.ShowAlert(ProviderKind.Codex, "ChatGPT · Personal", "Session reset · 100% left", UsageAlertSeverity.Success);
            miniWidgetForm.ShowAlert(ProviderKind.Codex, "ChatGPT · Personal", "Session reset · 100% left", UsageAlertSeverity.Success); // duplicate of queued
            Check(miniWidgetForm.QueuedAlertCount == 1, "Duplicate queued alert must be skipped");
            for (var i = 0; i < 15; i++)
                miniWidgetForm.ShowAlert(ProviderKind.Cursor, $"Cursor · #{i}", $"Weekly: {20 - (i % 10)}% left", UsageAlertSeverity.Warning);
            Check(miniWidgetForm.QueuedAlertCount == 10, "Alert queue must be capped at 10 pending items");

            miniWidgetForm.SimulateAlertTimeout();
            Check(miniWidgetForm.QueuedAlertCount == 9 && miniWidgetForm.IsAlertVisible, "Timeout must advance FIFO to next queued alert");
            var successAlertView = miniWidgetForm.AlertView!;
            var successAccent = Descendants(successAlertView).OfType<C.Border>().First(b => b.Width == 3);
            Check(ReferenceEquals(successAccent.Background, successAlertView.TryFindResource("Success")),
                "Quota reset alert must resolve Success theme brush");

            miniWidgetForm.ShowFlyout();
            Check(miniWidgetForm.QueuedAlertCount == 0 && !miniWidgetForm.IsAlertVisible,
                "Opening flyout must clear pending alerts and hide active alert");

            // Paused account timestamps must not leak into MiniWidgetForm.LastUpdated.
            var activeAcc = new Account(Guid.NewGuid(), ProviderKind.Claude, "Active", new Credential("tok-a"));
            var pausedAcc = new Account(Guid.NewGuid(), ProviderKind.Codex, "Paused", new Credential("tok-p"));
            miniStore.Add(activeAcc);
            miniStore.Add(pausedAcc);
            miniStore.SetEnabled(pausedAcc.Id, false);
            var activeTime = DateTimeOffset.UtcNow.AddMinutes(-10);
            var pausedTime = DateTimeOffset.UtcNow;
            var tsStatuses = new Dictionary<Guid, AccountStatus>
            {
                [activeAcc.Id] = new AccountStatus { FetchedAt = activeTime, Snapshot = new UsageSnapshot("Pro", [new("Session", 20)]) },
                [pausedAcc.Id] = new AccountStatus { FetchedAt = pausedTime, Snapshot = new UsageSnapshot("Plus", [new("Session", 30)]) }
            };
            miniWidgetForm.Render(tsStatuses, "Fixture");
            Check(miniWidgetForm.LastUpdated == activeTime, "MiniWidgetForm.Render must exclude paused account FetchedAt timestamps");

            // Overview all-paused empty state + Accounts Paused pill & inline Resume button.
            miniStore.SetEnabled(activeAcc.Id, false);
            var overview = new DashboardView(manage: false);
            var manageOpened = false;
            overview.ManageRequested += () => manageOpened = true;
            overview.Render(miniStore, tsStatuses);
            // The visual tree only exists after a layout pass.
            overview.Measure(new System.Windows.Size(420, 800));
            overview.Arrange(new Rect(0, 0, 420, 800));
            overview.UpdateLayout();
            Check(Descendants(overview).OfType<C.TextBlock>().Any(t => t.Text == AppStrings.Get("Dashboard.Empty.TitlePaused", miniStore.State.Display)),
                "Overview must show all-paused empty title when all accounts are paused");
            var openAccountsBtn = Descendants(overview).OfType<C.Button>()
                .Single(b => Equals(b.Content, AppStrings.Get("Dashboard.Empty.OpenAccounts", miniStore.State.Display)));
            openAccountsBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(manageOpened, "All-paused empty state Open Accounts button must raise ManageRequested");

            var manageView = new DashboardView(manage: true);
            manageView.Render(miniStore, tsStatuses);
            manageView.Measure(new System.Windows.Size(420, 800));
            manageView.Arrange(new Rect(0, 0, 420, 800));
            manageView.UpdateLayout();
            Check(Descendants(manageView).OfType<C.TextBlock>().Any(t => t.Text == AppStrings.Get("Dashboard.PausedBadge", miniStore.State.Display)),
                "Accounts paused card must display Paused pill");
            Check(!Descendants(manageView).OfType<C.TextBlock>().Any(t => t.Text is "Pro" or "Plus"),
                "Accounts paused card must hide stale Plan badge");
            var resumeBtn = Descendants(manageView).OfType<C.Button>()
                .First(b => Equals(b.Content, AppStrings.Get("Dashboard.ResumeAction", miniStore.State.Display)));
            resumeBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(miniStore.IsEnabled(activeAcc.Id) || miniStore.IsEnabled(pausedAcc.Id),
                "Clicking inline Resume button must re-enable the paused account");
        }
    }

    private static void CheckSettingsTabsAndCompanionCopy(string directory)
    {
        var tabDir = Path.Combine(directory, "settings-tabs-companion");
        var tabStore = new AccountStore(tabDir);
        tabStore.Add(new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only")));
        tabStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Light;
            s.Display.TextSize = 100;
            s.Companion.Enabled = false;
            s.Companion.BluetoothEnabled = false;
            s.Companion.LanEnabled = false;
            s.Companion.PairedDevices.Clear();
        });

        var shell = new ShellView(tabStore, false);
        Render(shell, 520, 620, null);

        var settingsNavButton = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Settings");
        Click(settingsNavButton);
        Render(shell, 520, 620, null);

        bool IsEffectivelyVisible(DependencyObject node)
        {
            for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
                if (ReferenceEquals(current, shell)) break;
            }
            return true;
        }

        List<string> ActiveTabTexts()
            => Descendants(Descendants(shell).OfType<C.ScrollViewer>().First()).OfType<C.TextBlock>().Select(t => t.Text).ToList();

        Check(shell.CurrentSettingsTab == SettingsTab.General,
            "Clicking Settings Header Button Must Open General Tab");
        var generalTexts = ActiveTabTexts();
        Check(generalTexts.Contains("Appearance") && generalTexts.Contains("General"),
            "General Settings Tab Must Show Appearance And General Groups");
        Check(!generalTexts.Contains("Usage Display")
            && !generalTexts.Contains("Mini Widget")
            && !generalTexts.Contains("Android Companion")
            && !generalTexts.Contains("Updates"),
            "General Settings Tab Must Not Render Other Tab Groups");

        var tabButtons = Descendants(shell).OfType<C.Button>().Where(b => b.DataContext is SettingsTab).ToList();
        Check(tabButtons.Count == 4, "Settings Tab Bar Must Render All 4 Tabs");
        foreach (var tabBtn in tabButtons)
        {
            var tab = (SettingsTab)tabBtn.DataContext!;
            var expectedLabel = AppStrings.Get($"Settings.Tab.{tab}", tabStore.State.Display);
            Check(AutomationProperties.GetName(tabBtn) == expectedLabel,
                $"Settings Tab {tab} Must Set AutomationProperties.Name");
            Check(AutomationProperties.GetItemStatus(tabBtn) == (tab == SettingsTab.General ? "Selected" : ""),
                $"Settings Tab {tab} Must Report Selected ItemStatus Only When Active");
            Check(tabBtn.Focusable && tabBtn.IsTabStop,
                $"Settings Tab {tab} Must Be Keyboard Focusable");
        }

        // Switching to Display tab.
        Click(tabButtons.Single(b => Equals(b.DataContext, SettingsTab.Display)));
        Render(shell, 520, 620, null);
        Check(shell.CurrentSettingsTab == SettingsTab.Display, "Clicking Display Tab Must Activate Display Tab");
        var displayTexts = ActiveTabTexts();
        Check(displayTexts.Contains("Usage Display")
            && displayTexts.Contains("Priority Limits")
            && displayTexts.Contains("Mini Widget"),
            "Display Settings Tab Must Show Usage Display, Priority Limits, And Mini Widget Groups");
        Check(!displayTexts.Contains("Appearance") && !displayTexts.Contains("Android Companion"),
            "Display Settings Tab Must Hide General And Companion Groups");

        // Switching to Updates tab.
        Click(Descendants(shell).OfType<C.Button>().Single(b => Equals(b.DataContext, SettingsTab.Updates)));
        Render(shell, 520, 620, null);
        Check(shell.CurrentSettingsTab == SettingsTab.Updates, "Clicking Updates Tab Must Activate Updates Tab");
        Check(ActiveTabTexts().Contains("Updates")
            && Descendants(shell).OfType<C.Button>().Any(b => Equals(b.Content, "Check for Updates")),
            "Updates Settings Tab Must Render Updates Group And Actions");

        // Switching to Companion tab: plain copy, Same Wi-Fi pairing gate, Bluetooth English copy, and Advanced details disclosure.
        Click(Descendants(shell).OfType<C.Button>().Single(b => Equals(b.DataContext, SettingsTab.Companion)));
        Render(shell, 520, 620, null);
        Check(shell.CurrentSettingsTab == SettingsTab.Companion, "Clicking Companion Tab Must Activate Companion Tab");

        Check(Descendants(shell).OfType<C.CheckBox>().Any(c => AutomationProperties.GetName(c) == "Remote Sync via Tailscale")
            && Descendants(shell).OfType<C.CheckBox>().Any(c => AutomationProperties.GetName(c) == "Share via Bluetooth")
            && Descendants(shell).OfType<C.CheckBox>().Any(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi"),
            "Companion Tab Must Use Plain-Language Toggle Labels");

        var lanToggleUnpaired = Descendants(shell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi");
        Check(!lanToggleUnpaired.IsEnabled,
            "Share On Same Wi-Fi Toggle Must Be Disabled When No Devices Are Paired");
        Check(Descendants(shell).OfType<C.TextBlock>()
            .Any(t => t.Text == AppStrings.Get("Settings.Companion.Lan.NeedsPairingHint", tabStore.State.Display)),
            "Share On Same Wi-Fi Must Show Pairing Required Hint When Unpaired");

        var bluetoothToggle = Descendants(shell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == "Share via Bluetooth");
        bluetoothToggle.IsChecked = true;
        Render(shell, 520, 620, null);
        Check(shell.CurrentSettingsTab == SettingsTab.Companion,
            "Toggling Companion Setting Must Keep Companion Tab Active");
        var visibleCollapsedTexts = Descendants(shell).OfType<C.TextBlock>()
            .Where(IsEffectivelyVisible)
            .Select(t => t.Text)
            .ToList();
        Check(visibleCollapsedTexts.Any(t => t.Contains("Add via Bluetooth", StringComparison.Ordinal))
            && !visibleCollapsedTexts.Any(t => t.Contains("Adicionar por Bluetooth", StringComparison.Ordinal)),
            "English Bluetooth Companion Instruction Must Use English Copy");

        var advancedToggle = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Advanced details");
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Collapsed",
            "Companion Advanced Details Must Start Collapsed");
        string[] technicalTokens = ["127.0.0.1", "GATT", "Host ID", "tailscale serve"];
        foreach (var token in technicalTokens)
        {
            Check(!visibleCollapsedTexts.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)),
                $"Collapsed Companion Tab Must Hide Technical Detail '{token}'");
        }

        Click(advancedToggle);
        Render(shell, 520, 620, null);
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Expanded",
            "Clicking Companion Advanced Details Must Report Expanded ItemStatus");
        var visibleExpandedTexts = Descendants(shell).OfType<C.TextBlock>()
            .Where(IsEffectivelyVisible)
            .Select(t => t.Text)
            .ToList();
        foreach (var token in technicalTokens)
        {
            Check(visibleExpandedTexts.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)),
                $"Expanded Companion Advanced Details Must Reveal Technical Detail '{token}'");
        }

        Click(advancedToggle);
        Render(shell, 520, 620, null);
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Collapsed",
            "Clicking Companion Advanced Details Again Must Collapse It");
        var visibleReCollapsedTexts = Descendants(shell).OfType<C.TextBlock>()
            .Where(IsEffectivelyVisible)
            .Select(t => t.Text)
            .ToList();
        foreach (var token in technicalTokens)
        {
            Check(!visibleReCollapsedTexts.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)),
                $"Re-Collapsed Companion Tab Must Hide Technical Detail '{token}'");
        }

        // Pairing a device enables Share on Same Wi-Fi and switches to normal LAN hint.
        tabStore.Edit(s => s.Companion.PairedDevices.Add(
            new CompanionDevice("dev-pair", "hash-pair", DateTimeOffset.UtcNow, "bluetooth", "Pixel 9")));
        shell.RefreshPreferences();
        Render(shell, 520, 620, null);
        Check(shell.CurrentSettingsTab == SettingsTab.Companion,
            "RefreshPreferences Must Keep Companion Tab Active");
        var lanTogglePaired = Descendants(shell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi");
        Check(lanTogglePaired.IsEnabled,
            "Share On Same Wi-Fi Toggle Must Enable Once A Device Is Paired");
        Check(Descendants(shell).OfType<C.TextBlock>()
            .Any(t => t.Text == AppStrings.Get("Settings.Companion.Lan.Hint", tabStore.State.Display)),
            "Share On Same Wi-Fi Must Show Standard Hint Once Paired");

        // All 4 tab labels fit within the 520px minimum window width at 100%, 110%, and 125% in EN and PT-BR.
        foreach (var lang in new[] { AppLanguage.En, AppLanguage.PtBr })
        {
            foreach (var textSize in new[] { 100, 110, 125 })
            {
                tabStore.Edit(s =>
                {
                    s.Display.Language = lang;
                    s.Display.TextSize = textSize;
                });
                shell.RefreshPreferences();
                Render(shell, 520, 620, null);
                var renderedTabs = Descendants(shell).OfType<C.Button>()
                    .Where(b => b.DataContext is SettingsTab)
                    .ToList();
                Check(renderedTabs.Count == 4, $"All 4 Settings Tabs Must Render For {lang} At {textSize}%");
                foreach (var tabBtn in renderedTabs)
                {
                    var bounds = tabBtn.TransformToAncestor(shell)
                        .TransformBounds(new Rect(0, 0, tabBtn.ActualWidth, tabBtn.ActualHeight));
                    Check(tabBtn.ActualWidth > 0 && bounds.Right <= 520.5,
                        $"Settings Tab {tabBtn.DataContext} Must Fit Inside 520px Width For {lang} At {textSize}% (Right={bounds.Right:F1})");
                }
            }
        }
    }

    private static void CheckMiniWidgetSeverityCues()
    {
        var now = DateTimeOffset.UtcNow;
        var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "Personal", new Credential("fixture-only"));
        var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only"));
        var cursor = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Side", new Credential("fixture-only"));
        var ahead = WeeklyPace.From(new Metric("Weekly", 55, ResetsAt: now.AddHours(115)), [], now)!;
        Check(ahead.RunsOut, "Weekly Pace Fixture Must Be Above Pace");

        // Intentionally leave Display = null on MiniRow to verify Render evaluates active display thresholds.
        var warningRow = new MiniRow(codex, "Cx", new Metric("Session", 75), new Metric("Weekly", 55, ResetsAt: now.AddHours(115)), ahead);
        var criticalRow = new MiniRow(claude, "C", new Metric("Session", 90), new Metric("Weekly", 40), null);
        var neutralRow = new MiniRow(cursor, "Cu", new Metric("Session", 20), null, null);
        var mixedRows = new[] { warningRow, criticalRow, neutralRow };

        var enDisplay = new DisplayPreferences { Language = AppLanguage.En, Usage = UsageDisplay.Remaining, MiniCollapsed = false };
        var ptDisplay = new DisplayPreferences { Language = AppLanguage.PtBr, Usage = UsageDisplay.Remaining, MiniCollapsed = false };

        // 1. Expanded mode: percentage severity tinting, static bar tones, cell a11y status, and High Contrast dynamic resolution.
        var expanded = new MiniWidgetView();
        expanded.Render(mixedRows, enDisplay);
        Render(expanded, 480, 64, null);
        Check(!Descendants(expanded).OfType<System.Windows.Shapes.Ellipse>().Any(),
            "Expanded Mini Widget Must Not Draw Alert Dots");

        C.TextBlock ValueBlock(string text) => Descendants(expanded).OfType<C.TextBlock>().Single(t => t.Text == text);
        var warnSession = ValueBlock("25%");
        var warnPaceWeekly = ValueBlock("45%");
        var critSession = ValueBlock("10%");
        var okWeekly = ValueBlock("60%");
        var okSession = ValueBlock("80%");
        var missingWeekly = ValueBlock("—");

        Check(warnSession.ReadLocalValue(C.TextBlock.ForegroundProperty) is not SolidColorBrush
            && ReferenceEquals(warnSession.Foreground, expanded.TryFindResource("Warning"))
            && warnSession.FontWeight == FontWeights.SemiBold,
            "Expanded Mini Warning Session Percentage Must Use Warning DynamicResource And SemiBold Weight");
        Check(warnPaceWeekly.ReadLocalValue(C.TextBlock.ForegroundProperty) is not SolidColorBrush
            && ReferenceEquals(warnPaceWeekly.Foreground, expanded.TryFindResource("Warning"))
            && warnPaceWeekly.FontWeight == FontWeights.SemiBold,
            "Expanded Mini Above-Pace Weekly Percentage Must Use Warning DynamicResource And SemiBold Weight");
        Check(critSession.ReadLocalValue(C.TextBlock.ForegroundProperty) is not SolidColorBrush
            && ReferenceEquals(critSession.Foreground, expanded.TryFindResource("Danger"))
            && critSession.FontWeight == FontWeights.SemiBold,
            "Expanded Mini Critical Percentage Must Use Danger DynamicResource And SemiBold Weight");
        Check(ReferenceEquals(okWeekly.Foreground, expanded.TryFindResource("Foreground")) && okWeekly.FontWeight == FontWeights.Normal
            && ReferenceEquals(okSession.Foreground, expanded.TryFindResource("Foreground")) && okSession.FontWeight == FontWeights.Normal
            && ReferenceEquals(missingWeekly.Foreground, expanded.TryFindResource("Foreground")) && missingWeekly.FontWeight == FontWeights.Normal,
            "Expanded Mini Normal And Missing Percentages Must Keep Foreground Brush And Normal Weight");

        var barFills = Descendants(expanded).OfType<C.Grid>()
            .Where(g => g.Height == 5 && g.Children.Count >= 2)
            .Select(g => (C.Border)g.Children[1])
            .ToArray();
        Check(barFills.Count(b => ReferenceEquals(b.Background, expanded.TryFindResource("S5h"))) == 3
            && barFills.Count(b => ReferenceEquals(b.Background, expanded.TryFindResource("Swk"))) == 2,
            "Expanded Mini Bar Fills Must Stay On Static S5h And Swk Brushes");
        Check(Descendants(expanded).OfType<C.Border>().Count(b => Equals(b.Tag, "PaceTick")) == 1,
            "Expanded Mini Weekly Bar With Pace Must Render Pace Tick Marker");

        var enCells = Descendants(expanded).OfType<C.Grid>()
            .Select(AutomationProperties.GetName)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToArray();
        Check(enCells.Single(n => n.StartsWith("ChatGPT:")).EndsWith(". Warning"),
            "Expanded Mini Warning Cell Must Append Localized Warning Status To AutomationProperties.Name");
        Check(enCells.Single(n => n.StartsWith("Claude:")).EndsWith(". Critical"),
            "Expanded Mini Critical Cell Must Append Localized Critical Status To AutomationProperties.Name");
        var neutralCellName = enCells.Single(n => n.StartsWith("Cursor:"));
        Check(!neutralCellName.Contains("Warning") && !neutralCellName.Contains("Critical"),
            "Expanded Mini Neutral Cell Must Omit Alert Status From AutomationProperties.Name");

        var hcDanger = new SolidColorBrush(Colors.Magenta);
        var hcWarning = new SolidColorBrush(Colors.Yellow);
        expanded.Resources["Danger"] = hcDanger;
        expanded.Resources["Warning"] = hcWarning;
        Check(ReferenceEquals(critSession.Foreground, hcDanger) && ReferenceEquals(warnSession.Foreground, hcWarning),
            "Expanded Mini Alerted Percentages Must Dynamically Resolve Overridden High Contrast Resources");
        expanded.Resources.Remove("Danger");
        expanded.Resources.Remove("Warning");

        // Custom thresholds passed to Render must apply to MiniRow instances with Display = null.
        var customThresholdDisplay = new DisplayPreferences { Language = AppLanguage.En, Usage = UsageDisplay.Remaining, WarningLeft = 40, CriticalLeft = 25 };
        expanded.Render([warningRow], customThresholdDisplay);
        Render(expanded, 220, 64, null);
        var promotedCritical = Descendants(expanded).OfType<C.TextBlock>().Single(t => t.Text == "25%");
        Check(ReferenceEquals(promotedCritical.Foreground, expanded.TryFindResource("Danger")),
            "MiniRow With Null Display Must Evaluate Severity Using Render Display Thresholds");
        Check(Descendants(expanded).OfType<C.Grid>().Select(AutomationProperties.GetName).Single(n => n.StartsWith("ChatGPT:")).EndsWith(". Critical"),
            "MiniRow With Null Display Must Reflect Active Render Thresholds In Cell AutomationProperties.Name");

        // Localized expanded cell status in pt-BR.
        expanded.Render([warningRow, criticalRow], ptDisplay);
        Render(expanded, 340, 64, null);
        var ptCells = Descendants(expanded).OfType<C.Grid>()
            .Select(AutomationProperties.GetName)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToArray();
        Check(ptCells.Single(n => n.StartsWith("ChatGPT:")).EndsWith(". Aviso")
            && ptCells.Single(n => n.StartsWith("Claude:")).EndsWith(". Crítico"),
            "Expanded Mini Cells Must Localize Alert Status In pt-BR");

        // 2. Collapsed mode: neutral/empty Border, Warning/Danger BorderBrush, Danger precedence, docked edges, a11y/ToolTip, and High Contrast.
        var collapsedEn = new DisplayPreferences { Language = AppLanguage.En, Usage = UsageDisplay.Remaining, MiniCollapsed = true };
        var collapsedPt = new DisplayPreferences { Language = AppLanguage.PtBr, Usage = UsageDisplay.Remaining, MiniCollapsed = true };
        var collapsed = new MiniWidgetView();

        collapsed.Render([], collapsedEn);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var emptyPill = (C.Button)collapsed.Content;
        Check(ReferenceEquals(emptyPill.BorderBrush, collapsed.TryFindResource("Border"))
            && AutomationProperties.GetName(emptyPill) == "Expand Mini Widget"
            && Equals(emptyPill.ToolTip, AutomationProperties.GetName(emptyPill)),
            "Empty Collapsed Mini Pill Must Keep Neutral Border And Unalerted Name And ToolTip");

        collapsed.Render([neutralRow], collapsedEn);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var neutralPill = (C.Button)collapsed.Content;
        var neutralPillName = AutomationProperties.GetName(neutralPill);
        Check(ReferenceEquals(neutralPill.BorderBrush, collapsed.TryFindResource("Border"))
            && neutralPillName.StartsWith("Expand Mini Widget")
            && !neutralPillName.Contains("Warning") && !neutralPillName.Contains("Critical")
            && Equals(neutralPill.ToolTip, neutralPillName),
            "Neutral Collapsed Mini Pill Must Keep Border Brush And Omit Alert Status");

        collapsed.Render([warningRow], collapsedEn, MiniDockEdges.Left);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var warningPill = (C.Button)collapsed.Content;
        var warningPillName = AutomationProperties.GetName(warningPill);
        Check(ReferenceEquals(warningPill.BorderBrush, collapsed.TryFindResource("Border"))
            && warningPill.BorderThickness.Left == 0
            && Descendants(warningPill).OfType<C.Viewbox>().Count() == 1
            && !Descendants(warningPill).OfType<C.TextBlock>().Any()
            && !Descendants(warningPill).OfType<System.Windows.Shapes.Ellipse>().Any(),
            "Warning Collapsed Mini Pill Must Keep Neutral Border While Preserving Docked Edge And Icon-Only Chrome");
        Check(warningPillName.StartsWith("Expand Mini Widget") && warningPillName.EndsWith(". Warning")
            && Equals(warningPill.ToolTip, warningPillName),
            "Warning Collapsed Mini Pill Must Keep Expand Prefix And Matching Warning Name And ToolTip");

        collapsed.Render([warningRow, criticalRow], collapsedEn, MiniDockEdges.Top);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var dangerPill = (C.Button)collapsed.Content;
        var dangerPillName = AutomationProperties.GetName(dangerPill);
        var dangerChrome = Descendants(dangerPill).OfType<C.Border>().First();
        Check(ReferenceEquals(dangerPill.BorderBrush, collapsed.TryFindResource("Border"))
            && ReferenceEquals(dangerChrome.BorderBrush, collapsed.TryFindResource("Border"))
            && dangerPill.BorderThickness.Top == 0
            && Descendants(dangerPill).OfType<C.Viewbox>().Count() == 2
            && !Descendants(dangerPill).OfType<C.TextBlock>().Any(),
            "Mixed Warning And Danger Collapsed Mini Pill Must Keep Neutral Border");
        Check(dangerPillName.StartsWith("Expand Mini Widget") && dangerPillName.EndsWith(". Critical")
            && Equals(dangerPill.ToolTip, dangerPillName),
            "Critical Collapsed Mini Pill Must Keep Expand Prefix And Matching Critical Name And ToolTip");

        var calmRings = Descendants(dangerPill).OfType<System.Windows.Shapes.Path>().Where(p => Equals(p.Tag, "CalmMicroRing")).ToArray();
        Check(calmRings.Length == 2
            && calmRings.All(p => !ReferenceEquals(p.Stroke, collapsed.TryFindResource("Danger"))
                && !ReferenceEquals(p.Stroke, collapsed.TryFindResource("Warning"))),
            "Collapsed Mini Pill Must Render Calm Provider Micro-Rings Without Alarm Danger Or Warning Brushes");

        collapsed.Resources["Danger"] = hcDanger;
        Check(ReferenceEquals(dangerPill.BorderBrush, collapsed.TryFindResource("Border"))
            && ReferenceEquals(dangerChrome.BorderBrush, collapsed.TryFindResource("Border")),
            "Collapsed Mini Pill BorderBrush Must Stay Neutral Even Under High Contrast Danger Resource");
        collapsed.Resources.Remove("Danger");

        collapsed.Render([warningRow], collapsedPt);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var ptWarnPill = (C.Button)collapsed.Content;
        Check(AutomationProperties.GetName(ptWarnPill).EndsWith(". Aviso") && Equals(ptWarnPill.ToolTip, AutomationProperties.GetName(ptWarnPill)),
            "Warning Collapsed Mini Pill Must Localize Status In pt-BR");

        collapsed.Render([warningRow, criticalRow], collapsedPt);
        collapsed.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(collapsed, collapsed.DesiredSize.Width, collapsed.DesiredSize.Height, null);
        var ptCritPill = (C.Button)collapsed.Content;
        Check(AutomationProperties.GetName(ptCritPill).EndsWith(". Crítico") && Equals(ptCritPill.ToolTip, AutomationProperties.GetName(ptCritPill)),
            "Critical Collapsed Mini Pill Must Localize Status In pt-BR");
    }

    private static void CheckDialogPolishAccountsLayoutAndOverviewRecovery(string directory)
    {
        var enDisplay = new DisplayPreferences { Theme = ColorTheme.Dark, Language = AppLanguage.En };

        // 1. Dark theme RadioButton style + FocusRing.
        var radioHost = new C.StackPanel();
        var radio = new C.RadioButton { Content = "Option A" };
        radioHost.Children.Add(radio);
        PresentationTheme.Apply(radioHost, enDisplay);
        Render(radioHost, 200, 40, null);
        Check(ReferenceEquals(radio.FocusVisualStyle, radioHost.TryFindResource("FocusRing")),
            "Dark Theme RadioButton Must Use FocusRing FocusVisualStyle");

        // 2. Rename dialog: ScrollViewer, blank-submit inline validation, IsCancel on Cancel.
        var sampleAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("tok"));
        var (renameDialog, renameInput) = MainForm.CreateRenameDialog(sampleAccount, enDisplay);
        using (renameDialog)
        {
            var renameSurface = (FrameworkElement)renameDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(renameSurface, 390, 205, null);
            Check(Descendants(renameSurface).OfType<C.ScrollViewer>().Any(), "Rename Dialog Must Wrap Content In ScrollViewer");
            var saveBtn = Descendants(renameSurface).OfType<C.Button>().Single(b => Equals(b.Content, "Save"));
            var cancelBtn = Descendants(renameSurface).OfType<C.Button>().Single(b => Equals(b.Content, "Cancel"));
            Check(cancelBtn.IsCancel, "Rename Dialog Cancel Button Must Set IsCancel");
            renameInput.Text = "   ";
            Click(saveBtn);
            Check(Descendants(renameSurface).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == "Enter an account name."),
                "Blank Rename Submit Must Show Inline Validation Error");
            renameInput.Text = "Personal";
            Check(!Descendants(renameSurface).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == "Enter an account name."),
                "Typing Non-Empty Name Must Clear Rename Validation Error");
        }

        // 3. LoginPromptForm: blank code submit inline validation + IsCancel on Cancel.
        using (var cts = new CancellationTokenSource())
        using (var prompt = new LoginPromptForm(new LoginPrompt("Paste code", AcceptsPastedCode: true), cts.Token, enDisplay))
        {
            var surface = (FrameworkElement)prompt.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
            Render(surface, 550, 470, null);
            var continueBtn = Descendants(surface).OfType<C.Button>().Single(b => Equals(b.Content, "Continue"));
            var cancelBtn = Descendants(surface).OfType<C.Button>().Single(b => Equals(b.Content, "Cancel"));
            Check(cancelBtn.IsCancel, "LoginPromptForm Cancel Button Must Set IsCancel");
            Click(continueBtn);
            Check(Descendants(surface).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == "Paste the authorization code before continuing."),
                "Blank LoginPromptForm Submit Must Show Inline Validation Error");
            var codeBox = Descendants(surface).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == "Authorization Code");
            codeBox.Text = "abc123";
            Check(!Descendants(surface).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == "Paste the authorization code before continuing."),
                "Typing Code Must Clear LoginPromptForm Validation Error");
            cts.Cancel();
        }

        // 4. Overview staleness badge + single-account Retry + unified recovery actions.
        var overviewDir = Path.Combine(directory, "overview-recovery");
        var overviewStore = new AccountStore(overviewDir);
        overviewStore.Edit(s => { s.Display.Language = AppLanguage.En; s.Display.Theme = ColorTheme.Light; s.Display.RefreshInterval = RefreshInterval.FiveMinutes; });
        var a1 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Alpha", new Credential("tok-1"));
        var a2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Beta", new Credential("tok-2"));
        overviewStore.Add(a1);
        var now = new DateTimeOffset(2026, 4, 20, 12, 0, 0, TimeSpan.Zero);
        var overview = new DashboardView(manage: false);
        PresentationTheme.Apply(overview, overviewStore.State.Display);
        IReadOnlySet<Guid>? retriedIds = null;
        overview.RefreshAccountsRequested += ids => retriedIds = ids;

        var singleStatuses = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new()
            {
                Snapshot = new UsageSnapshot("Max", [new Metric("Session", 30, ResetsAt: now.AddHours(2))]),
                FetchedAt = now.AddMinutes(-20),
                Error = "Could not reach the provider.",
                NeedsReauth = false
            }
        };
        overview.Render(overviewStore, singleStatuses, now);
        Render(overview, 440, 500, null);
        Check(Descendants(overview).OfType<C.TextBlock>().Any(t => t.Text == "Out of date"),
            "Stale Overview Account Must Render Out Of Date Badge");
        var retryBtn = Descendants(overview).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Retry Alpha");
        Click(retryBtn);
        Check(retriedIds is not null && retriedIds.SetEquals([a1.Id]),
            "Clicking Overview Retry Button Must Request Refresh For That Account");

        // Unified card with 1 transient error -> Retry; 1 reauth -> direct Sign In Again; 2 reauth -> Open Accounts.
        overviewStore.Add(a2);
        overviewStore.Edit(s => s.Display.UnifyAccounts = true);
        retriedIds = null;
        var unifiedTransient = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 20)]), FetchedAt = now.AddMinutes(-20) },
            [a2.Id] = new() { Error = "timeout", NeedsReauth = false, FetchedAt = now.AddMinutes(-1) }
        };
        overview.Render(overviewStore, unifiedTransient, now);
        Render(overview, 440, 500, null);
        Check(Descendants(overview).OfType<C.TextBlock>().Any(t => t.Text == "Out of date"),
            "Stale Unified Overview Card Must Render Out Of Date Badge");
        Click(Descendants(overview).OfType<C.Button>().Single(b => Equals(b.Content, "Retry")));
        Check(retriedIds is not null && retriedIds.SetEquals([a2.Id]),
            "Unified Card Transient Error Retry Must Target Only Errored Account IDs");

        Account? reauthed = null;
        overview.SignInAgainRequested += acc => reauthed = acc;
        var unifiedOneReauth = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Snapshot = new UsageSnapshot("Max", [new Metric("Session", 20)]), FetchedAt = now },
            [a2.Id] = new() { Error = "expired", NeedsReauth = true, FetchedAt = now }
        };
        overview.Render(overviewStore, unifiedOneReauth, now);
        Render(overview, 440, 500, null);
        Click(Descendants(overview).OfType<C.Button>().Single(b => Equals(b.Content, "Sign In Again")));
        Check(reauthed?.Id == a2.Id, "Unified Card With One Reauth Error Must Invoke Direct SignInAgainRequested");

        var manageOpened = false;
        overview.ManageRequested += () => manageOpened = true;
        var unifiedTwoReauth = new Dictionary<Guid, AccountStatus>
        {
            [a1.Id] = new() { Error = "expired", NeedsReauth = true, FetchedAt = now },
            [a2.Id] = new() { Error = "expired", NeedsReauth = true, FetchedAt = now }
        };
        overview.Render(overviewStore, unifiedTwoReauth, now);
        Render(overview, 440, 500, null);
        Click(Descendants(overview).OfType<C.Button>().Single(b => Equals(b.Content, "Open Accounts")));
        Check(manageOpened, "Unified Card With Multiple Reauth Errors Must Offer Open Accounts");
    }

    private static void CheckAmbientHealthAndFlyoutRecovery(string directory)
    {
        var dir = Path.Combine(directory, "ambient-ui");
        var store = new AccountStore(dir);
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.RefreshInterval = RefreshInterval.FiveMinutes;
            s.Display.MiniCollapsed = false;
        });

        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var staleAcct = new Account(Guid.NewGuid(), ProviderKind.Claude, "Stale Work", new Credential("tok-1"));
        var freshAcct = new Account(Guid.NewGuid(), ProviderKind.Codex, "Fresh Personal", new Credential("tok-2"));
        var reauthAcct = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Router Key", new Credential("sk-or-1"));
        var failedAcct = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Cursor Error", new Credential("tok-3"));
        store.Add(staleAcct);
        store.Add(freshAcct);
        store.Add(reauthAcct);
        store.Add(failedAcct);

        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [staleAcct.Id] = new()
            {
                Snapshot = new UsageSnapshot("Max", [new Metric("Session", 30), new Metric("Weekly", 40)]),
                FetchedAt = now.AddMinutes(-15)
            },
            [freshAcct.Id] = new()
            {
                Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 20), new Metric("Weekly", 25)]),
                FetchedAt = now.AddMinutes(-1)
            },
            [reauthAcct.Id] = new()
            {
                Snapshot = null,
                Error = "Your API key was rejected.",
                NeedsReauth = true
            },
            [failedAcct.Id] = new()
            {
                Snapshot = null,
                Error = "Could not reach the provider.",
                NeedsReauth = false
            }
        };

        var rows = AmbientProjection.BuildRows(store, statuses, now);
        Check(rows.Count == 4, "Ambient projection must include stale, fresh, reauth, and failed accounts");

        // 1. Expanded Mini Widget renders health/staleness cues without ellipses.
        var mini = new MiniWidgetView();
        mini.Render(rows, store.State.Display);
        Render(mini, 620, 64, null);
        Check(!Descendants(mini).OfType<System.Windows.Shapes.Ellipse>().Any(), "Expanded Mini Widget must never draw alert dots");
        var miniTexts = Descendants(mini).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(miniTexts.Contains("Out of date"), "Expanded Mini Widget must show Out of date cue for stale account");
        Check(miniTexts.Contains("API key required"), "Expanded Mini Widget must show API key required cue for API key reauth account");
        Check(miniTexts.Contains("Refresh failed"), "Expanded Mini Widget must show Refresh failed cue for failed account");
        Check(!miniTexts.Contains("No usage yet"), "Expanded Mini Widget must not fall back to No usage yet when accounts have errors");

        // 2. Collapsed Mini Widget keeps icon-only chrome and exposes health cues in AutomationProperties.Name and ToolTip.
        var collapsedDisplay = new DisplayPreferences { Language = AppLanguage.En, MiniCollapsed = true };
        mini.Render(rows, collapsedDisplay, MiniDockEdges.Top);
        mini.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(mini, mini.DesiredSize.Width, mini.DesiredSize.Height, null);
        var pillBtn = (C.Button)mini.Content;
        var pillName = AutomationProperties.GetName(pillBtn);
        Check(!Descendants(pillBtn).OfType<C.TextBlock>().Any() && !Descendants(pillBtn).OfType<System.Windows.Shapes.Ellipse>().Any(),
            "Collapsed Mini Widget with health issues must remain icon-only without ellipses");
        Check(pillName.Contains("Sign in required") && pillName.Contains("Out of date") && Equals(pillBtn.ToolTip, pillName),
            $"Collapsed Mini Widget must expose health and staleness cues in a11y name and tooltip, got: {pillName}");

        // 3. Hover flyout shows per-row Out of date badge and inline recovery buttons wired to callbacks.
        var flyout = new MiniFlyoutView();
        Account? reauthClicked = null;
        IReadOnlySet<Guid>? retryClicked = null;
        flyout.SignInAgainRequested += acc => reauthClicked = acc;
        flyout.RefreshAccountsRequested += ids => retryClicked = ids;
        flyout.Render(store, rows, now.AddMinutes(-1), "Refreshes every 5 minutes");
        Render(flyout, 420, 420, null);
        var flyoutTexts = Descendants(flyout).OfType<C.TextBlock>().Select(t => t.Text).ToArray();
        Check(flyoutTexts.Contains("Week · 1 out of date"), "Flyout header must show stale count summary");
        Check(flyoutTexts.Count(t => t == "Out of date") == 1, "Flyout must show Out of date badge only on stale row");
        Check(flyoutTexts.Contains("Your API key was rejected.") && flyoutTexts.Contains("Could not reach the provider."),
            "Flyout must show plain-language error messages inline");

        Click(Descendants(flyout).OfType<C.Button>().Single(b => Equals(b.Content, "Update API Key")));
        Check(reauthClicked?.Id == reauthAcct.Id, "Clicking Update API Key in flyout must invoke SignInAgainRequested");
        Click(Descendants(flyout).OfType<C.Button>().Single(b => Equals(b.Content, "Retry")));
        Check(retryClicked is not null && retryClicked.SetEquals([failedAcct.Id]), "Clicking Retry in flyout must invoke RefreshAccountsRequested");

        // 4. Unified multi-reauth row in flyout offers Open Accounts.
        var claude2 = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude Second", new Credential("tok-c2"));
        store.Add(claude2);
        store.Edit(s => s.Display.UnifyAccounts = true);
        statuses[staleAcct.Id].Error = "expired";
        statuses[staleAcct.Id].NeedsReauth = true;
        statuses[claude2.Id] = new() { Error = "expired", NeedsReauth = true };
        var unifiedRows = AmbientProjection.BuildRows(store, statuses, now);
        var manageClicked = false;
        flyout.ManageRequested += () => manageClicked = true;
        flyout.Render(store, unifiedRows, now, "Refreshes every 5 minutes");
        Render(flyout, 420, 420, null);
        Click(Descendants(flyout).OfType<C.Button>().Single(b => Equals(b.Content, "Open Accounts")));
        Check(manageClicked, "Unified multi-reauth row in flyout must invoke ManageRequested via Open Accounts");
    }

    private static void CheckMiniWidgetKeyboardErrorsAndSizing(string directory, string? renderPath)
    {
        var store = new AccountStore(Path.Combine(directory, "mini-keyboard-errors-sizing"));
        store.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.MiniWidget = true;
            s.Display.MiniCollapsed = false;
            s.Display.TextSize = 100;
            s.Display.HideAccountNames = false;
        });

        var healthyAcc = new Account(Guid.NewGuid(), ProviderKind.Codex, "Primary", new Credential("tok-ok"));
        var errorAcc = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("tok-err"));
        var reauthOAuthAcc = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Personal", new Credential("tok-reauth"));
        var reauthKeyAcc = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "TeamKey", new Credential("sk-expired"));
        var pausedErrorAcc = new Account(Guid.NewGuid(), ProviderKind.Copilot, "PausedErr", new Credential("tok-paused"));
        var unloadedAcc = new Account(Guid.NewGuid(), ProviderKind.Grok, "Loading", new Credential("tok-loading"));

        store.Add(healthyAcc);
        store.Add(errorAcc);
        store.Add(reauthOAuthAcc);
        store.Add(reauthKeyAcc);
        store.Add(pausedErrorAcc);
        store.Add(unloadedAcc);
        store.SetEnabled(pausedErrorAcc.Id, false);

        var now = DateTimeOffset.UtcNow;
        var week = now.AddDays(-3);
        store.Edit(s => s.History[healthyAcc.Id] =
        [
            new(week.AddHours(8), 10),
            new(week.AddDays(1).AddHours(8), 25),
            new(now.AddHours(-1), 50)
        ]);

        // 1. Backwards-compatible MiniRow constructor and empty/unloaded fallback.
        var compatRow = new MiniRow(healthyAcc, "Cx", new Metric("Session", 20), null, null);
        Check(compatRow.Error is null && !compatRow.NeedsReauth && !compatRow.HasError,
            "MiniRow Optional Error Parameters Must Remain Backwards-Compatible");

        var unloadedOnlyRows = MiniRow.Build(store, new Dictionary<Guid, AccountStatus>
        {
            [unloadedAcc.Id] = new() { Snapshot = null, Error = null, NeedsReauth = false },
            [pausedErrorAcc.Id] = new() { Error = "Paused account error", NeedsReauth = false }
        });
        Check(unloadedOnlyRows.Count == 0,
            "MiniRow.Build Must Exclude Unloaded Accounts Without Errors And Paused Errored Accounts");
        var emptyPill = new MiniWidgetView();
        emptyPill.Render(unloadedOnlyRows, store.State.Display);
        Render(emptyPill, 200, 50, null);
        Check(Descendants(emptyPill).OfType<C.TextBlock>().Any(t => t.Text == "No usage yet"),
            "MiniWidgetView Must Keep Showing No Usage Yet When No Accounts Loaded Or Errored");

        // 2. MiniRow.Build emits errored and re-auth enabled accounts when Snapshot is null.
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [healthyAcc.Id] = new()
            {
                Snapshot = new("Pro", [new("Session", 25, ResetsAt: now.AddHours(2)), new("Weekly", 50, ResetsAt: now.AddDays(3))]),
                FetchedAt = now
            },
            [errorAcc.Id] = new() { Error = "Could not reach provider.", NeedsReauth = false },
            [reauthOAuthAcc.Id] = new() { Error = "Your sign-in has expired.", NeedsReauth = true },
            [reauthKeyAcc.Id] = new() { Error = "Your API key was rejected.", NeedsReauth = true },
            [pausedErrorAcc.Id] = new() { Error = "Should remain hidden.", NeedsReauth = false },
            [unloadedAcc.Id] = new() { Snapshot = null, Error = null, NeedsReauth = false }
        };
        var rows = MiniRow.Build(store, statuses);
        Check(rows.Count == 4, "MiniRow.Build Must Include Healthy, Errored, And Re-Auth Enabled Accounts");
        var errRow = rows.Single(r => r.Account.Id == errorAcc.Id);
        var reauthRow = rows.Single(r => r.Account.Id == reauthOAuthAcc.Id);
        var keyRow = rows.Single(r => r.Account.Id == reauthKeyAcc.Id);
        Check(errRow.HasError && !errRow.NeedsReauth && errRow.Alert == "Danger",
            "Transient Error MiniRow Must Set HasError And Danger Alert");
        Check(reauthRow.HasError && reauthRow.NeedsReauth && reauthRow.Alert == "Warning",
            "Re-Auth OAuth MiniRow Must Set HasError, NeedsReauth, And Warning Alert");
        Check(keyRow.HasError && keyRow.NeedsReauth && keyRow.Alert == "Warning",
            "Re-Auth API-Key MiniRow Must Set HasError, NeedsReauth, And Warning Alert");

        // 3. Compact error and sign-in rendering in MiniWidgetView + accessibility + High Contrast.
        var pillView = new MiniWidgetView();
        pillView.Render(rows, store.State.Display);
        pillView.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(pillView, pillView.DesiredSize.Width, pillView.DesiredSize.Height, Variant(renderPath, "mini-error-reauth"));
        Check(pillView.Focusable && pillView.IsTabStop && ReferenceEquals(pillView.FocusVisualStyle, pillView.TryFindResource("FocusRing")),
            "Expanded MiniWidgetView Must Be Keyboard Focusable With FocusRing");

        var errText = Descendants(pillView).OfType<C.TextBlock>().Single(t => t.Text == "Refresh failed");
        var signInText = Descendants(pillView).OfType<C.TextBlock>().Single(t => t.Text == "Sign in required");
        var apiKeyText = Descendants(pillView).OfType<C.TextBlock>().Single(t => t.Text == "API key required");
        Check(ReferenceEquals(errText.Foreground, pillView.TryFindResource("Danger")),
            "MiniWidgetView Fetch Error Status Must Use Danger Resource");
        Check(ReferenceEquals(signInText.Foreground, pillView.TryFindResource("Warning"))
            && ReferenceEquals(apiKeyText.Foreground, pillView.TryFindResource("Warning")),
            "MiniWidgetView Re-Auth Status Must Use Warning Resource");

        var cellNames = Descendants(pillView).OfType<C.Grid>()
            .Select(AutomationProperties.GetName)
            .Where(n => !string.IsNullOrEmpty(n))
            .ToArray();
        Check(cellNames.Any(n => n == "Claude: Refresh failed. Critical"),
            "MiniWidgetView Error Cell Must Expose Accessible Error Status");
        Check(cellNames.Any(n => n == "Cursor: Sign in required. Warning"),
            "MiniWidgetView Re-Auth Cell Must Expose Accessible Sign-In Status");

        // 4. MiniFlyoutView inline Retry / Sign In Again buttons, HideAccountNames, and pt-BR localization.
        var flyoutView = new MiniFlyoutView();
        IReadOnlySet<Guid>? flyoutRetryIds = null;
        Account? flyoutReauthAccount = null;
        flyoutView.RefreshAccountsRequested += ids => flyoutRetryIds = ids;
        flyoutView.SignInAgainRequested += account => flyoutReauthAccount = account;
        flyoutView.Render(store, rows, now, "Fixture");
        flyoutView.Measure(new System.Windows.Size(402, double.PositiveInfinity));
        Render(flyoutView, 402, flyoutView.DesiredSize.Height, Variant(renderPath, "mini-flyout-error-reauth"));

        var retryBtn = Descendants(flyoutView).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Retry Work");
        var reauthBtn = Descendants(flyoutView).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Sign In Again: Personal");
        Check(retryBtn.Focusable && retryBtn.IsTabStop && retryBtn.FocusVisualStyle is not null,
            "Flyout Inline Retry Button Must Be Focusable With Focus Ring");
        Check(reauthBtn.Focusable && reauthBtn.IsTabStop && reauthBtn.FocusVisualStyle is not null,
            "Flyout Inline Sign In Again Button Must Be Focusable With Focus Ring");
        Click(retryBtn);
        Click(reauthBtn);
        Check(flyoutRetryIds is not null && flyoutRetryIds.SetEquals([errorAcc.Id]) && flyoutReauthAccount?.Id == reauthOAuthAcc.Id,
            "Flyout Inline Recovery Buttons Must Fire RefreshAccountsRequested And SignInAgainRequested");

        store.Edit(s => s.Display.HideAccountNames = true);
        flyoutView.Render(store, rows, now, "Fixture");
        Render(flyoutView, 402, 320, null);
        Check(Descendants(flyoutView).OfType<C.Button>().Any(b => AutomationProperties.GetName(b) == "Retry Account 1"),
            "Flyout Retry Button Accessible Name Must Anonymize Account Names When HideAccountNames Is Enabled");
        Check(!Descendants(flyoutView).OfType<C.Button>().Any(b => AutomationProperties.GetName(b).Contains("Work") || AutomationProperties.GetName(b).Contains(errorAcc.Id.ToString(), StringComparison.OrdinalIgnoreCase)),
            "Flyout Recovery Buttons Must Never Expose Hidden Names Or Account GUIDs");

        store.Edit(s => { s.Display.HideAccountNames = false; s.Display.Language = AppLanguage.PtBr; });
        flyoutView.Render(store, rows, now, "Fixture");
        Render(flyoutView, 402, 320, null);
        Check(Descendants(flyoutView).OfType<C.Button>().Any(b => Equals(b.Content, "Tentar novamente"))
            && Descendants(flyoutView).OfType<C.Button>().Any(b => Equals(b.Content, "Entrar novamente")),
            "Flyout Recovery Buttons Must Localize In pt-BR");
        store.Edit(s => s.Display.Language = AppLanguage.En);

        // 5. BuildContentSignature stability and change detection across error states.
        var sig1 = MiniWidgetForm.BuildContentSignature(rows, store.State.Display, MiniDockEdges.None, 96);
        var sig2 = MiniWidgetForm.BuildContentSignature(MiniRow.Build(store, statuses), store.State.Display, MiniDockEdges.None, 96);
        Check(sig1 == sig2, "BuildContentSignature Must Be Stable For Unchanged Error Rows");

        var changedStatuses = new Dictionary<Guid, AccountStatus>(statuses)
        {
            [errorAcc.Id] = new() { Error = "Timed out.", NeedsReauth = false }
        };
        var sig3 = MiniWidgetForm.BuildContentSignature(MiniRow.Build(store, changedStatuses), store.State.Display, MiniDockEdges.None, 96);
        Check(sig1 != sig3, "BuildContentSignature Must Change When An Account Error Message Changes");

        var flippedReauthStatuses = new Dictionary<Guid, AccountStatus>(statuses)
        {
            [errorAcc.Id] = new() { Error = "Could not reach provider.", NeedsReauth = true }
        };
        var sig4 = MiniWidgetForm.BuildContentSignature(MiniRow.Build(store, flippedReauthStatuses), store.State.Display, MiniDockEdges.None, 96);
        Check(sig1 != sig4, "BuildContentSignature Must Change When NeedsReauth Changes");

        // 6. MiniWidgetForm keyboard focus, WS_EX_NOACTIVATE removal, leave guard, Escape/Deactivate, retry wiring, and multi-monitor sizing.
        using var widget = new MiniWidgetForm(store);
        const int wsExNoActivate = 0x08000000;
        const int wsExToolWindow = 0x00000080;
        Check((widget.WidgetCreateParamsExStyle & wsExNoActivate) == 0 && (widget.WidgetCreateParamsExStyle & wsExToolWindow) != 0,
            "MiniWidgetForm Must Remove WS_EX_NOACTIVATE While Keeping WS_EX_TOOLWINDOW");
        Check((widget.FlyoutCreateParamsExStyle & wsExNoActivate) == 0 && (widget.FlyoutCreateParamsExStyle & wsExToolWindow) != 0,
            "FlyoutForm Must Remove WS_EX_NOACTIVATE While Keeping WS_EX_TOOLWINDOW");
        Check((widget.AlertCreateParamsExStyle & wsExNoActivate) != 0,
            "AlertForm Must Remain Non-Activating With WS_EX_NOACTIVATE");

        IReadOnlySet<Guid>? widgetRetryIds = null;
        Account? widgetReauthAccount = null;
        widget.RefreshAccountsRequested += ids => widgetRetryIds = ids;
        widget.SignInAgainRequested += account => widgetReauthAccount = account;
        widget.Render(statuses, "Fixture");

        var widgetView = (MiniWidgetView)widget.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
        var fitAfterFirst = widget.FitCount;
        widget.Render(statuses, "Fixture");
        Check(widget.FitCount == fitAfterFirst,
            "Repeated MiniWidgetForm.Render With Unchanged Error Rows Must Skip Fit");

        // Context menu "Show usage details" opens flyout with keyboard focus and stops the leave timer.
        var showDetailsItem = widgetView.ContextMenu.Items.OfType<C.MenuItem>()
            .Single(item => Equals(item.Header, "Show usage details"));
        showDetailsItem.RaiseEvent(new RoutedEventArgs(C.MenuItem.ClickEvent));
        Check(widget.IsFlyoutVisible && widget.IsFlyoutKeyboardFocused && !widget.IsLeaveTimerEnabled,
            "Show Usage Details Menu Item Must Open Flyout With Keyboard Focus And Stop Leave Timer");

        // Leave timer tick must not hide a keyboard-focused flyout and must keep the leave timer stopped.
        widget.SimulateLeaveTick();
        Check(widget.IsFlyoutVisible && !widget.IsLeaveTimerEnabled,
            "Leave Timer Must Not Close Flyout And Must Stay Stopped While Flyout Holds Keyboard Focus");

        // Opening flyout on hover starts the leave timer; upgrading an already-visible hover flyout to keyboard focus stops it.
        widget.ShowFlyout(focus: false);
        Check(widget.IsFlyoutVisible && !widget.IsFlyoutKeyboardFocused && widget.IsLeaveTimerEnabled,
            $"Hover ShowFlyout Must Start Leave Timer (visible={widget.IsFlyoutVisible}, focused={widget.IsFlyoutKeyboardFocused}, leave={widget.IsLeaveTimerEnabled})");
        widget.ShowFlyout(focus: true);
        Check(widget.IsFlyoutVisible && widget.IsFlyoutKeyboardFocused && !widget.IsLeaveTimerEnabled,
            "ShowFlyout With Focus While Hover Flyout Is Already Visible Must Stop Leave Timer");

        // Forward Retry clicks from FlyoutForm to MiniWidgetForm (hiding flyout).
        var formRetryBtn = Descendants(widget.FlyoutView).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Retry Work");
        Click(formRetryBtn);
        Check(widgetRetryIds is not null && widgetRetryIds.SetEquals([errorAcc.Id]) && !widget.IsFlyoutVisible,
            "Clicking Flyout Retry Button Must Forward To MiniWidgetForm.RefreshAccountsRequested And Hide Flyout");

        // Hiding the mini widget must stop hover/leave timers and hide an open flyout.
        widget.Show();
        widget.ShowFlyout(focus: false);
        Check(widget.Visible && widget.IsFlyoutVisible && !widget.IsFlyoutKeyboardFocused && widget.IsLeaveTimerEnabled,
            $"Hover Flyout Must Be Visible With Leave Timer Active Before Widget Hide (widgetVisible={widget.Visible}, flyoutVisible={widget.IsFlyoutVisible}, focused={widget.IsFlyoutKeyboardFocused}, leave={widget.IsLeaveTimerEnabled})");
        widget.Hide();
        Check(!widget.Visible && !widget.IsFlyoutVisible && !widget.IsLeaveTimerEnabled && !widget.IsHoverTimerEnabled,
            "Hiding MiniWidgetForm Must Hide Flyout And Stop Hover And Leave Timers");
        widget.Show();

        // Re-open flyout to verify Escape closes it.
        widget.ShowFlyout(focus: true);
        using (var inputSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Flyout Keyboard Fixture")))
        {
            widget.FlyoutView.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Check(!widget.IsFlyoutVisible && !widget.IsFlyoutKeyboardFocused,
                "Pressing Escape In Flyout Must Close It And Clear Keyboard Focus");

            // Enter and Space on expanded MiniWidgetView open flyout with keyboard focus.
            widgetView.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Enter)
            { RoutedEvent = UIElement.KeyDownEvent });
            Check(widget.IsFlyoutVisible && widget.IsFlyoutKeyboardFocused,
                "Pressing Enter On Expanded MiniWidgetView Must Open Flyout With Keyboard Focus");

            widget.SimulateFlyoutDeactivate();
            Check(!widget.IsFlyoutVisible && !widget.IsFlyoutKeyboardFocused,
                "Deactivating A Keyboard-Focused Flyout Must Close It");

            widgetView.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                System.Windows.Input.Keyboard.PrimaryDevice, inputSource, 0, System.Windows.Input.Key.Space)
            { RoutedEvent = UIElement.KeyDownEvent });
            Check(widget.IsFlyoutVisible && widget.IsFlyoutKeyboardFocused,
                "Pressing Space On Expanded MiniWidgetView Must Open Flyout With Keyboard Focus");

            // Sign In Again button in flyout hides flyout and fires SignInAgainRequested.
            var formReauthBtn = Descendants(widget.FlyoutView).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == "Sign In Again: Personal");
            Click(formReauthBtn);
            Check(widgetReauthAccount?.Id == reauthOAuthAcc.Id && !widget.IsFlyoutVisible,
                "Clicking Flyout Sign In Again Button Must Hide Flyout And Fire SignInAgainRequested");
        }

        // Multi-monitor WorkingArea sizing on ShowFlyout, Render, and ContentChanged (chart expansion).
        var secondaryWorkArea = new System.Drawing.Rectangle(1920, 0, 320, 220);
        widget.WorkingAreaOverride = () => secondaryWorkArea;
        widget.ShowFlyout(focus: true);
        var initialBounds = widget.FlyoutBounds;
        Check(initialBounds.Width <= secondaryWorkArea.Width - 16 && initialBounds.Height <= secondaryWorkArea.Height - 16,
            "Flyout Must Size Within The Widget Monitor WorkingArea Instead Of Cursor Monitor");
        Check(initialBounds.Left >= secondaryWorkArea.Left && initialBounds.Right <= secondaryWorkArea.Right
            && initialBounds.Top >= secondaryWorkArea.Top && initialBounds.Bottom <= secondaryWorkArea.Bottom,
            "Flyout Must Position Inside The Widget Monitor WorkingArea");

        var chartRowBtn = Descendants(widget.FlyoutView).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == "Weekly Chart Primary");
        Click(chartRowBtn);
        var expandedBounds = widget.FlyoutBounds;
        Check(expandedBounds.Width <= secondaryWorkArea.Width - 16 && expandedBounds.Height <= secondaryWorkArea.Height - 16,
            "Expanding A Flyout Weekly Chart Must Recalculate Bounds Against The Widget Monitor WorkingArea");
        Check(expandedBounds.Left >= secondaryWorkArea.Left && expandedBounds.Right <= secondaryWorkArea.Right
            && expandedBounds.Top >= secondaryWorkArea.Top && expandedBounds.Bottom <= secondaryWorkArea.Bottom,
            "Expanded Flyout Chart Must Remain Clamped Inside The Widget Monitor WorkingArea");

        widget.Render(statuses, "Updated status");
        var rerenderedBounds = widget.FlyoutBounds;
        Check(rerenderedBounds.Width <= secondaryWorkArea.Width - 16 && rerenderedBounds.Height <= secondaryWorkArea.Height - 16,
            "Re-Rendering A Visible Flyout Must Keep Bounds Within The Widget Monitor WorkingArea");
        widget.WorkingAreaOverride = null;
    }

    private static void CheckSecretFieldCopyableCodesAndSettingsGuards(string directory, string? renderPath)
    {
        static void WaitUntil(System.Windows.Threading.Dispatcher dispatcher, Func<bool> condition, string message)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                System.Windows.Forms.Application.DoEvents();
                dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                if (condition()) return;
                Thread.Sleep(10);
            }
            Check(condition(), message);
        }

        var checkDir = Path.Combine(directory, "secret-copy-guards");
        var checkStore = new AccountStore(checkDir);
        var openRouter = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "Work", new Credential("sk-or-v1-initial"));
        checkStore.Add(openRouter);

        // 1. AddAccountForm & ReauthenticateForm SecretField reveal/hide sync, busy disable, and live-region announcements (En & PtBr).
        foreach (var language in new[] { AppLanguage.En, AppLanguage.PtBr })
        {
            checkStore.Edit(s => { s.Display.Language = language; s.Display.Theme = ColorTheme.Dark; });
            var display = checkStore.State.Display;
            var showLabel = AppStrings.Get("AddAccount.ShowApiKeyA11y", display);
            var hideLabel = AppStrings.Get("AddAccount.HideApiKeyA11y", display);
            var apiKeyLabel = AppStrings.Get("AddAccount.ApiKey", display);

            using (var api = new Api())
            using (var addDialog = new AddAccountForm(checkStore, api))
            {
                var surface = (FrameworkElement)addDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                Render(surface, 430, 540, null);
                var providerCombo = Descendants(surface).OfType<C.ComboBox>().Single();
                providerCombo.SelectedIndex = Array.IndexOf(Enum.GetValues<ProviderKind>(), ProviderKind.OpenRouter);
                Render(surface, 430, 540, null);

                var initialBoxes = Descendants(surface).OfType<C.TextBox>().ToArray();
                Check(initialBoxes.Length == 1 && AutomationProperties.GetName(initialBoxes[0]) == AppStrings.Get("AddAccount.AccountNameA11y", display),
                    $"AddAccountForm ({language}) Must Mount Reveal TextBox Lazily When Masked");

                var passwordBox = Descendants(surface).OfType<C.PasswordBox>().Single();
                var toggleButton = Descendants(surface).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == showLabel);
                var statusText = Descendants(surface).OfType<C.TextBlock>().Single(t => t.Text == AppStrings.Get("AddAccount.StatusApiKey", display));
                Check(AutomationProperties.GetLiveSetting(statusText) == AutomationLiveSetting.Polite,
                    $"AddAccountForm ({language}) Neutral Status Must Use Polite LiveSetting");

                passwordBox.Password = "sk-or-v1-masked";
                Click(toggleButton);
                Render(surface, 430, 540, null);

                Check(AutomationProperties.GetName(toggleButton) == hideLabel,
                    $"AddAccountForm ({language}) Reveal Toggle Must Update Name To Hide Label");
                var revealBox = Descendants(surface).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == apiKeyLabel);
                Check(revealBox.Text == "sk-or-v1-masked" && passwordBox.Visibility == Visibility.Collapsed,
                    $"AddAccountForm ({language}) Reveal TextBox Must Sync Value From PasswordBox");

                revealBox.Text = "sk-or-v1-edited";
                Click(toggleButton);
                Render(surface, 430, 540, null);

                Check(AutomationProperties.GetName(toggleButton) == showLabel && passwordBox.Visibility == Visibility.Visible,
                    $"AddAccountForm ({language}) Hide Toggle Must Restore Masked PasswordBox");
                Check(passwordBox.Password == "sk-or-v1-edited",
                    $"AddAccountForm ({language}) PasswordBox Must Sync Edits Made While Revealed");
                Check(!Descendants(surface).OfType<C.TextBox>().Any(t => AutomationProperties.GetName(t) == apiKeyLabel),
                    $"AddAccountForm ({language}) Hiding Secret Must Unmount Reveal TextBox");

                passwordBox.Password = "   ";
                addDialog.SubmitAsync().GetAwaiter().GetResult();
                Check(statusText.Text == AppStrings.Get("AddAccount.InvalidApiKey", display)
                    && AutomationProperties.GetLiveSetting(statusText) == AutomationLiveSetting.Assertive,
                    $"AddAccountForm ({language}) Validation Error Must Announce With Assertive LiveSetting");
            }

            var validateGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var reauthDialog = new ReauthenticateForm(
                checkStore,
                openRouter,
                (_, _, _) => throw new InvalidOperationException("Unexpected OAuth call"),
                (_, ct) => validateGate.Task.WaitAsync(ct)))
            {
                var surface = (FrameworkElement)reauthDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                Render(surface, 420, 420, null);
                Check(!Descendants(surface).OfType<C.TextBox>().Any(),
                    $"ReauthenticateForm ({language}) Must Have No TextBox Mounted By Default");

                var statusText = Descendants(surface).OfType<C.TextBlock>().Single(t =>
                    t.Text == AppStrings.Format("Reauth.StatusApiKey", display, openRouter.Kind.Name()));
                Check(AutomationProperties.GetLiveSetting(statusText) == AutomationLiveSetting.Polite,
                    $"ReauthenticateForm ({language}) Initial Status Must Configure Polite LiveSetting");

                var passwordBox = Descendants(surface).OfType<C.PasswordBox>().Single();
                var toggleButton = Descendants(surface).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == showLabel);
                passwordBox.Password = "sk-or-v1-before";
                Click(toggleButton);
                Render(surface, 420, 420, language == AppLanguage.En ? Variant(renderPath, "reauth-apikey-revealed") : null);

                var revealBox = Descendants(surface).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == apiKeyLabel);
                Check(revealBox.Text == "sk-or-v1-before" && AutomationProperties.GetName(toggleButton) == hideLabel,
                    $"ReauthenticateForm ({language}) Toggle Must Reveal Synced API Key");
                revealBox.Text = "sk-or-v1-revealed-submit";

                var inFlight = reauthDialog.SubmitAsync();
                Check(!revealBox.IsEnabled && !toggleButton.IsEnabled && !passwordBox.IsEnabled,
                    $"ReauthenticateForm ({language}) Must Disable Secret Input And Toggle While In Flight");
                validateGate.SetResult();
                WaitUntil(surface.Dispatcher, () => inFlight.IsCompleted,
                    $"ReauthenticateForm ({language}) Submit Must Complete After Validation Gate Resolves");
                inFlight.GetAwaiter().GetResult();
                Check(reauthDialog.Result is { Kind: ProviderKind.OpenRouter, Credential.AccessToken: "sk-or-v1-revealed-submit" },
                    $"ReauthenticateForm ({language}) Must Submit Value Edited While Revealed");
            }

            using (var reauthErrorDialog = new ReauthenticateForm(
                checkStore,
                openRouter,
                (_, _, _) => throw new InvalidOperationException("Unexpected OAuth call")))
            {
                var surface = (FrameworkElement)reauthErrorDialog.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single().Child;
                Render(surface, 420, 420, null);
                var statusText = Descendants(surface).OfType<C.TextBlock>().Single(t =>
                    t.Text == AppStrings.Format("Reauth.StatusApiKey", display, openRouter.Kind.Name()));
                reauthErrorDialog.SubmitAsync().GetAwaiter().GetResult();
                Check(statusText.Text == AppStrings.Get("AddAccount.InvalidApiKey", display)
                    && AutomationProperties.GetLiveSetting(statusText) == AutomationLiveSetting.Assertive,
                    $"ReauthenticateForm ({language}) Validation Error Must Announce With Assertive LiveSetting");
            }
        }

        // 2. Selectable read-only pairing codes, Copy Code feedback, clipboard errors, and live regions (En & PtBr).
        var originalClipboardWriter = WindowsIntegration.ClipboardTextWriter;
        try
        {
            var fixedExpires = new DateTimeOffset(2026, 12, 26, 14, 35, 0, TimeSpan.Zero);
            foreach (var language in new[] { AppLanguage.En, AppLanguage.PtBr })
            {
                checkStore.Edit(s =>
                {
                    s.Display.Language = language;
                    s.Display.Theme = ColorTheme.Dark;
                    s.Companion.Enabled = true;
                    s.Companion.BluetoothEnabled = true;
                });
                var display = checkStore.State.Display;
                var copiedValues = new List<string>();
                var errors = new List<(string Message, string Title)>();
                WindowsIntegration.ClipboardTextWriter = text => copiedValues.Add(text);

                var shell = new ShellView(checkStore, false)
                {
                    FindServeHttpsUrlAsync = (_, _) => Task.FromResult<string?>("https://host.tail.ts.net:8444"),
                    BluetoothPairRequested = () => ("839-412", fixedExpires),
                    CompanionPairRequested = () => ("482-915", fixedExpires),
                    ErrorRequested = (message, title) => errors.Add((message, title)),
                };
                shell.Navigate("Settings", SettingsTab.Companion);
                Render(shell, 440, 820, null);
                WaitUntil(shell.Dispatcher,
                    () => Descendants(shell).OfType<C.TextBlock>().Any(t => t.Text == "https://host.tail.ts.net:8444"),
                    $"Companion Settings ({language}) Must Resolve Discovered Serve URL");

                var bleCodeBox = Descendants(shell).OfType<C.TextBox>()
                    .Single(t => AutomationProperties.GetName(t) == AppStrings.Get("Settings.Companion.BluetoothCodeA11y", display));
                var pairCodeBox = Descendants(shell).OfType<C.TextBox>()
                    .Single(t => AutomationProperties.GetName(t) == AppStrings.Get("Settings.Companion.PairingCodeA11y", display));
                Check(bleCodeBox.Visibility == Visibility.Collapsed && pairCodeBox.Visibility == Visibility.Collapsed,
                    $"Pairing Code TextBoxes ({language}) Must Start Collapsed Before Generation");

                Click(Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.Companion.GenerateBluetoothCode", display)));
                Click(Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.Companion.GenerateCode", display)));
                Render(shell, 440, 820, language == AppLanguage.En ? Variant(renderPath, "settings-companion-codes") : null);

                Check(bleCodeBox.Visibility == Visibility.Visible && bleCodeBox.IsReadOnly && bleCodeBox.Text == "839-412",
                    $"Bluetooth Pairing Code ({language}) Must Render In Visible Read-Only Selectable TextBox");
                Check(pairCodeBox.Visibility == Visibility.Visible && pairCodeBox.IsReadOnly && pairCodeBox.Text == "482-915",
                    $"HTTPS Pairing Code ({language}) Must Render In Visible Read-Only Selectable TextBox");

                var bleLiveStatus = Descendants(shell).OfType<C.TextBlock>().Single(t => t.Text.Contains("839-412"));
                var pairLiveStatus = Descendants(shell).OfType<C.TextBlock>().Single(t => t.Text.Contains("482-915"));
                Check(AutomationProperties.GetLiveSetting(bleLiveStatus) == AutomationLiveSetting.Polite
                    && AutomationProperties.GetLiveSetting(pairLiveStatus) == AutomationLiveSetting.Polite,
                    $"Pairing Code Status Blocks ({language}) Must Use Polite LiveSetting");

                var copyLabel = AppStrings.Get("LoginPrompt.CopyCode", display);
                var copiedLabel = AppStrings.Get("Common.Copied", display);
                var copyButtons = Descendants(shell).OfType<C.Button>()
                    .Where(b => b.Visibility == Visibility.Visible && AutomationProperties.GetName(b) == copyLabel)
                    .ToArray();
                Check(copyButtons.Length == 2, $"Both Pairing Sections ({language}) Must Render Visible Copy Code Buttons");

                Click(copyButtons[0]);
                Click(copyButtons[1]);
                Check(copiedValues.SequenceEqual(["839-412", "482-915"]),
                    $"Copy Code Buttons ({language}) Must Copy Exact Bluetooth And HTTPS Pairing Codes");
                Check(Equals(copyButtons[0].Content, copiedLabel) && AutomationProperties.GetName(copyButtons[0]) == copiedLabel
                    && Equals(copyButtons[1].Content, copiedLabel) && AutomationProperties.GetName(copyButtons[1]) == copiedLabel,
                    $"Copy Code Buttons ({language}) Must Show Localized Copied Feedback");

                // Clipboard failure routes via ErrorRequested and assertive live region.
                WindowsIntegration.ClipboardTextWriter = _ => throw new System.Runtime.InteropServices.COMException("Clipboard locked");
                errors.Clear();
                Click(copyButtons[0]);
                var expectedClipboardError = AppStrings.Get("Error.Clipboard", display);
                Check(errors.Count == 1 && errors[0].Title == "OpenUsage" && errors[0].Message == expectedClipboardError,
                    $"Pairing Copy Failure ({language}) Must Route Clipboard Error Through ErrorRequested");
                var clipboardErrorBlock = Descendants(shell).OfType<C.TextBlock>()
                    .Single(t => t.Visibility == Visibility.Visible && t.Text == expectedClipboardError);
                Check(AutomationProperties.GetLiveSetting(clipboardErrorBlock) == AutomationLiveSetting.Assertive,
                    $"Pairing Copy Failure ({language}) Must Announce Clipboard Error With Assertive LiveSetting");
            }
        }
        finally
        {
            WindowsIntegration.ClipboardTextWriter = originalClipboardWriter;
        }

        // 3. ResetNotifications routes persistence errors through HandleSettingsError and ErrorRequested.
        checkStore.Edit(s => { s.Display.Language = AppLanguage.En; s.ResetNotifications = false; });
        var resetErrors = new List<(string Message, string Title)>();
        var resetShell = new ShellView(checkStore, false)
        {
            ErrorRequested = (message, title) => resetErrors.Add((message, title)),
        };
        resetShell.Navigate("Settings", SettingsTab.General);
        Render(resetShell, 440, 600, null);
        var resetToggle = Descendants(resetShell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == AppStrings.Get("Settings.ResetNotifications", checkStore.State.Display));
        Check(resetToggle.IsChecked == false && !checkStore.State.ResetNotifications,
            "Reset Notifications Must Start Disabled Before Error Routing Check");
        using (new FileStream(Path.Combine(checkDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            resetToggle.IsChecked = true;
        }
        Render(resetShell, 440, 600, null);
        var afterResetToggle = Descendants(resetShell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == AppStrings.Get("Settings.ResetNotifications", checkStore.State.Display));
        Check(afterResetToggle.IsChecked == false && !checkStore.State.ResetNotifications,
            "Failed Reset Notifications Toggle Must Reset CheckBox And Preserve Persisted State");
        Check(resetErrors.Count == 1
            && resetErrors[0].Title == "OpenUsage"
            && resetErrors[0].Message == AppStrings.Get("Error.Storage", checkStore.State.Display),
            "Failed Reset Notifications Toggle Must Route Friendly Storage Error Through ErrorRequested");

        // 4. Unloading Settings before BluetoothAvailabilityRequested resolves must not mutate UI or invoke ContentChanged.
        var btTcs = new TaskCompletionSource<BluetoothAvailability>(TaskCreationOptions.RunContinuationsAsynchronously);
        var btShell = new ShellView(checkStore, false)
        {
            BluetoothAvailabilityRequested = () => btTcs.Task,
        };
        btShell.Navigate("Settings", SettingsTab.Companion);
        Render(btShell, 440, 600, null);
        var btToggle = Descendants(btShell).OfType<C.CheckBox>()
            .Single(c => AutomationProperties.GetName(c) == AppStrings.Get("Settings.Companion.Bluetooth", checkStore.State.Display));
        var btHint = Descendants(btShell).OfType<C.TextBlock>()
            .First(t => t.Visibility == Visibility.Collapsed && t.Text == AppStrings.Get("Settings.Companion.Bluetooth.Hint", checkStore.State.Display));

        btShell.Navigate("Overview");
        var contentChangedAfterUnload = 0;
        btShell.ContentChanged += () => contentChangedAfterUnload++;
        btTcs.SetResult(new BluetoothAvailability(false, "Bluetooth unavailable"));
        Thread.Sleep(50);
        btShell.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background);
        Check(contentChangedAfterUnload == 0 && btToggle.IsEnabled && btHint.Visibility == Visibility.Collapsed,
            "Unloading Settings Before BluetoothAvailabilityRequested Resolves Must Not Mutate Controls Or Fire ContentChanged");

        CheckGlobalShortcutUi(directory, renderPath);
    }

    private sealed class TestPresentationSource : PresentationSource
    {
        protected override CompositionTarget GetCompositionTargetCore() => null!;
        public override Visual RootVisual { get; set; } = null!;
        public override bool IsDisposed => false;
    }

    private static void PressShortcutKey(UIElement target, System.Windows.Input.Key key)
    {
        var source = PresentationSource.FromVisual(target) ?? new TestPresentationSource { RootVisual = target };
        var args = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key)
        {
            RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent
        };
        target.RaiseEvent(args);
    }

    private static void CheckGlobalShortcutUi(string directory, string? renderPath)
    {
        // 1. Standalone ShellView interactive recorder: default keycaps, modifier-only, bare key rejection, Escape cancel,
        //    custom recording, inline conflict notice, Disable, Reset, and leaving Settings while recording.
        var shortcutDir = Path.Combine(directory, "global-shortcut-ui");
        var shortcutStore = new AccountStore(shortcutDir);
        shortcutStore.Edit(s => s.Display.Language = AppLanguage.En);
        var recordingEvents = new List<bool>();
        var currentModifiers = System.Windows.Input.ModifierKeys.None;
        var shell = new ShellView(shortcutStore, false)
        {
            KeyboardModifiersReader = () => currentModifiers
        };
        shell.ShortcutRecordingChanged += recording => recordingEvents.Add(recording);
        shell.Navigate("Settings", SettingsTab.General);
        Render(shell, 440, 760, Variant(renderPath, "settings-global-shortcut"));

        var display = shortcutStore.State.Display;
        var recordButton = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == AppStrings.Format("Settings.GlobalShortcut.CurrentA11y", display, "Ctrl Alt U"));
        var disableButton = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.GlobalShortcut.DisableA11y", display));
        var resetButton = Descendants(shell).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.GlobalShortcut.ResetA11y", display));
        Check(disableButton.IsEnabled && !resetButton.IsEnabled,
            "Default Global Shortcut Must Enable Disable Button And Disable Reset Button");
        Check(Descendants(recordButton).OfType<C.TextBlock>().Select(t => t.Text).SequenceEqual(["Ctrl", "Alt", "U"]),
            "Default Global Shortcut Recorder Must Render Ctrl Alt U Keycaps");

        // Click to record -> modifier-only ignored -> bare key rejected with inline notice -> Escape cancels.
        Click(recordButton);
        Check(recordingEvents.SequenceEqual([true]), "Clicking Recorder Button Must Emit ShortcutRecordingChanged(true)");
        Check(AutomationProperties.GetName(recordButton) == AppStrings.Get("Settings.GlobalShortcut.RecordingA11y", display),
            "Active Recorder Must Expose Recording Accessible Name");

        currentModifiers = System.Windows.Input.ModifierKeys.Control;
        PressShortcutKey(recordButton, System.Windows.Input.Key.LeftCtrl);
        Check(recordingEvents.SequenceEqual([true]) && shortcutStore.State.Display.IsDefaultGlobalShortcut,
            "Modifier-Only Key Press Must Stay In Recording Mode Without Mutating Shortcut");

        currentModifiers = System.Windows.Input.ModifierKeys.None;
        PressShortcutKey(recordButton, System.Windows.Input.Key.K);
        Check(recordingEvents.SequenceEqual([true]) && shortcutStore.State.Display.IsDefaultGlobalShortcut,
            "Bare Key Press Must Be Rejected While Recording");
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == AppStrings.Get("Settings.GlobalShortcut.Invalid", display)),
            "Bare Key Press Must Display Inline Validation Notice");

        PressShortcutKey(recordButton, System.Windows.Input.Key.Tab);
        Check(recordingEvents.SequenceEqual([true]) && shortcutStore.State.Display.IsDefaultGlobalShortcut,
            "Bare Tab Must Be Rejected While Recording");

        PressShortcutKey(recordButton, System.Windows.Input.Key.Escape);
        Check(recordingEvents.SequenceEqual([true, false]), "Bare Escape Must Cancel Recording And Emit ShortcutRecordingChanged(false)");
        Check(shortcutStore.State.Display.IsDefaultGlobalShortcut, "Cancelling Recording Must Preserve Previous Shortcut");
        Check(!Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == AppStrings.Get("Settings.GlobalShortcut.Invalid", display)),
            "Cancelling Recording Must Clear Inline Validation Notice");

        // Record Ctrl+Shift+K.
        Click(recordButton);
        currentModifiers = System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift;
        PressShortcutKey(recordButton, System.Windows.Input.Key.K);
        Check(shortcutStore.State.Display.GlobalShortcutEnabled
            && shortcutStore.State.Display.GlobalShortcutModifiers == (GlobalShortcut.ModControl | GlobalShortcut.ModShift)
            && shortcutStore.State.Display.GlobalShortcutKey == (uint)Keys.K,
            "Recording Ctrl+Shift+K Must Persist Custom Shortcut");
        shell.UpdateLayout();
        Check(Descendants(recordButton).OfType<C.TextBlock>().Select(t => t.Text).SequenceEqual(["Ctrl", "Shift", "K"]),
            "Recorder Button Must Render Updated Ctrl Shift K Keycaps");
        Check(resetButton.IsEnabled && disableButton.IsEnabled, "Custom Shortcut Must Enable Both Disable And Reset Buttons");

        // Conflict notice appears when MainForm reports conflict, and clears when disabled.
        shell.SetGlobalShortcutConflict(true);
        var expectedConflict = AppStrings.Format("Settings.GlobalShortcut.Conflict", shortcutStore.State.Display, "Ctrl+Shift+K");
        Check(Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == expectedConflict),
            "Shortcut Conflict State Must Render Inline Warning With Current Combination");

        Click(disableButton);
        Check(!shortcutStore.State.Display.GlobalShortcutEnabled && !disableButton.IsEnabled && resetButton.IsEnabled,
            "Clicking Disable Must Disable Global Shortcut And Update Button States");
        Check(!Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == expectedConflict),
            "Disabling Global Shortcut Must Hide Inline Conflict Warning");

        Click(resetButton);
        Check(shortcutStore.State.Display.IsDefaultGlobalShortcut && !resetButton.IsEnabled && disableButton.IsEnabled,
            "Clicking Reset Must Restore Default Ctrl+Alt+U Shortcut");

        // Leaving Settings while recording must cancel recording and restore the hotkey.
        recordingEvents.Clear();
        Click(recordButton);
        Check(recordingEvents.SequenceEqual([true]), "Starting Second Recording Must Emit True");
        shell.Navigate("Overview");
        Check(recordingEvents.SequenceEqual([true, false]), "Navigating Away From Settings Must Cancel Recording And Emit False");

        // 2. MainForm Win32 hotkey integration: initial registration, conflict status, recording pause/restore,
        //    live re-registration on change, and disable mode without conflict status.
        var originalRegister = WindowsIntegration.RegisterHotKeyHandler;
        var originalUnregister = WindowsIntegration.UnregisterHotKeyHandler;
        try
        {
            var registeredCalls = new List<(int Id, uint Modifiers, uint Key)>();
            var unregisteredCalls = new List<int>();
            var shouldSucceed = true;
            WindowsIntegration.RegisterHotKeyHandler = (_, id, modifiers, key) =>
            {
                registeredCalls.Add((id, modifiers, key));
                return shouldSucceed;
            };
            WindowsIntegration.UnregisterHotKeyHandler = (_, id) =>
            {
                unregisteredCalls.Add(id);
                return true;
            };

            var formStore = new AccountStore(Path.Combine(directory, "global-shortcut-form"));
            formStore.Edit(s => s.Display.Language = AppLanguage.En);
            using var api = new Api();
            using var form = new MainForm(formStore, api);
            form.Show();
            form.Shell.KeyboardModifiersReader = () => currentModifiers;
            Check(form.IsGlobalShortcutRegistered && !form.IsGlobalShortcutConflict,
                "MainForm Must Register Default Global Shortcut On Handle Creation");
            Check(registeredCalls.Count == 1
                && registeredCalls[0] == (1, GlobalShortcut.DefaultModifiers | GlobalShortcut.ModNoRepeat, GlobalShortcut.DefaultKey),
                "Initial Registration Must Use Hotkey ID 1 With MOD_NOREPEAT And Ctrl+Alt+U");
            Check(form.CurrentStatusText != AppStrings.Get("Status.ShortcutInUse", formStore.State.Display),
                "Successful Registration Must Not Show ShortcutInUse Status");

            // Open Settings -> start recording -> pauses hotkey without conflict -> Escape restores it.
            form.Shell.Navigate("Settings", SettingsTab.General);
            Render(form.Shell, 440, 760, null);
            var formRecord = Descendants(form.Shell).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Format("Settings.GlobalShortcut.CurrentA11y", formStore.State.Display, "Ctrl Alt U"));
            var formDisable = Descendants(form.Shell).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.GlobalShortcut.DisableA11y", formStore.State.Display));
            var formReset = Descendants(form.Shell).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Settings.GlobalShortcut.ResetA11y", formStore.State.Display));

            Click(formRecord);
            Check(!form.IsGlobalShortcutRegistered && !form.IsGlobalShortcutConflict && unregisteredCalls.Count == 1,
                "Recording Must Pause Active Hotkey Without Triggering Conflict Status");
            currentModifiers = System.Windows.Input.ModifierKeys.None;
            PressShortcutKey(formRecord, System.Windows.Input.Key.Escape);
            Check(form.IsGlobalShortcutRegistered && registeredCalls.Count == 2
                && registeredCalls[^1] == (1, GlobalShortcut.DefaultModifiers | GlobalShortcut.ModNoRepeat, GlobalShortcut.DefaultKey),
                "Cancelling Recording Must Restore Previous Hotkey Registration");

            // Record Ctrl+Shift+K with conflict -> sets ShortcutInUse status and inline Settings warning.
            shouldSucceed = false;
            Click(formRecord);
            currentModifiers = System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift;
            PressShortcutKey(formRecord, System.Windows.Input.Key.K);
            Check(!form.IsGlobalShortcutRegistered && form.IsGlobalShortcutConflict,
                "Failed RegisterHotKey Must Flag Global Shortcut Conflict");
            Check(registeredCalls[^1] == (1, GlobalShortcut.ModControl | GlobalShortcut.ModShift | GlobalShortcut.ModNoRepeat, (uint)Keys.K),
                "Live Re-Registration Must Attempt New Shortcut With MOD_NOREPEAT");
            Check(form.CurrentStatusText == AppStrings.Get("Status.ShortcutInUse", formStore.State.Display),
                "Conflict Must Show Status.ShortcutInUse In Footer");
            var formConflictText = AppStrings.Format("Settings.GlobalShortcut.Conflict", formStore.State.Display, "Ctrl+Shift+K");
            Check(Descendants(form.Shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == formConflictText),
                "MainForm Conflict Must Propagate Inline Warning To Settings");

            // Disabling clears conflict status and does not attempt registration.
            var registerCountBeforeDisable = registeredCalls.Count;
            Click(formDisable);
            Check(!formStore.State.Display.GlobalShortcutEnabled
                && !form.IsGlobalShortcutRegistered
                && !form.IsGlobalShortcutConflict
                && registeredCalls.Count == registerCountBeforeDisable,
                "Disabling Global Shortcut Must Not Attempt Registration Or Show Conflict");
            Check(form.CurrentStatusText != AppStrings.Get("Status.ShortcutInUse", formStore.State.Display),
                "Disabled Global Shortcut Must Show Normal Refresh Status Instead Of ShortcutInUse");

            // Resetting with registration succeeding re-registers default Ctrl+Alt+U.
            shouldSucceed = true;
            Click(formReset);
            Check(form.IsGlobalShortcutRegistered && !form.IsGlobalShortcutConflict
                && registeredCalls[^1] == (1, GlobalShortcut.DefaultModifiers | GlobalShortcut.ModNoRepeat, GlobalShortcut.DefaultKey),
                "Resetting Global Shortcut Must Re-Register Default Ctrl+Alt+U");
        }
        finally
        {
            WindowsIntegration.RegisterHotKeyHandler = originalRegister;
            WindowsIntegration.UnregisterHotKeyHandler = originalUnregister;
        }
    }

    private static void CheckCompanionInPlaceSyncAndUnifiedRevoke(string directory, string? renderPath)
    {
        var fixedExpires = new DateTimeOffset(2026, 12, 30, 14, 35, 0, TimeSpan.Zero);

        static void WaitUntil(System.Windows.Threading.Dispatcher dispatcher, Func<bool> condition, string failureMessage)
        {
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                if (condition()) return;
                Thread.Sleep(10);
            }
            Check(condition(), failureMessage);
        }

        static bool IsEffectivelyVisible(DependencyObject node, DependencyObject root)
        {
            for (var current = node; current is not null; current = VisualTreeHelper.GetParent(current))
            {
                if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
                if (ReferenceEquals(current, root)) break;
            }
            return true;
        }

        // 1. Lazy Serve discovery, in-place toggles preserving Tailscale code/QR/Serve URL/Advanced details/HostId/focus, and no SetSettingsPage or pageCts cancel.
        var syncStore = new AccountStore(Path.Combine(directory, "companion-inplace-sync"));
        syncStore.Add(new Account(Guid.NewGuid(), ProviderKind.Claude, "Work", new Credential("fixture-only")));
        syncStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Dark;
            s.Companion.Enabled = false;
            s.Companion.BluetoothEnabled = false;
            s.Companion.LanEnabled = false;
            s.Companion.HostId = "";
            s.Companion.PairedDevices.Clear();
            s.Companion.PairedDevices.Add(new CompanionDevice("dev-ts-1", "hash-ts-1", DateTimeOffset.UtcNow, "https", "Pixel 9"));
            s.Companion.PairedDevices.Add(new CompanionDevice("dev-bt-1", "hash-bt-1", DateTimeOffset.UtcNow, "bluetooth", "Galaxy S24"));
        });

        var serveStatusCalls = 0;
        CancellationToken? capturedPageToken = null;
        var syncShell = new ShellView(syncStore, false)
        {
            FindServeHttpsUrlAsync = (_, ct) =>
            {
                serveStatusCalls++;
                capturedPageToken = ct;
                return Task.FromResult<string?>("https://workstation-01.tailnet.ts.net:8443");
            },
            CompanionPairRequested = () => ("482916", fixedExpires),
            BluetoothPairRequested = () => ("739104", fixedExpires),
            CompanionRevokeRequested = () => syncStore.Edit(s => s.Companion.PairedDevices.Clear()),
            CompanionRevokeDeviceRequested = id => syncStore.Edit(s => s.Companion.PairedDevices.RemoveAll(d => d.Id == id)),
            ConfirmRequested = (_, _) => true,
        };

        syncShell.Navigate("Settings", SettingsTab.Companion);
        Render(syncShell, 540, 900, null);
        var initialBuildCount = syncShell.SettingsPageBuildCount;
        var initialScroll = Descendants(syncShell).OfType<C.ScrollViewer>().First();
        Check(serveStatusCalls == 0, "Opening Companion Tab With Local Bridge Off Must Not Start Tailscale Serve Check");

        var localBridgeToggle = Descendants(syncShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Remote Sync via Tailscale");
        var bluetoothToggle = Descendants(syncShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Share via Bluetooth");
        var lanToggle = Descendants(syncShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi");
        var advancedToggle = Descendants(syncShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Advanced details");

        // Expand Advanced details while HostId is still pending.
        Click(advancedToggle);
        Render(syncShell, 540, 900, null);
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Expanded", "Advanced Details Must Expand Before Channel Toggles");
        Check(Descendants(syncShell).OfType<C.TextBlock>().Any(t => IsEffectivelyVisible(t, syncShell) && t.Text.Contains(AppStrings.Get("Settings.Companion.Advanced.HostIdPending", syncStore.State.Display), StringComparison.Ordinal)),
            "Expanded Advanced Details Must Show Pending Host ID Before Enabling Pairing");

        // Enable Local Bridge: triggers lazy Serve check, refreshes HostId in place, keeps Advanced expanded, and does not rebuild Settings page.
        localBridgeToggle.IsChecked = true;
        Render(syncShell, 540, 900, null);
        Check(syncShell.SettingsPageBuildCount == initialBuildCount, "Enabling Local Bridge Must Not Invoke SetSettingsPage");
        Check(ReferenceEquals(initialScroll, Descendants(syncShell).OfType<C.ScrollViewer>().First()), "Enabling Local Bridge Must Preserve ScrollViewer Instance");
        Check(serveStatusCalls == 1 && capturedPageToken is { IsCancellationRequested: false }, "Enabling Local Bridge Must Start Lazy Serve Status Check Without Cancelling Page Token");
        WaitUntil(syncShell.Dispatcher,
            () => Descendants(syncShell).OfType<C.TextBlock>().Any(t => IsEffectivelyVisible(t, syncShell) && t.Text == "https://workstation-01.tailnet.ts.net:8443"),
            "Lazy Serve Status Discovery Must Populate Tailscale Remote Address");
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Expanded", "Enabling Local Bridge Must Keep Advanced Details Expanded");
        Check(!string.IsNullOrWhiteSpace(syncStore.State.Companion.HostId)
            && Descendants(syncShell).OfType<C.TextBlock>().Any(t => IsEffectivelyVisible(t, syncShell) && t.Text.Contains(syncStore.State.Companion.HostId!, StringComparison.Ordinal)),
            "Enabling Local Bridge Must Refresh Host ID Line In Place While Advanced Details Is Expanded");

        // Generate Tailscale code + QR, then toggle Bluetooth: Tailscale code, QR, Serve URL, and Advanced details stay intact without restarting Serve check.
        Click(Descendants(syncShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Code"));
        Render(syncShell, 540, 900, null);
        var pairCodeBox = Descendants(syncShell).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == "Android Pairing Code");
        var qrImage = Descendants(syncShell).OfType<C.Image>().Single(i => AutomationProperties.GetName(i) == "Android pairing QR code");
        var qrCard = (C.Border)qrImage.Parent;
        Check(pairCodeBox.Text == "482916" && IsEffectivelyVisible(pairCodeBox, syncShell) && qrCard.Visibility == Visibility.Visible && qrImage.Source is not null,
            "Generate Code Must Show Tailscale Pairing Code And QR Card");

        bluetoothToggle.IsChecked = true;
        Render(syncShell, 540, 900, null);
        Check(syncShell.SettingsPageBuildCount == initialBuildCount, "Toggling Bluetooth Must Not Invoke SetSettingsPage");
        Check(capturedPageToken is { IsCancellationRequested: false }, "Toggling Bluetooth Must Not Cancel Page CancellationToken");
        Check(serveStatusCalls == 1, "Toggling Bluetooth Must Not Restart Tailscale Serve Check");
        Check(pairCodeBox.Text == "482916" && IsEffectivelyVisible(pairCodeBox, syncShell) && qrCard.Visibility == Visibility.Visible && qrImage.Source is not null,
            "Toggling Bluetooth Must Keep Active Tailscale Code And QR Card Visible");
        Check(AutomationProperties.GetItemStatus(advancedToggle) == "Expanded", "Toggling Bluetooth Must Keep Advanced Details Expanded");

        // Generate Bluetooth code, then toggle LAN: both codes and Advanced details remain intact.
        Click(Descendants(syncShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Bluetooth Code"));
        Render(syncShell, 540, 900, Variant(renderPath, "companion-inplace-sync"));
        var bleCodeBox = Descendants(syncShell).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == "Bluetooth Pairing Code");
        Check(bleCodeBox.Text == "739104" && IsEffectivelyVisible(bleCodeBox, syncShell), "Generate Bluetooth Code Must Show Active Bluetooth Code");

        lanToggle.IsChecked = true;
        Render(syncShell, 540, 900, null);
        Check(syncShell.SettingsPageBuildCount == initialBuildCount && capturedPageToken is { IsCancellationRequested: false },
            "Toggling LAN Must Not Invoke SetSettingsPage Or Cancel Page Token");
        Check(serveStatusCalls == 1, "Toggling LAN Must Not Restart Tailscale Serve Check");
        Check(bleCodeBox.Text == "739104" && IsEffectivelyVisible(bleCodeBox, syncShell) && pairCodeBox.Text == "482916" && qrCard.Visibility == Visibility.Visible,
            "Toggling LAN Must Preserve Active Bluetooth Code, Tailscale Code, And QR Card");

        // Disabling Local Bridge clears only Tailscale code/QR while preserving Bluetooth code; re-enabling uses cached Serve URL without restarting check.
        localBridgeToggle.IsChecked = false;
        Render(syncShell, 540, 900, null);
        Check(pairCodeBox.Visibility == Visibility.Collapsed && qrCard.Visibility == Visibility.Collapsed && qrImage.Source is null,
            "Disabling Local Bridge Must Clear Tailscale Pairing Code And QR Card");
        Check(bleCodeBox.Text == "739104" && IsEffectivelyVisible(bleCodeBox, syncShell),
            "Disabling Local Bridge Must Keep Active Bluetooth Code Visible");
        localBridgeToggle.IsChecked = true;
        Render(syncShell, 540, 900, null);
        Check(serveStatusCalls == 1, "Re-Enabling Local Bridge With Cached Serve URL Must Not Restart Serve Check");

        // 2. Bluetooth-only setup with two paired devices: unified bulk Revoke (2) -> Revoke (1), Bluetooth code & Advanced details preserved, last device disables LAN in place.
        var btOnlyStore = new AccountStore(Path.Combine(directory, "companion-bt-only-revoke"));
        btOnlyStore.Edit(s =>
        {
            s.Display.Language = AppLanguage.En;
            s.Display.Theme = ColorTheme.Dark;
            s.Companion.Enabled = false;
            s.Companion.BluetoothEnabled = true;
            s.Companion.LanEnabled = true;
            s.Companion.PairedDevices.Clear();
            s.Companion.PairedDevices.Add(new CompanionDevice("bt-1", "hash-bt-1", DateTimeOffset.UtcNow, "bluetooth", "Pixel 9"));
            s.Companion.PairedDevices.Add(new CompanionDevice("bt-2", "hash-bt-2", DateTimeOffset.UtcNow, "bluetooth", "Galaxy S24"));
        });
        var btOnlyShell = new ShellView(btOnlyStore, false)
        {
            BluetoothPairRequested = () => ("551209", fixedExpires),
            CompanionRevokeRequested = () => btOnlyStore.Edit(s => s.Companion.PairedDevices.Clear()),
            CompanionRevokeDeviceRequested = id => btOnlyStore.Edit(s => s.Companion.PairedDevices.RemoveAll(d => d.Id == id)),
            ConfirmRequested = (_, _) => true,
        };
        btOnlyShell.Navigate("Settings", SettingsTab.Companion);
        Render(btOnlyShell, 540, 900, null);
        var btOnlyBuildCount = btOnlyShell.SettingsPageBuildCount;

        var btOnlyAdvanced = Descendants(btOnlyShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Advanced details");
        Click(btOnlyAdvanced);
        Click(Descendants(btOnlyShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Generate Bluetooth Code"));
        Render(btOnlyShell, 540, 900, null);

        var btOnlyBulkRevoke = Descendants(btOnlyShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke (2)");
        Check(IsEffectivelyVisible(btOnlyBulkRevoke, btOnlyShell) && btOnlyBulkRevoke.IsEnabled,
            "Bluetooth-Only Setup With Two Paired Devices Must Show Enabled Bulk Revoke (2) Button");
        var btOnlyLanToggle = Descendants(btOnlyShell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Share on Same Wi-Fi");
        Check(btOnlyLanToggle.IsEnabled, "Share On Same Wi-Fi Toggle Must Start Enabled When Paired Devices Exist");

        // Revoke first device: updates in place to Revoke (1), keeps Bluetooth code & Advanced details expanded.
        var firstRevokeBtn = Descendants(btOnlyShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke Pixel 9 (bt-1)");
        Click(firstRevokeBtn);
        Render(btOnlyShell, 540, 900, null);
        Check(btOnlyShell.SettingsPageBuildCount == btOnlyBuildCount, "Single-Device Revoke Must Not Invoke SetSettingsPage");
        Check(AutomationProperties.GetName(btOnlyBulkRevoke) == "Revoke (1)" && Equals(btOnlyBulkRevoke.Content, "Revoke (1)") && btOnlyBulkRevoke.IsEnabled,
            "Revoking One Device Must Update Bulk Revoke Count To Revoke (1) In Place");
        var btOnlyCodeBox = Descendants(btOnlyShell).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == "Bluetooth Pairing Code");
        Check(btOnlyCodeBox.Text == "551209" && IsEffectivelyVisible(btOnlyCodeBox, btOnlyShell),
            "Single-Device Revoke Must Keep Active Bluetooth Code Visible");
        Check(AutomationProperties.GetItemStatus(btOnlyAdvanced) == "Expanded",
            "Single-Device Revoke Must Keep Advanced Details Expanded");

        // Revoke last device: disables Share on Same Wi-Fi and switches hint to needs-pairing message in place.
        var secondRevokeBtn = Descendants(btOnlyShell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Revoke Galaxy S24 (bt-2)");
        Click(secondRevokeBtn);
        Render(btOnlyShell, 540, 900, null);
        Check(btOnlyShell.SettingsPageBuildCount == btOnlyBuildCount, "Revoking Last Device Must Not Invoke SetSettingsPage");
        Check(!btOnlyLanToggle.IsEnabled, "Revoking Last Paired Device Must Disable Share On Same Wi-Fi Toggle In Place");
        Check(Descendants(btOnlyShell).OfType<C.TextBlock>().Any(t => IsEffectivelyVisible(t, btOnlyShell)
            && t.Text == AppStrings.Get("Settings.Companion.Lan.NeedsPairingHint", btOnlyStore.State.Display)),
            "Revoking Last Paired Device Must Switch Share On Same Wi-Fi Hint To Needs-Pairing Message In Place");
        Check(!btOnlyBulkRevoke.IsEnabled && AutomationProperties.GetName(btOnlyBulkRevoke) == "Revoke (0)",
            "Revoking Last Paired Device Must Disable Bulk Revoke And Reset Count To Revoke (0)");
    }

    private static void CheckSwitchAndPaceAnimationGating(string directory)
    {
        var originalAnimationReader = PresentationTheme.ClientAreaAnimationReader;
        try
        {
            var animDir = Path.Combine(directory, "animation-gating");
            var animStore = new AccountStore(animDir);
            var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "Personal", new Credential("fixture-only"));
            animStore.Add(codex);
            animStore.Edit(s =>
            {
                s.Display.Theme = ColorTheme.Light;
                s.Display.Usage = UsageDisplay.Used;
                s.Display.Language = AppLanguage.En;
            });
            var baseNow = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
            var currentNow = baseNow;
            var snapshot = new UsageSnapshot("Pro", [
                new("Session", 23, ResetsAt: baseNow.AddHours(3)),
                new("Weekly", 64, ResetsAt: baseNow.AddDays(4))
            ]);
            var statuses = new Dictionary<Guid, AccountStatus>
            {
                [codex.Id] = new() { Snapshot = snapshot, FetchedAt = baseNow }
            };
            animStore.Edit(s => s.History[codex.Id] = [
                new(baseNow.AddDays(-3), 10),
                new(baseNow.AddDays(-2), 28),
                new(baseNow.AddDays(-1), 46),
                new(baseNow.AddHours(-1), 64)
            ]);

            static TranslateTransform SwitchThumb(C.CheckBox toggle)
            {
                toggle.ApplyTemplate();
                var shift = toggle.Template?.FindName("thumbShift", toggle) as TranslateTransform;
                Check(shift is not null, "Switch Template Must Expose thumbShift TranslateTransform");
                return shift!;
            }

            static C.Grid FindWeeklyPacePanel(DashboardView dashboard)
                => Descendants(dashboard).OfType<C.Grid>().Single(g =>
                    g.Children.OfType<C.StackPanel>().Any(sp =>
                        sp.Children.OfType<C.TextBlock>().Any(t => t.Text == "Weekly Pace")));

            // 1. Newly built and minute-tick rebuilt checked switches rest at X=12 immediately without animating.
            PresentationTheme.ClientAreaAnimationReader = () => true;
            var shell = new ShellView(animStore, false);
            shell.Dashboard.LayoutChanged += () => shell.Dashboard.Render(animStore, statuses, currentNow);
            using (var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Switch And Pace Animation Fixture") { Width = 440, Height = 700 })
            {
                RootVisual = shell
            })
            {
                shell.Navigate("Accounts");
                shell.Accounts.Render(animStore, statuses, currentNow);
                Render(shell, 440, 700, null);
                shell.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                Check(shell.IsLoaded && shell.Accounts.IsLoaded, "Hosted ShellView And Accounts View Must Be Loaded");

                var initialSwitch = Descendants(shell.Accounts).OfType<C.CheckBox>()
                    .First(c => AutomationProperties.GetName(c).EndsWith(" On Dashboard"));
                var initialThumb = SwitchThumb(initialSwitch);
                Check(initialSwitch.IsChecked == true && initialThumb.X == 12 && !initialThumb.HasAnimatedProperties,
                    "Newly Built Checked Switch Must Rest At X=12 Immediately Without Animating");

                currentNow = baseNow.AddMinutes(1);
                var accountsRebuilt = shell.Accounts.Render(animStore, statuses, currentNow);
                Check(accountsRebuilt, "Minute Tick Must Rebuild Accounts View");
                Render(shell, 440, 700, null);
                var rebuiltSwitch = Descendants(shell.Accounts).OfType<C.CheckBox>()
                    .First(c => AutomationProperties.GetName(c).EndsWith(" On Dashboard"));
                var rebuiltThumb = SwitchThumb(rebuiltSwitch);
                Check(rebuiltSwitch.IsChecked == true && rebuiltThumb.X == 12 && !rebuiltThumb.HasAnimatedProperties,
                    "Minute-Tick Rebuilt Checked Switch Must Stay At X=12 Without Replaying Motion");

                // 2. Weekly Pace Details animates only on user expansion when ClientAreaAnimation is enabled, never on initial load or minute-tick rebuilds.
                shell.Navigate("Overview");
                shell.Dashboard.Render(animStore, statuses, currentNow);
                Render(shell, 440, 700, null);
                shell.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                Check(shell.Dashboard.IsLoaded, "Hosted Overview Dashboard Must Be Loaded");

                var initialDetails = FindWeeklyPacePanel(shell.Dashboard);
                Check(!initialDetails.HasAnimatedProperties && initialDetails.RenderTransform is not TranslateTransform,
                    "Initial Auto-Expanded Weekly Pace Panel Must Not Animate");

                var header = Descendants(shell.Dashboard).OfType<C.Button>()
                    .Single(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
                Click(header);
                shell.UpdateLayout();
                Check(!Descendants(shell.Dashboard).OfType<C.TextBlock>().Any(t => t.Text == "Weekly Pace"),
                    "Clicking Expanded Overview Row Must Collapse Weekly Pace Panel");

                header = Descendants(shell.Dashboard).OfType<C.Button>()
                    .Single(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
                Click(header);
                shell.UpdateLayout();
                var expandedDetails = FindWeeklyPacePanel(shell.Dashboard);
                Check(expandedDetails.HasAnimatedProperties
                    && expandedDetails.RenderTransform is TranslateTransform expandShift
                    && expandShift.HasAnimatedProperties,
                    "User Expansion Must Animate Weekly Pace Panel When ClientAreaAnimation Is Enabled");

                currentNow = baseNow.AddMinutes(2);
                var overviewRebuilt = shell.Dashboard.Render(animStore, statuses, currentNow);
                Check(overviewRebuilt, "Minute Tick Must Rebuild Overview Dashboard");
                shell.UpdateLayout();
                var rebuiltDetails = FindWeeklyPacePanel(shell.Dashboard);
                Check(!rebuiltDetails.HasAnimatedProperties && rebuiltDetails.RenderTransform is not TranslateTransform,
                    "Minute-Tick Rebuild Must Not Replay Weekly Pace Entrance Animation");

                PresentationTheme.ClientAreaAnimationReader = () => false;
                header = Descendants(shell.Dashboard).OfType<C.Button>()
                    .Single(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
                Click(header);
                shell.UpdateLayout();
                header = Descendants(shell.Dashboard).OfType<C.Button>()
                    .Single(b => AutomationProperties.GetName(b) == "ChatGPT Personal");
                Click(header);
                shell.UpdateLayout();
                var reducedMotionDetails = FindWeeklyPacePanel(shell.Dashboard);
                Check(!reducedMotionDetails.HasAnimatedProperties && reducedMotionDetails.RenderTransform is not TranslateTransform,
                    "User Expansion Must Skip Weekly Pace Animation When Reduced Motion Is Active");
            }

            // 3. Interactive loaded Switch toggles animate when enabled and skip motion when reduced motion is active.
            var switchHost = new C.StackPanel();
            PresentationTheme.Apply(switchHost, animStore.State.Display);
            var interactiveSwitch = new C.CheckBox { IsChecked = false };
            interactiveSwitch.SetResourceReference(FrameworkElement.StyleProperty, "Switch");
            switchHost.Children.Add(interactiveSwitch);
            using (var switchSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("Interactive Switch Fixture") { Width = 120, Height = 60 })
            {
                RootVisual = switchHost
            })
            {
                Render(switchHost, 120, 60, null);
                switchHost.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                Check(interactiveSwitch.IsLoaded, "Hosted Switch Must Be Loaded Before Interactive Toggle Checks");
                var thumb = SwitchThumb(interactiveSwitch);
                Check(thumb.X == 0 && !thumb.HasAnimatedProperties, "Unchecked Switch Must Start At X=0 Without Animating");

                PresentationTheme.ClientAreaAnimationReader = () => true;
                interactiveSwitch.IsChecked = true;
                Check(thumb.HasAnimatedProperties, "Interactive Switch Toggle Must Animate When ClientAreaAnimation Is Enabled");

                PresentationTheme.ClientAreaAnimationReader = () => false;
                interactiveSwitch.IsChecked = false;
                Check(!thumb.HasAnimatedProperties && thumb.X == 0,
                    "Interactive Switch Toggle Off Must Skip Motion And Snap To X=0 When Reduced Motion Is Active");

                interactiveSwitch.IsChecked = true;
                Check(!thumb.HasAnimatedProperties && thumb.X == 12,
                    "Interactive Switch Toggle On Must Skip Motion And Snap To X=12 When Reduced Motion Is Active");
            }
        }
        finally
        {
            PresentationTheme.ClientAreaAnimationReader = originalAnimationReader;
        }
    }

    private static void CheckMiniWidgetThemeAutoSizeAndFlyoutRefresh(string directory)
    {
        var themeStore = new AccountStore(Path.Combine(directory, "mini-theme-sizing-refresh"));
        var claude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Claude", new Credential("tok-c"));
        var codex = new Account(Guid.NewGuid(), ProviderKind.Codex, "Codex", new Credential("tok-x"));
        themeStore.Add(claude);
        themeStore.Add(codex);
        themeStore.Edit(s =>
        {
            s.Display.Theme = ColorTheme.Light;
            s.Display.Language = AppLanguage.PtBr;
            s.Display.Usage = UsageDisplay.Used;
            s.Display.MiniWidget = true;
            s.Display.MiniCollapsed = false;
            s.Display.TextSize = 100;
        });

        var now = DateTimeOffset.UtcNow;
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [claude.Id] = new()
            {
                Snapshot = new("Max", [new("Session", 82, ResetsAt: now.AddHours(2)), new("Weekly", 99.5, ResetsAt: now.AddDays(3))]),
                FetchedAt = now
            },
            [codex.Id] = new()
            {
                Snapshot = new("Plus", [new("Session", 100, ResetsAt: now.AddHours(4)), new("Weekly", 64, ResetsAt: now.AddDays(5))]),
                FetchedAt = now
            }
        };
        var rows = MiniRow.Build(themeStore, statuses, now);

        var lightSurface = System.Windows.Media.Color.FromRgb(0xF2, 0xF2, 0xF5);
        var darkSurface = System.Windows.Media.Color.FromRgb(0x10, 0x11, 0x16);
        var lightHost = System.Drawing.Color.FromArgb(0xF2, 0xF2, 0xF5);
        var darkHost = System.Drawing.Color.FromArgb(0x10, 0x11, 0x16);

        // 1. MiniWidgetView resolves Light and Dark themes and auto-sizes Portuguese Semanal / 100% / 99.5% cells without clipping.
        var miniView = new MiniWidgetView();
        miniView.Render(rows, themeStore.State.Display);
        miniView.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Render(miniView, miniView.DesiredSize.Width, miniView.DesiredSize.Height, null);

        var pillBorder = (C.Border)miniView.Content;
        Check(((SolidColorBrush)pillBorder.Background).Color == lightSurface,
            "MiniWidgetView Must Resolve Light Theme Surface Brush");
        Check(((SolidColorBrush)PresentationTheme.Brush(miniView, "MiniDivider")).Color == System.Windows.Media.Color.FromRgb(0xE2, 0xE4, 0xEC),
            "MiniWidgetView Must Resolve Light Theme MiniDivider Brush");

        var semanalBlocks = Descendants(miniView).OfType<C.TextBlock>().Where(t => t.Text == "Semanal").ToArray();
        Check(semanalBlocks.Length == 2, "Expanded MiniWidgetView Must Render Localized Portuguese Semanal Captions");
        foreach (var caption in semanalBlocks)
        {
            Check(caption.TextTrimming == TextTrimming.None, "MiniWidgetView Window Caption Must Not Use Ellipsis Trimming");
            caption.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            Check(caption.ActualWidth + caption.Margin.Left + caption.Margin.Right + 0.5 >= caption.DesiredSize.Width,
                "Portuguese Semanal Caption Must Measure And Render Without Clipping");
            var windowGrid = (C.Grid)caption.Parent;
            Check(windowGrid.ColumnDefinitions.Count == 3
                && windowGrid.ColumnDefinitions[0].Width.IsAuto
                && windowGrid.ColumnDefinitions[0].SharedSizeGroup == "MiniCaption"
                && windowGrid.ColumnDefinitions[1].MinWidth >= 48
                && windowGrid.ColumnDefinitions[2].Width.IsAuto
                && windowGrid.ColumnDefinitions[2].SharedSizeGroup == "MiniValue",
                "MiniWidgetView Window Row Must Use Shared-Size Auto Columns With Minimum Bar Width");
            var stack = (C.StackPanel)windowGrid.Parent;
            Check(C.Grid.GetIsSharedSizeScope(stack), "MiniWidgetView Cell Stack Must Enable IsSharedSizeScope");
            var cellGrid = (C.Grid)stack.Parent;
            Check(double.IsNaN(cellGrid.Width) && cellGrid.MinWidth == 140,
                "MiniWidgetView Cell Must Use MinWidth 140 Instead Of Fixed Width");
        }

        var hundredBlock = Descendants(miniView).OfType<C.TextBlock>().Single(t => t.Text == "100%");
        hundredBlock.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(hundredBlock.TextTrimming == TextTrimming.None
            && hundredBlock.ActualWidth + hundredBlock.Margin.Left + hundredBlock.Margin.Right + 0.5 >= hundredBlock.DesiredSize.Width,
            "100% Value Label Must Measure And Render Without Clipping");

        var widthAt100 = miniView.DesiredSize.Width;
        themeStore.Edit(s => s.Display.TextSize = 125);
        miniView.Render(rows, themeStore.State.Display);
        miniView.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(miniView.DesiredSize.Width > widthAt100,
            "Auto-Sized MiniWidgetView Must Expand Cleanly When TextSize Increases");

        themeStore.Edit(s => { s.Display.TextSize = 100; s.Display.Theme = ColorTheme.Dark; });
        miniView.Render(rows, themeStore.State.Display);
        Render(miniView, 320, 64, null);
        pillBorder = (C.Border)miniView.Content;
        Check(((SolidColorBrush)pillBorder.Background).Color == darkSurface,
            "MiniWidgetView Must Switch To Dark Theme Surface Brush");

        // 2. MiniWidgetForm, FlyoutForm, ContextMenu, and AlertForm sync Light/Dark themes and host BackColors.
        themeStore.Edit(s => s.Display.Theme = ColorTheme.Light);
        var lightSig = MiniWidgetForm.BuildContentSignature(rows, themeStore.State.Display, MiniDockEdges.None, 96);
        using (var widgetForm = new MiniWidgetForm(themeStore))
        {
            widgetForm.Render(statuses, "Fixture", refreshing: false);
            var host = widgetForm.Controls.OfType<System.Windows.Forms.Integration.ElementHost>().Single();
            var formView = (MiniWidgetView)host.Child;
            var lightMenu = formView.ContextMenu;
            Check(widgetForm.BackColor == lightHost && host.BackColor == lightHost,
                "MiniWidgetForm And ElementHost Must Sync Light Surface BackColor");

            widgetForm.ShowAlert(ProviderKind.Claude, "Claude", "5 horas: restam 18%", UsageAlertSeverity.Warning);
            var lightAlertSurface = (C.Border)widgetForm.AlertView!.Content;
            Check(widgetForm.AlertBackColor == lightHost && ((SolidColorBrush)lightAlertSurface.Background).Color == lightSurface,
                "AlertForm Must Sync Light Theme Surface Brush And Host BackColor");

            widgetForm.ShowFlyout();
            var flyoutSurface = (C.Border)((C.ScrollViewer)widgetForm.FlyoutView.Content).Content;
            Check(widgetForm.FlyoutBackColor == lightHost && ((SolidColorBrush)flyoutSurface.Background).Color == lightSurface,
                "FlyoutForm Must Sync Light Theme Surface Brush And Host BackColor");

            themeStore.Edit(s => s.Display.Theme = ColorTheme.Dark);
            var darkSig = MiniWidgetForm.BuildContentSignature(rows, themeStore.State.Display, MiniDockEdges.None, 96);
            Check(darkSig != lightSig, "BuildContentSignature Must Include Display.Theme");

            widgetForm.Render(statuses, "Fixture", refreshing: true);
            Check(!ReferenceEquals(lightMenu, formView.ContextMenu),
                "MiniWidgetForm Must Rebuild ContextMenu When Theme Changes");
            Check(widgetForm.BackColor == darkHost && host.BackColor == darkHost,
                "MiniWidgetForm And ElementHost Must Sync Dark Surface BackColor");
            Check(widgetForm.FlyoutBackColor == darkHost,
                "Visible FlyoutForm Must Sync Dark Host BackColor On Render");

            var busyRefreshBtn = Descendants(widgetForm.FlyoutView).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Mini.Menu.RefreshNow", themeStore.State.Display));
            Check(!busyRefreshBtn.IsEnabled, "Visible Flyout Refresh Button Must Disable When MiniWidgetForm Renders Refreshing");

            widgetForm.ShowFlyout();
            busyRefreshBtn = Descendants(widgetForm.FlyoutView).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Mini.Menu.RefreshNow", themeStore.State.Display));
            Check(!busyRefreshBtn.IsEnabled, "Opening Flyout While Refreshing Must Preserve Disabled Refresh Button");

            widgetForm.Render(statuses, "Fixture", refreshing: false);
            var idleRefreshBtn = Descendants(widgetForm.FlyoutView).OfType<C.Button>()
                .Single(b => AutomationProperties.GetName(b) == AppStrings.Get("Mini.Menu.RefreshNow", themeStore.State.Display));
            Check(idleRefreshBtn.IsEnabled, "Flyout Refresh Button Must Re-Enable When Refreshing Completes");

            widgetForm.ShowAlert(ProviderKind.Claude, "Claude", "5 horas: restam 18%", UsageAlertSeverity.Critical);
            Check(widgetForm.AlertBackColor == darkHost, "AlertForm Must Sync Dark Host BackColor On Theme Switch");
        }

        // 3. MiniFlyoutView disables refreshBtn with dimmed icon, Footer.Refreshing tooltip, and persists across row expand.
        themeStore.Edit(s => s.Display.Theme = ColorTheme.Light);
        var flyout = new MiniFlyoutView();
        var refreshClicks = 0;
        flyout.RefreshRequested += () => refreshClicks++;
        flyout.Render(themeStore, rows, now, "Atualizado", refreshing: true);
        Render(flyout, 420, 220, null);

        var refreshBtnName = AppStrings.Get("Mini.Menu.RefreshNow", themeStore.State.Display);
        var refreshingLabel = AppStrings.Get("Footer.Refreshing", themeStore.State.Display);
        var flyoutRefreshBtn = Descendants(flyout).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == refreshBtnName);
        Check(!flyoutRefreshBtn.IsEnabled, "MiniFlyoutView Refresh Button Must Be Disabled While Refreshing");
        Check(((UIElement)flyoutRefreshBtn.Content).Opacity < 1, "MiniFlyoutView Refresh Icon Must Dim While Refreshing");
        Check(Equals(flyoutRefreshBtn.ToolTip, refreshingLabel) && C.ToolTipService.GetShowOnDisabled(flyoutRefreshBtn),
            "MiniFlyoutView Refresh Button Must Show Footer.Refreshing Tooltip While Disabled");
        Click(flyoutRefreshBtn);
        Check(refreshClicks == 0, "Disabled MiniFlyoutView Refresh Button Must Not Trigger RefreshRequested");

        var expandBtn = Descendants(flyout).OfType<C.Button>()
            .First(b => AutomationProperties.GetName(b).Contains("Claude", StringComparison.Ordinal));
        Click(expandBtn);
        Render(flyout, 420, 320, null);
        flyoutRefreshBtn = Descendants(flyout).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == refreshBtnName);
        Check(!flyoutRefreshBtn.IsEnabled, "Expanding A Row In MiniFlyoutView Must Preserve Refreshing State");

        flyout.Render(themeStore, rows, now, "Atualizado", refreshing: false);
        Render(flyout, 420, 320, null);
        flyoutRefreshBtn = Descendants(flyout).OfType<C.Button>()
            .Single(b => AutomationProperties.GetName(b) == refreshBtnName);
        Check(flyoutRefreshBtn.IsEnabled && ((UIElement)flyoutRefreshBtn.Content).Opacity == 1,
            "MiniFlyoutView Refresh Button Must Re-Enable With Full Opacity When Idle");
        Check(Equals(flyoutRefreshBtn.ToolTip, refreshBtnName),
            "MiniFlyoutView Refresh Button Must Restore RefreshNow Tooltip When Idle");
        Click(flyoutRefreshBtn);
        Check(refreshClicks == 1, "Enabled MiniFlyoutView Refresh Button Must Trigger RefreshRequested");
    }

    private static void Render(FrameworkElement element, double width, double height, string? path)
    {
        element.Measure(new System.Windows.Size(width, height));
        element.Arrange(new Rect(0, 0, width, height)); element.UpdateLayout();
        element.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        var bitmap = new RenderTargetBitmap((int)(width * 1.5), (int)(height * 1.5), 144, 144, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4]; bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        Check(pixels.Any(b => b != 0), "Rendered Image Must Not Be Blank");
        if (path is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(path); encoder.Save(file);
        }
    }
    private static string? Variant(string? path, string suffix) => path is null ? null : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "-" + suffix + ".png");
    private static void Click(C.Button button) => button.RaiseEvent(new RoutedEventArgs(P.ButtonBase.ClickEvent));
    private static void CheckLowUsageAlertSettingsUi(string directory)
    {
        var alertUiDir = Path.Combine(directory, "low-usage-alert-ui");
        var store = new AccountStore(alertUiDir);
        store.Edit(s => { s.Display.Language = AppLanguage.En; s.Notifications = false; });
        var errors = new List<(string Message, string Title)>();
        var shell = new ShellView(store, launchAtLogin: false)
        {
            ErrorRequested = (message, title) => errors.Add((message, title))
        };
        shell.Navigate("Settings", SettingsTab.General);
        Render(shell, 440, 800, null);

        var masterToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Low Usage Alerts");
        var sessionToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "5h Window Alerts");
        var weeklyToggle = Descendants(shell).OfType<C.CheckBox>().Single(c => AutomationProperties.GetName(c) == "Weekly Window Alerts");
        var threshold50 = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Alert at 50% remaining");
        var customInput = Descendants(shell).OfType<C.TextBox>().Single(t => AutomationProperties.GetName(t) == "Custom alert threshold percentage");
        var addButton = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Add");

        FrameworkElement[] directDependents = [sessionToggle, weeklyToggle, threshold50, customInput, addButton];
        Check(masterToggle.IsEnabled && masterToggle.IsChecked == false, "Low Usage Alerts Master Toggle Must Start Enabled And Off");
        Check(directDependents.All(c => !c.IsEnabled), "Dependent Low Usage Alert Controls Must Start Disabled When Master Toggle Is Off");
        Check(sessionToggle.Parent is C.Grid sessionRow && !sessionRow.IsEnabled && sessionRow.Children[0].Opacity < 1.0
            && weeklyToggle.Parent is C.Grid weeklyRow && !weeklyRow.IsEnabled && weeklyRow.Children[0].Opacity < 1.0,
            "Dependent Low Usage Alert Rows Must Render Dimmed When Master Toggle Is Off");

        masterToggle.IsChecked = true;
        Check(store.State.Notifications, "Enabling Low Usage Alerts Must Persist");
        Check(directDependents.All(c => c.IsEnabled), "Enabling Low Usage Alerts Must Enable Dependent Controls");
        Check(sessionToggle.Parent is C.Grid enabledSessionRow && enabledSessionRow.IsEnabled && enabledSessionRow.Children[0].Opacity == 1.0
            && weeklyToggle.Parent is C.Grid enabledWeeklyRow && enabledWeeklyRow.IsEnabled && enabledWeeklyRow.Children[0].Opacity == 1.0,
            "Enabling Low Usage Alerts Must Unmute Dependent Rows");

        // Window toggles persist.
        sessionToggle.IsChecked = false;
        Check(!store.State.NotificationPreferences.SessionWindow && store.State.NotificationPreferences.WeeklyWindow,
            "Disabling 5h Window Alerts Must Persist");
        weeklyToggle.IsChecked = false;
        Check(!store.State.NotificationPreferences.WeeklyWindow, "Disabling Weekly Window Alerts Must Persist");
        sessionToggle.IsChecked = true;
        weeklyToggle.IsChecked = true;

        // Built-in threshold button toggles persist and update ItemStatus.
        Check(AutomationProperties.GetItemStatus(threshold50) == "Selected", "Built-In 50% Threshold Must Start Selected");
        Click(threshold50);
        Check(!store.State.NotificationPreferences.BuiltInThresholds.Contains(50) && AutomationProperties.GetItemStatus(threshold50) == "",
            "Clicking Built-In 50% Threshold Must Deselect And Persist");
        Click(threshold50);
        Check(store.State.NotificationPreferences.BuiltInThresholds.Contains(50) && AutomationProperties.GetItemStatus(threshold50) == "Selected",
            "Clicking Built-In 50% Threshold Again Must Reselect And Persist");

        // Custom threshold validation: invalid, out-of-range, and duplicate of built-in.
        var invalidMsg = AppStrings.Get("Settings.LowUsageAlerts.CustomInvalid", store.State.Display);
        var duplicateMsg = AppStrings.Get("Settings.LowUsageAlerts.CustomDuplicate", store.State.Display);
        foreach (var bad in new[] { "", "abc", "0", "100" })
        {
            customInput.Text = bad;
            Click(addButton);
            Check(store.State.NotificationPreferences.CustomThresholds.Count == 0
                && Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == invalidMsg),
                $"Invalid Custom Threshold '{bad}' Must Show Validation Notice Without Persisting");
        }
        customInput.Text = "20";
        Click(addButton);
        Check(store.State.NotificationPreferences.CustomThresholds.Count == 0
            && Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == duplicateMsg),
            "Built-In Duplicate Custom Threshold Must Show Duplicate Notice Without Persisting");

        // Adding a valid custom threshold persists and renders removable chip.
        customInput.Text = "25";
        Click(addButton);
        Render(shell, 440, 800, null);
        Check(store.State.NotificationPreferences.CustomThresholds.SequenceEqual([25]) && customInput.Text == "",
            "Valid Custom Threshold Must Persist And Clear Input");
        var remove25 = Descendants(shell).OfType<C.Button>().Single(b => AutomationProperties.GetName(b) == "Remove 25% threshold");
        Check(remove25.IsEnabled, "Custom Threshold Remove Button Must Be Enabled While Master Toggle Is On");

        // Duplicate custom threshold rejected.
        customInput.Text = "25";
        Click(addButton);
        Check(store.State.NotificationPreferences.CustomThresholds.SequenceEqual([25])
            && Descendants(shell).OfType<C.TextBlock>().Any(t => t.Visibility == Visibility.Visible && t.Text == duplicateMsg),
            "Duplicate Custom Threshold Must Be Rejected");

        // Turning master toggle off disables dependent controls including custom remove button.
        masterToggle.IsChecked = false;
        Check(!store.State.Notifications && directDependents.All(c => !c.IsEnabled) && !remove25.IsEnabled,
            "Disabling Low Usage Alerts Must Disable Dependent Controls And Custom Remove Buttons");
        masterToggle.IsChecked = true;
        Check(remove25.IsEnabled, "Re-Enabling Low Usage Alerts Must Re-Enable Custom Remove Buttons");

        // Removing custom threshold persists and removes chip.
        Click(remove25);
        Render(shell, 440, 800, null);
        Check(store.State.NotificationPreferences.CustomThresholds.Count == 0
            && !Descendants(shell).OfType<C.Button>().Any(b => AutomationProperties.GetName(b) == "Remove 25% threshold"),
            "Clicking Remove Must Persist Removal And Remove Custom Threshold Chip");

        // Storage failure on dependent control routes through HandleSettingsError and ErrorRequested.
        errors.Clear();
        using (new FileStream(Path.Combine(alertUiDir, "accounts.dat"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            sessionToggle.IsChecked = false;
        }
        Render(shell, 440, 800, null);
        Check(store.State.NotificationPreferences.SessionWindow,
            "Failed Session Window Toggle Must Preserve Persisted State");
        Check(errors.Count == 1
            && errors[0].Title == "OpenUsage"
            && errors[0].Message == AppStrings.Get("Error.Storage", store.State.Display),
            "Failed Session Window Toggle Must Route Friendly Storage Error Through ErrorRequested");
    }

    private static void CheckThemeContrast(ColorTheme theme)
    {
        var host = new C.Border();
        PresentationTheme.Apply(host, new DisplayPreferences { Theme = theme });
        (string Foreground, string Background)[] pairs =
        [
            ("Foreground", "Background"),
            ("Foreground", "Surface"),
            ("Foreground", "Raised"),
            ("Foreground", "AccentSoft"),
            ("Muted", "Background"),
            ("Muted", "Surface"),
            ("Muted", "Raised"),
            ("Accent", "Background"),
            ("Accent", "Surface"),
            ("Accent", "AccentSoft"),
            ("OnAccent", "Accent"),
            ("Warning", "Surface"),
            ("Danger", "Surface"),
            ("Success", "Surface")
        ];
        foreach (var (foregroundKey, backgroundKey) in pairs)
        {
            var foreground = ((SolidColorBrush)PresentationTheme.Brush(host, foregroundKey)).Color;
            var background = ((SolidColorBrush)PresentationTheme.Brush(host, backgroundKey)).Color;
            var ratio = Contrast(foreground, background);
            Check(ratio >= 4.5, $"{theme} Theme {foregroundKey} On {backgroundKey} Contrast {ratio:0.00}:1 Must Meet 4.5:1");
        }
    }

    private static double Contrast(System.Windows.Media.Color a, System.Windows.Media.Color b)
    {
        static double Linear(byte value) { var channel = value / 255d; return channel <= .04045 ? channel / 12.92 : Math.Pow((channel + .055) / 1.055, 2.4); }
        static double Luminance(System.Windows.Media.Color c) => .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
        var first = Luminance(a); var second = Luminance(b); return (Math.Max(first, second) + .05) / (Math.Min(first, second) + .05);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
