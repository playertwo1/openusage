using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfImage = System.Windows.Controls.Image;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace OpenUsage.Windows;

public sealed partial class ShellView
{
    private FrameworkElement SettingsPage(double initialScrollOffset = 0)
    {
        var display = store.State.Display;
        var culture = AppStrings.CultureFor(display);
        string S(string key) => AppStrings.Get(key, display);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());

        var header = new StackPanel { Margin = new Thickness(20, 14, 20, 10) };
        var heading = Text(S("Settings.Title"), 15, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 10);
        header.Children.Add(heading);
        header.Children.Add(BuildSettingsTabsBar(display));
        root.Children.Add(header);

        var page = new StackPanel { Margin = new Thickness(20, 4, 20, 12) };
        var pageCts = new CancellationTokenSource();
        var pageToken = pageCts.Token;
        var pageUnloaded = false;
        Action? pageSyncDisplayState = null;
        Action? pageSyncUpdateState = null;
        syncSettingsDisplayState = null;
        syncSettingsUpdateState = null;
        Action? unloadPage = null;
        unloadPage = () =>
        {
            if (pageUnloaded) return;
            pageUnloaded = true;
            if (ReferenceEquals(unloadSettingsPage, unloadPage))
                unloadSettingsPage = null;
            if (pageSyncDisplayState is not null && ReferenceEquals(syncSettingsDisplayState, pageSyncDisplayState))
                syncSettingsDisplayState = null;
            if (pageSyncUpdateState is not null && ReferenceEquals(syncSettingsUpdateState, pageSyncUpdateState))
                syncSettingsUpdateState = null;
            pageCts.Cancel();
            pageCts.Dispose();
        };
        unloadSettingsPage = unloadPage;
        page.Unloaded += (_, _) => unloadPage();

        switch (currentSettingsTab)
        {
            case SettingsTab.General:
                BuildGeneralSettingsTab(page, display);
                break;
            case SettingsTab.Display:
                pageSyncDisplayState = BuildDisplaySettingsTab(page, display);
                syncSettingsDisplayState = pageSyncDisplayState;
                break;
            case SettingsTab.Companion:
                BuildCompanionSettingsTab(page, display, culture, pageToken);
                break;
            case SettingsTab.Updates:
                pageSyncUpdateState = AddUpdatesGroup(page, display);
                syncSettingsUpdateState = pageSyncUpdateState;
                break;
        }

        var scroll = new ScrollViewer
        {
            Content = page,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        if (initialScrollOffset > 0) scroll.ScrollToVerticalOffset(initialScrollOffset);
        settingsScroll = scroll;
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        return root;
    }

    private FrameworkElement BuildSettingsTabsBar(DisplayPreferences display)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var tab in Enum.GetValues<SettingsTab>())
        {
            var label = AppStrings.Get($"Settings.Tab.{tab}", display);
            var isSelected = currentSettingsTab == tab;
            var button = Button(label, "SegmentButton", () =>
            {
                if (currentSettingsTab != tab) Navigate("Settings", tab);
            });
            button.DataContext = tab;
            button.Tag = isSelected ? "selected" : null;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetItemStatus(button, isSelected ? "Selected" : "");
            button.FontSize = 11.5;
            button.Padding = new Thickness(10, 4, 10, 4);
            panel.Children.Add(button);
        }
        var frame = new Border
        {
            Child = panel,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2),
            HorizontalAlignment = WpfHorizontalAlignment.Left
        };
        frame.SetResourceReference(Border.BackgroundProperty, "Track");
        return frame;
    }

    private void BuildGeneralSettingsTab(StackPanel page, DisplayPreferences display)
    {
        string S(string key) => AppStrings.Get(key, display);

        var appearance = Group(page, S("Settings.Group.Appearance"));
        Row(appearance, S("Settings.SoftTransparency"), S("Settings.SoftTransparency.Hint"), Toggle(S("Settings.SoftTransparency"), display.SoftTransparency,
            value => EditDisplay(d => d.SoftTransparency = value)));
        Row(appearance, S("Settings.Theme"), S("Settings.Theme.Hint"), ThemeChoice(display));
        Row(appearance, S("Settings.TextSize"), S("Settings.TextSize.Hint"), Choice(S("Settings.TextSize"), new[] { 100, 110, 125 }, display.TextSize,
            value => EditDisplay(d => d.TextSize = value), value => $"{value}%"));

        var general = Group(page, S("Settings.Group.General"));
        Row(general, S("Settings.LaunchAtSignIn"), S("Settings.LaunchAtSignIn.Hint"), Toggle(S("Settings.LaunchAtSignIn"), launchAtLogin, value =>
        {
            try { LaunchAtLoginChanged?.Invoke(value); launchAtLogin = value; }
            catch (Exception error) { HandleSettingsError("LaunchAtLogin", error, "Settings"); }
        }));
        Row(general, S("Settings.Language"), S("Settings.Language.Hint"), Choice(S("Settings.Language"), Enum.GetValues<AppLanguage>(), display.Language,
            value =>
            {
                if (value == store.State.Display.Language) return;
                EditDisplay(d => d.Language = value);
                Navigate("Settings");
            }, value => AppStrings.LanguageOptionLabel(value, display)));
        Row(general, S("Settings.RefreshInterval"), S("Settings.RefreshInterval.Hint"), Choice(S("Settings.RefreshInterval"), DisplayPreferences.RefreshIntervalOptions, display.RefreshInterval,
            value => EditDisplay(d => d.RefreshInterval = value),
            value => AppStrings.RefreshIntervalOptionLabel(value, display)));
        Row(general, S("Settings.LowUsageAlerts"), S("Settings.LowUsageAlerts.Hint"), Toggle(S("Settings.LowUsageAlerts"), store.State.Notifications, value =>
        {
            try { store.Edit(state => state.Notifications = value); }
            catch (Exception error) { HandleSettingsError("Notifications", error, "Settings"); }
        }));
        Row(general, S("Settings.ResetNotifications"), S("Settings.ResetNotifications.Hint"), Toggle(S("Settings.ResetNotifications"), store.State.ResetNotifications, value =>
        {
            try { store.Edit(state => state.ResetNotifications = value); }
            catch (Exception error) { HandleSettingsError("ResetNotifications", error, "Settings"); }
        }));
        Row(general, S("Settings.UnusedQuotaAlerts"), S("Settings.UnusedQuotaAlerts.Hint"), Toggle(S("Settings.UnusedQuotaAlerts"), store.State.UnusedQuotaAlerts, value =>
        {
            try { store.Edit(state => state.UnusedQuotaAlerts = value); }
            catch (Exception error) { HandleSettingsError("UnusedQuotaAlerts", error, "Settings"); }
        }));
        var shortcut = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var key in new[] { "Ctrl", "Alt", "U" })
        {
            var cap = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(shortcut.Children.Count == 0 ? 0 : 4, 0, 0, 0), BorderThickness = new Thickness(0, 0, 0, 1), Child = Text(key, 11, FontWeights.Medium) };
            cap.SetResourceReference(Border.BackgroundProperty, "Track"); cap.SetResourceReference(Border.BorderBrushProperty, "Border"); shortcut.Children.Add(cap);
        }
        AutomationProperties.SetName(shortcut, S("Settings.GlobalShortcut.A11y"));
        Row(general, S("Settings.GlobalShortcut"), S("Settings.GlobalShortcut.Hint"), shortcut);

        var privacy = Text(S("Settings.Privacy"), 11);
        privacy.TextWrapping = TextWrapping.Wrap;
        privacy.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        privacy.Margin = new Thickness(0, 8, 0, 14);
        page.Children.Add(privacy);
        var actions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
        actions.Children.Add(Button(S("Settings.OpenDataFolder"), "QuietButton", () => OpenDataRequested?.Invoke()));
        var exit = Button(S("Settings.ExitApp"), "QuietButton", () => ExitRequested?.Invoke());
        exit.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(exit);
        page.Children.Add(actions);
    }

    private Action BuildDisplaySettingsTab(StackPanel page, DisplayPreferences display)
    {
        var culture = AppStrings.CultureFor(display);
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

        var displayGroup = Group(page, S("Settings.Group.UsageDisplay"));
        Row(displayGroup, S("Settings.ShowUsageAs"), null, Choice(S("Settings.ShowUsageAs"), Enum.GetValues<UsageDisplay>(), display.Usage,
            value => EditDisplay(d => d.Usage = value),
            value => value == UsageDisplay.Used ? S("Settings.Usage.Used") : S("Settings.Usage.Remaining")));
        Row(displayGroup, S("Settings.ResetTimes"), null, Choice(S("Settings.ResetTimes"), Enum.GetValues<ResetDisplay>(), display.Reset,
            value => EditDisplay(d => d.Reset = value),
            value => value == ResetDisplay.Countdown ? S("Settings.Reset.Countdown") : S("Settings.Reset.Exact")));
        Row(displayGroup, S("Settings.FavoritesOnly"), S("Settings.FavoritesOnly.Hint"), Toggle(S("Settings.FavoritesOnly"), display.FavoritesOnly,
            value => EditDisplay(d => d.FavoritesOnly = value)));
        Row(displayGroup, S("Settings.HideAccountNames"), S("Settings.HideAccountNames.Hint"), Toggle(S("Settings.HideAccountNames"), display.HideAccountNames,
            value => EditDisplay(d => d.HideAccountNames = value)));
        Row(displayGroup, S("Settings.UnifyAccounts"), S("Settings.UnifyAccounts.Hint"), Toggle(S("Settings.UnifyAccounts"), display.UnifyAccounts,
            value => EditDisplay(d => d.UnifyAccounts = value)));

        var limits = Group(page, S("Settings.Group.PriorityLimits"));
        WpfComboBox? warningChoice = null, criticalChoice = null;
        var syncingLimits = false;
        warningChoice = (WpfComboBox)Choice(S("Settings.Warning"), DisplayPreferences.WarningOptions, display.WarningLeft, value =>
        {
            if (syncingLimits) return;
            EditDisplay(d => d.SetWarningLeft(value));
            if (criticalChoice is not null)
            {
                syncingLimits = true;
                SelectChoice(criticalChoice, store.State.Display.CriticalLeft);
                syncingLimits = false;
            }
        }, value => F("Settings.PercentLeftOption", value));
        criticalChoice = (WpfComboBox)Choice(S("Settings.Critical"), DisplayPreferences.CriticalOptions, display.CriticalLeft, value =>
        {
            if (syncingLimits) return;
            EditDisplay(d => d.SetCriticalLeft(value));
            if (warningChoice is not null)
            {
                syncingLimits = true;
                SelectChoice(warningChoice, store.State.Display.WarningLeft);
                syncingLimits = false;
            }
        }, value => F("Settings.PercentLeftOption", value));
        Row(limits, S("Settings.Warning"), S("Settings.Warning.Hint"), warningChoice);
        Row(limits, S("Settings.Critical"), S("Settings.Critical.Hint"), criticalChoice);

        var workSchedule = Group(page, S("Settings.Group.WorkSchedule"));
        WpfComboBox? workStartChoice = null, workEndChoice = null;
        var syncingWorkHours = false;
        var workScheduleNotice = Text("", 11);
        workScheduleNotice.TextWrapping = TextWrapping.Wrap;
        workScheduleNotice.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        workScheduleNotice.Margin = new Thickness(14, 0, 14, 10);
        workScheduleNotice.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(workScheduleNotice, AutomationLiveSetting.Polite);
        var excludeWeekendsToggle = Toggle(S("Settings.ExcludeWeekends"), display.ExcludeWeekends,
            value => EditDisplay(d => d.ExcludeWeekends = value));
        workStartChoice = (WpfComboBox)Choice(S("Settings.WorkStartHour"), DisplayPreferences.WorkStartHourOptions, display.WorkStartHour, value =>
        {
            if (syncingWorkHours) return;
            var previousEnd = store.State.Display.WorkEndHour;
            EditDisplay(d => d.SetWorkStartHour(value));
            var updatedEnd = store.State.Display.WorkEndHour;
            if (updatedEnd != previousEnd)
            {
                workScheduleNotice.Text = F("Settings.WorkSchedule.AdjustedEnd", $"{updatedEnd.ToString("00", culture)}:00");
                workScheduleNotice.Visibility = Visibility.Visible;
            }
            else
            {
                workScheduleNotice.Text = "";
                workScheduleNotice.Visibility = Visibility.Collapsed;
            }
            if (workEndChoice is not null)
            {
                syncingWorkHours = true;
                SelectChoice(workEndChoice, updatedEnd);
                syncingWorkHours = false;
            }
        }, value => $"{value.ToString("00", culture)}:00");
        workEndChoice = (WpfComboBox)Choice(S("Settings.WorkEndHour"), DisplayPreferences.WorkEndHourOptions, display.WorkEndHour, value =>
        {
            if (syncingWorkHours) return;
            var previousStart = store.State.Display.WorkStartHour;
            EditDisplay(d => d.SetWorkEndHour(value));
            var updatedStart = store.State.Display.WorkStartHour;
            if (updatedStart != previousStart)
            {
                workScheduleNotice.Text = F("Settings.WorkSchedule.AdjustedStart", $"{updatedStart.ToString("00", culture)}:00");
                workScheduleNotice.Visibility = Visibility.Visible;
            }
            else
            {
                workScheduleNotice.Text = "";
                workScheduleNotice.Visibility = Visibility.Collapsed;
            }
            if (workStartChoice is not null)
            {
                syncingWorkHours = true;
                SelectChoice(workStartChoice, updatedStart);
                syncingWorkHours = false;
            }
        }, value => $"{value.ToString("00", culture)}:00");
        Row(workSchedule, S("Settings.WorkSchedule"), S("Settings.WorkSchedule.Hint"), Toggle(S("Settings.WorkSchedule"), display.WorkScheduleEnabled,
            value => EditDisplay(d => d.WorkScheduleEnabled = value)));
        Grid[] workScheduleDependentRows =
        [
            Row(workSchedule, S("Settings.ExcludeWeekends"), S("Settings.ExcludeWeekends.Hint"), excludeWeekendsToggle),
            Row(workSchedule, S("Settings.WorkStartHour"), S("Settings.WorkStartHour.Hint"), workStartChoice),
            Row(workSchedule, S("Settings.WorkEndHour"), S("Settings.WorkEndHour.Hint"), workEndChoice),
        ];
        workSchedule.Children.Add(workScheduleNotice);
        FrameworkElement[] workScheduleDependentControls = [excludeWeekendsToggle, workStartChoice, workEndChoice];

        void SyncWorkScheduleControls(bool enabled)
        {
            foreach (var row in workScheduleDependentRows)
            {
                row.IsEnabled = enabled;
                if (row.Children.Count > 0 && row.Children[0] is UIElement labels)
                    labels.Opacity = enabled ? 1.0 : 0.55;
            }
            foreach (var control in workScheduleDependentControls)
                control.IsEnabled = enabled;
        }
        SyncWorkScheduleControls(display.WorkScheduleEnabled);
        var miniWidgetGroup = Group(page, S("Settings.Group.MiniWidget"));
        var miniWidgetStyle = Choice(S("Settings.MiniWidgetStyle"), new[] { false, true }, display.MiniCollapsed,
            value => EditDisplay(d => d.MiniCollapsed = value), value => value ? S("Settings.MiniWidgetStyle.Icons") : S("Settings.MiniWidgetStyle.Expanded"));
        var miniWidgetOrientation = Choice(S("Settings.Orientation"), new[] { false, true }, display.MiniVertical,
            value => EditDisplay(d => d.MiniVertical = value), value => value ? S("Settings.Orientation.Vertical") : S("Settings.Orientation.Horizontal"));
        var miniWidgetOnTop = Toggle(S("Settings.AlwaysOnTop"), display.MiniOnTop,
            value => EditDisplay(d => d.MiniOnTop = value));
        var miniWidgetLock = Toggle(S("Settings.LockPosition"), display.MiniLocked,
            value => EditDisplay(d => d.MiniLocked = value));

        Row(miniWidgetGroup, S("Settings.MiniWidget"), S("Settings.MiniWidget.Hint"), Toggle(S("Settings.MiniWidget"), display.MiniWidget,
            value => EditDisplay(d => d.MiniWidget = value)));
        Grid[] miniWidgetDependentRows =
        [
            Row(miniWidgetGroup, S("Settings.MiniWidgetStyle"), S("Settings.MiniWidgetStyle.Hint"), miniWidgetStyle),
            Row(miniWidgetGroup, S("Settings.Orientation"), S("Settings.Orientation.Hint"), miniWidgetOrientation),
            Row(miniWidgetGroup, S("Settings.AlwaysOnTop"), S("Settings.AlwaysOnTop.Hint"), miniWidgetOnTop),
            Row(miniWidgetGroup, S("Settings.LockPosition"), S("Settings.LockPosition.Hint"), miniWidgetLock),
        ];
        FrameworkElement[] miniWidgetDependentControls = [miniWidgetStyle, miniWidgetOrientation, miniWidgetOnTop, miniWidgetLock];

        void SyncMiniWidgetControls(bool enabled)
        {
            foreach (var row in miniWidgetDependentRows)
            {
                row.IsEnabled = enabled;
                if (row.Children.Count > 0 && row.Children[0] is UIElement labels)
                    labels.Opacity = enabled ? 1.0 : 0.55;
            }
            foreach (var control in miniWidgetDependentControls)
                control.IsEnabled = enabled;
        }
        SyncMiniWidgetControls(display.MiniWidget);
        return () =>
        {
            SyncWorkScheduleControls(store.State.Display.WorkScheduleEnabled);
            SyncMiniWidgetControls(store.State.Display.MiniWidget);
        };
    }

    private void BuildCompanionSettingsTab(StackPanel page, DisplayPreferences display, System.Globalization.CultureInfo culture, CancellationToken pageToken)
    {
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

        var companionGroup = Group(page, S("Settings.Group.AndroidCompanion"));
        WpfCheckBox? localBridgeToggle = null;
        var revertingLocalBridge = false;
        localBridgeToggle = Toggle(S("Settings.Companion.LocalBridge"), store.State.Companion.Enabled, value =>
        {
            if (revertingLocalBridge) return;
            try
            {
                if (!value && !store.State.Companion.LanEnabled)
                {
                    var httpsCount = store.State.Companion.PairedDevices.Count(d => string.Equals(d.Channel, "https", StringComparison.OrdinalIgnoreCase));
                    if (httpsCount > 0)
                    {
                        var message = httpsCount == 1
                            ? S("Settings.Companion.DisableLocalBridge.ConfirmSingle")
                            : F("Settings.Companion.DisableLocalBridge.ConfirmPlural", httpsCount);
                        if (!ConfirmRequested(message, S("Settings.Companion.DisableLocalBridge.Title")))
                        {
                            revertingLocalBridge = true;
                            try { localBridgeToggle!.IsChecked = true; }
                            finally { revertingLocalBridge = false; }
                            return;
                        }
                    }
                }
                store.Edit(state =>
                {
                    state.Companion.Enabled = value;
                    if (value) state.Companion.EnsureHostId();
                    if (!value && !state.Companion.LanEnabled) state.Companion.PairedDevices.RemoveAll(d => string.Equals(d.Channel, "https", StringComparison.OrdinalIgnoreCase));
                });
                CompanionChanged?.Invoke();
                Navigate("Settings");
            }
            catch (Exception error) { HandleSettingsError("CompanionToggle", error, "Settings"); }
        });
        Row(companionGroup, S("Settings.Companion.LocalBridge"), S("Settings.Companion.LocalBridge.Hint"), localBridgeToggle);

        var bluetoothHint = Text(S("Settings.Companion.Bluetooth.Hint"), 11);
        bluetoothHint.TextWrapping = TextWrapping.Wrap;
        bluetoothHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var bluetoothToggle = Toggle(S("Settings.Companion.Bluetooth"), store.State.Companion.BluetoothEnabled, value =>
        {
            try
            {
                store.Edit(state =>
                {
                    state.Companion.BluetoothEnabled = value;
                    if (value) state.Companion.EnsureHostId();
                });
                BluetoothCompanionChanged?.Invoke();
                Navigate("Settings");
            }
            catch (Exception error) { HandleSettingsError("BluetoothCompanionToggle", error, "Settings"); }
        });
        Row(companionGroup, S("Settings.Companion.Bluetooth"), S("Settings.Companion.Bluetooth.Hint"), bluetoothToggle);
        bluetoothHint.Visibility = Visibility.Collapsed;
        bluetoothHint.Margin = new Thickness(0, 2, 0, 6);
        companionGroup.Children.Add(bluetoothHint);

        var hasPairedDevices = store.State.Companion.PairedDevices.Count > 0;
        var lanToggle = Toggle(S("Settings.Companion.Lan"), store.State.Companion.LanEnabled, value =>
        {
            try
            {
                store.Edit(state => state.Companion.LanEnabled = value);
                CompanionChanged?.Invoke();
                Navigate("Settings");
            }
            catch (Exception error) { HandleSettingsError("LanCompanionToggle", error, "Settings"); }
        });
        var lanRow = Row(
            companionGroup,
            S("Settings.Companion.Lan"),
            hasPairedDevices ? S("Settings.Companion.Lan.Hint") : S("Settings.Companion.Lan.NeedsPairingHint"),
            lanToggle);
        if (!hasPairedDevices)
        {
            lanToggle.IsEnabled = false;
            lanRow.IsEnabled = false;
            if (lanRow.Children.Count > 0 && lanRow.Children[0] is UIElement labels)
                labels.Opacity = 0.72;
        }

        if (BluetoothAvailabilityRequested is not null)
        {
            _ = BluetoothAvailabilityRequested().ContinueWith(t =>
            {
                if (t.IsFaulted || t.IsCanceled || pageToken.IsCancellationRequested) return;
                var availability = t.Result;
                Dispatcher.BeginInvoke(() =>
                {
                    if (pageToken.IsCancellationRequested) return;
                    if (!availability.IsSupported)
                    {
                        bluetoothToggle.IsEnabled = false;
                        bluetoothHint.Text = availability.Message is null || availability.Message == BluetoothCompanionServer.UnavailableMessage
                            ? S("Settings.Companion.BluetoothUnavailable")
                            : availability.Message;
                        bluetoothHint.Visibility = Visibility.Visible;
                        ContentChanged?.Invoke();
                    }
                });
            }, pageToken, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        if (store.State.Companion.Enabled || store.State.Companion.BluetoothEnabled || (store.State.Companion.LanEnabled && hasPairedDevices))
        {
            foreach (var account in store.State.Accounts)
            {
                var accountId = account.Id;
                var shared = store.State.Companion.SharedAccounts.Contains(accountId);
                WpfCheckBox? shareToggle = null;
                var revertingShare = false;
                shareToggle = Toggle(F("Settings.Companion.ShareAccountA11y", account.Label), shared, value =>
                {
                    if (revertingShare) return;
                    try { store.SetCompanionShared(accountId, value); }
                    catch (Exception error)
                    {
                        AppLog.Error("CompanionShare", error, accountId);
                        revertingShare = true;
                        try { shareToggle!.IsChecked = store.State.Companion.SharedAccounts.Contains(accountId); }
                        finally { revertingShare = false; }
                        ErrorRequested(AppLog.Friendly(error, store.State.Display), "OpenUsage");
                    }
                });
                Row(companionGroup, F("Settings.Companion.ShareProvider", account.Kind.Name()), account.Label, shareToggle);
            }
        }

        if (store.State.Companion.BluetoothEnabled)
        {
            var bleCodeStrip = CreatePairingCodeStrip(
                display,
                pageToken,
                S("Settings.Companion.BluetoothInstruction"),
                S("Settings.Companion.BluetoothCodeA11y"),
                "CompanionCopyBluetoothCode");
            var bleActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            bleActions.Children.Add(Button(S("Settings.Companion.GenerateBluetoothCode"), "QuietButton", () =>
            {
                if (BluetoothPairRequested is null || pageToken.IsCancellationRequested) return;
                var (code, expires) = BluetoothPairRequested();
                bleCodeStrip.Show(code, F("Settings.Companion.BluetoothCodeActive", code, expires.ToLocalTime().ToString("HH:mm", culture)));
                ContentChanged?.Invoke();
            }));
            Row(companionGroup, S("Settings.Companion.PairViaBluetooth"), S("Settings.Companion.PairViaBluetooth.Hint"), bleActions);
            companionGroup.Children.Add(bleCodeStrip.Root);
        }

        if (store.State.Companion.Enabled)
        {
            string? discoveredServeUrl = null;
            var serveHint = Text(S("Settings.Companion.CheckingServe"), 11);
            serveHint.TextWrapping = TextWrapping.Wrap;
            serveHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            serveHint.Margin = new Thickness(0, 2, 0, 8);

            var serveActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            var copyServeLabel = S("Settings.Companion.CopyUrl");
            var copyServeGeneration = 0;
            System.Windows.Controls.Button? copyServeButton = null;
            copyServeButton = Button(copyServeLabel, "QuietButton", () =>
            {
                if (discoveredServeUrl is null) return;
                if (WindowsIntegration.TryCopyToClipboard(discoveredServeUrl, "CompanionCopyUrl", out _))
                {
                    var generation = ++copyServeGeneration;
                    var copiedLabel = S("Common.Copied");
                    copyServeButton!.Content = copiedLabel;
                    AutomationProperties.SetName(copyServeButton, copiedLabel);
                    _ = ResetCopyServeFeedbackAsync(generation);
                }
                else
                {
                    ErrorRequested(S("Error.Clipboard"), "OpenUsage");
                }
            });
            copyServeButton.IsEnabled = false;
            serveActions.Children.Add(copyServeButton);

            async Task ResetCopyServeFeedbackAsync(int generation)
            {
                try { await Task.Delay(1800, pageToken); }
                catch (OperationCanceledException) { return; }
                void Restore()
                {
                    if (pageToken.IsCancellationRequested || copyServeGeneration != generation || copyServeButton is null) return;
                    copyServeButton.Content = copyServeLabel;
                    AutomationProperties.SetName(copyServeButton, copyServeLabel);
                }
                if (Dispatcher.CheckAccess()) Restore();
                else _ = Dispatcher.BeginInvoke(Restore);
            }

            var exposeServeButton = Button(S("Settings.Companion.EnableHttps"), "QuietButton", () => { });
            exposeServeButton.Margin = new Thickness(6, 0, 0, 0);
            exposeServeButton.Visibility = Visibility.Collapsed;
            serveActions.Children.Add(exposeServeButton);

            Row(companionGroup, S("Settings.Companion.TailscaleHttps"), S("Settings.Companion.TailscaleHttps.Hint"), serveActions);
            companionGroup.Children.Add(serveHint);

            var qrImage = new WpfImage
            {
                Width = 152,
                Height = 152,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
            };
            AutomationProperties.SetName(qrImage, S("Settings.Companion.PairingQrA11y"));
            RenderOptions.SetBitmapScalingMode(qrImage, BitmapScalingMode.NearestNeighbor);
            var qrCard = new Border
            {
                Background = WpfBrushes.White,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                Margin = new Thickness(0, 4, 0, 10),
                Visibility = Visibility.Collapsed,
                Child = qrImage,
            };

            void ShowPairingQr(string? url, string code, string? serveError = null)
            {
                if (string.IsNullOrWhiteSpace(url))
                {
                    qrCard.Visibility = Visibility.Collapsed;
                    qrImage.Source = null;
                    if (!string.IsNullOrWhiteSpace(serveError))
                    {
                        serveHint.Text = F("Settings.Companion.ServeRunHint", serveError);
                    }
                    ContentChanged?.Invoke();
                    return;
                }

                var payload = TailscaleBridgeHelper.BuildPairingPayload(url, code);
                qrImage.Source = QrCodeEncoder.Encode(payload).ToBitmapSource(modulePixels: 4, quietModules: 2);
                qrCard.Visibility = Visibility.Visible;
                ContentChanged?.Invoke();
            }

            void UpdateServeUi(string? url, string? error = null)
            {
                discoveredServeUrl = url;
                if (!string.IsNullOrWhiteSpace(url))
                {
                    serveHint.Text = url;
                    copyServeButton.IsEnabled = true;
                    exposeServeButton.Visibility = Visibility.Collapsed;
                }
                else
                {
                    serveHint.Text = string.IsNullOrWhiteSpace(error)
                        ? S("Settings.Companion.NotExposedHint")
                        : error;
                    copyServeButton.IsEnabled = false;
                    exposeServeButton.Visibility = Visibility.Visible;
                }
                ContentChanged?.Invoke();
            }

            void OnUiThread(Action action)
            {
                if (pageToken.IsCancellationRequested) return;
                if (Dispatcher.CheckAccess()) action();
                else _ = Dispatcher.BeginInvoke(() => { if (!pageToken.IsCancellationRequested) action(); });
            }

            var port = store.State.Companion.Port;
            var pairGeneration = 0;
            Task<(bool Ok, string? Url, string? Error)>? inFlightServeTask = null;

            Task<(bool Ok, string? Url, string? Error)> RunEnsureServeAsync()
            {
                if (inFlightServeTask is not null && !inFlightServeTask.IsCompleted)
                    return inFlightServeTask;

                Task<(bool Ok, string? Url, string? Error)> current = null!;
                async Task<(bool Ok, string? Url, string? Error)> ExecuteAsync()
                {
                    exposeServeButton.IsEnabled = false;
                    try
                    {
                        return await EnsureServeHttpsUrlAsync(port, pageToken);
                    }
                    finally
                    {
                        void Restore()
                        {
                            if (ReferenceEquals(inFlightServeTask, current)) inFlightServeTask = null;
                            exposeServeButton.IsEnabled = true;
                        }
                        if (Dispatcher.CheckAccess()) Restore();
                        else _ = Dispatcher.BeginInvoke(Restore);
                    }
                }

                current = ExecuteAsync();
                inFlightServeTask = current;
                return current;
            }

            exposeServeButton.Click += async (_, _) =>
            {
                if (pageToken.IsCancellationRequested) return;
                serveHint.Text = S("Settings.Companion.ConfiguringServe");
                try
                {
                    var result = await RunEnsureServeAsync();
                    OnUiThread(() => UpdateServeUi(result.Url, result.Error));
                }
                catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    AppLog.Error("TailscaleServeEnable", error);
                    var friendly = AppLog.Friendly(error, store.State.Display);
                    OnUiThread(() => UpdateServeUi(null, friendly));
                }
            };

            async Task LoadServeStatusAsync()
            {
                try
                {
                    var url = await FindServeHttpsUrlAsync(port, pageToken);
                    OnUiThread(() =>
                    {
                        if (string.IsNullOrWhiteSpace(discoveredServeUrl) || !string.IsNullOrWhiteSpace(url))
                            UpdateServeUi(url);
                    });
                }
                catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    AppLog.Error("TailscaleServeStatus", error);
                    var friendly = AppLog.Friendly(error, store.State.Display);
                    OnUiThread(() =>
                    {
                        if (string.IsNullOrWhiteSpace(discoveredServeUrl))
                            UpdateServeUi(null, friendly);
                    });
                }
            }
            _ = LoadServeStatusAsync();

            var pairCodeStrip = CreatePairingCodeStrip(
                display,
                pageToken,
                S("Settings.Companion.PairInstruction"),
                S("Settings.Companion.PairingCodeA11y"),
                "CompanionCopyPairingCode");

            async Task PreparePairingQrAsync(int generation, string code, string expiresTime)
            {
                try
                {
                    var result = await RunEnsureServeAsync();
                    OnUiThread(() =>
                    {
                        if (pairGeneration != generation) return;
                        UpdateServeUi(result.Url, result.Error);
                        pairCodeStrip.Show(code, !string.IsNullOrWhiteSpace(result.Url)
                            ? F("Settings.Companion.CodeWithQr", code, expiresTime)
                            : F("Settings.Companion.CodeOnly", code, expiresTime));
                        ShowPairingQr(result.Url, code, result.Error);
                    });
                }
                catch (OperationCanceledException) when (pageToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    AppLog.Error("TailscaleServePair", error);
                    var friendly = AppLog.Friendly(error, store.State.Display);
                    OnUiThread(() =>
                    {
                        if (pairGeneration != generation) return;
                        UpdateServeUi(null, friendly);
                        pairCodeStrip.Show(code, F("Settings.Companion.CodeOnly", code, expiresTime));
                        ShowPairingQr(null, code, friendly);
                    });
                }
            }

            var pairActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            var generate = Button(S("Settings.Companion.GenerateCode"), "QuietButton", () =>
            {
                if (CompanionPairRequested is null || pageToken.IsCancellationRequested) return;
                var generation = ++pairGeneration;
                var (code, expires) = CompanionPairRequested();
                var expiresTime = expires.ToLocalTime().ToString("HH:mm", culture);
                if (!string.IsNullOrWhiteSpace(discoveredServeUrl))
                {
                    pairCodeStrip.Show(code, F("Settings.Companion.CodeWithQr", code, expiresTime));
                    ShowPairingQr(discoveredServeUrl, code);
                    return;
                }

                qrCard.Visibility = Visibility.Collapsed;
                qrImage.Source = null;
                pairCodeStrip.Show(code, F("Settings.Companion.CodePreparingQr", code, expiresTime));
                ContentChanged?.Invoke();
                _ = PreparePairingQrAsync(generation, code, expiresTime);
            });
            pairActions.Children.Add(generate);
            var revoke = Button(F("Settings.Companion.RevokeCount", store.State.Companion.PairedDevices.Count), "QuietButton", () =>
            {
                var count = store.State.Companion.PairedDevices.Count;
                if (count == 0) return;
                var message = count == 1
                    ? S("Settings.Companion.RevokeAll.ConfirmSingle")
                    : F("Settings.Companion.RevokeAll.ConfirmPlural", count);
                if (!ConfirmRequested(message, S("Settings.Companion.RevokeAll.Title"))) return;
                qrCard.Visibility = Visibility.Collapsed;
                qrImage.Source = null;
                CompanionRevokeRequested?.Invoke();
                Navigate("Settings");
            });
            revoke.IsEnabled = store.State.Companion.PairedDevices.Count > 0;
            revoke.Margin = new Thickness(6, 0, 0, 0);
            pairActions.Children.Add(revoke);
            Row(companionGroup, S("Settings.Companion.PairAndroid"), S("Settings.Companion.PairAndroid.Hint"), pairActions);
            companionGroup.Children.Add(pairCodeStrip.Root);
            companionGroup.Children.Add(qrCard);
        }

        if ((store.State.Companion.Enabled || store.State.Companion.BluetoothEnabled || store.State.Companion.LanEnabled) && hasPairedDevices)
        {
            foreach (var device in store.State.Companion.PairedDevices.ToList())
            {
                var label = string.IsNullOrWhiteSpace(device.Label) ? device.Id : $"{device.Label} ({device.Id})";
                var channelLabel = string.Equals(device.Channel, "bluetooth", StringComparison.OrdinalIgnoreCase)
                    ? S("Settings.Companion.Channel.Bluetooth")
                    : S("Settings.Companion.Channel.TailscaleHttps");
                var deviceId = device.Id;
                var revokeDeviceButton = Button(S("Settings.Companion.Revoke"), "QuietButton", () =>
                {
                    if (!ConfirmRequested(F("Settings.Companion.RevokeDevice.Confirm", label), S("Settings.Companion.RevokeDevice.Title"))) return;
                    CompanionRevokeDeviceRequested?.Invoke(deviceId);
                    Navigate("Settings");
                });
                AutomationProperties.SetName(revokeDeviceButton, F("Settings.Companion.RevokeDeviceA11y", label));
                Row(companionGroup, label, F("Settings.Companion.PairedAt", channelLabel, device.PairedAt.ToLocalTime().ToString("dd/MM HH:mm", culture)), revokeDeviceButton);
            }
        }

        AddCompanionAdvancedDetails(page, display);
    }

    private sealed class PairingCodeStrip(Border root, Action<string, string> updateCode)
    {
        public Border Root { get; } = root;
        public void Show(string code, string statusMessage) => updateCode(code, statusMessage);
    }

    private PairingCodeStrip CreatePairingCodeStrip(
        DisplayPreferences display,
        CancellationToken pageToken,
        string instructionText,
        string codeA11yName,
        string copyOperation)
    {
        string S(string key) => AppStrings.Get(key, display);
        string? activeCode = null;
        var copyGeneration = 0;
        var copyLabel = S("LoginPrompt.CopyCode");
        var copiedLabel = S("Common.Copied");

        var codeBox = new System.Windows.Controls.TextBox
        {
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = WpfBrushes.Transparent,
            Padding = new Thickness(0),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            FontFamily = new System.Windows.Media.FontFamily("Consolas, Cascadia Mono, Segoe UI Variable"),
            Margin = new Thickness(0, 0, 0, 2),
            Visibility = Visibility.Collapsed
        };
        AutomationProperties.SetName(codeBox, codeA11yName);

        var statusText = Text(instructionText, 11);
        statusText.TextWrapping = TextWrapping.Wrap;
        statusText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(statusText, AutomationLiveSetting.Polite);

        var copyErrorText = Text("", 11);
        copyErrorText.TextWrapping = TextWrapping.Wrap;
        copyErrorText.SetResourceReference(TextBlock.ForegroundProperty, "Danger");
        copyErrorText.Margin = new Thickness(0, 4, 0, 0);
        copyErrorText.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(copyErrorText, AutomationLiveSetting.Assertive);

        System.Windows.Controls.Button? copyButton = null;
        async Task ResetCopyFeedbackAsync(int generation)
        {
            try { await Task.Delay(1800, pageToken); }
            catch (OperationCanceledException) { return; }
            void Restore()
            {
                if (pageToken.IsCancellationRequested || copyGeneration != generation || copyButton is null) return;
                copyButton.Content = copyLabel;
                AutomationProperties.SetName(copyButton, copyLabel);
            }
            if (Dispatcher.CheckAccess()) Restore();
            else _ = Dispatcher.BeginInvoke(Restore);
        }

        copyButton = Button(copyLabel, "QuietButton", () =>
        {
            if (string.IsNullOrEmpty(activeCode) || pageToken.IsCancellationRequested) return;
            if (WindowsIntegration.TryCopyToClipboard(activeCode, copyOperation, out _))
            {
                var generation = ++copyGeneration;
                copyErrorText.Text = "";
                copyErrorText.Visibility = Visibility.Collapsed;
                copyButton!.Content = copiedLabel;
                AutomationProperties.SetName(copyButton, copiedLabel);
                DialogSurface.Announce(copyButton, AutomationLiveSetting.Polite);
                _ = ResetCopyFeedbackAsync(generation);
            }
            else
            {
                var clipboardError = S("Error.Clipboard");
                copyErrorText.Text = clipboardError;
                copyErrorText.Visibility = Visibility.Visible;
                DialogSurface.Announce(copyErrorText, AutomationLiveSetting.Assertive);
                ErrorRequested(clipboardError, "OpenUsage");
                ContentChanged?.Invoke();
            }
        });
        copyButton.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "Border");
        copyButton.VerticalAlignment = VerticalAlignment.Center;
        copyButton.Margin = new Thickness(10, 0, 0, 0);
        copyButton.Visibility = Visibility.Collapsed;

        var leftStack = new StackPanel();
        leftStack.Children.Add(codeBox);
        leftStack.Children.Add(statusText);
        leftStack.Children.Add(copyErrorText);

        var rowGrid = new Grid();
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.Children.Add(leftStack);
        Grid.SetColumn(copyButton, 1);
        rowGrid.Children.Add(copyButton);

        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = WpfBrushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 4, 0, 6),
            Child = rowGrid
        };

        return new PairingCodeStrip(card, (code, statusMessage) =>
        {
            var codeChanged = !string.Equals(activeCode, code, StringComparison.Ordinal);
            activeCode = code;
            card.SetResourceReference(Border.BackgroundProperty, "Raised");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            card.BorderThickness = new Thickness(1);
            card.Padding = new Thickness(12, 8, 12, 8);
            codeBox.Text = code;
            codeBox.Visibility = Visibility.Visible;
            copyButton.Visibility = Visibility.Visible;
            if (codeChanged)
            {
                copyGeneration++;
                copyButton.Content = copyLabel;
                AutomationProperties.SetName(copyButton, copyLabel);
            }
            copyErrorText.Text = "";
            copyErrorText.Visibility = Visibility.Collapsed;
            statusText.Text = statusMessage;
            DialogSurface.Announce(statusText, AutomationLiveSetting.Polite);
        });
    }

    private void AddCompanionAdvancedDetails(StackPanel page, DisplayPreferences display)
    {
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

        var advancedDetailsList = new StackPanel();
        var advancedDetailsCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 6, 0, 8),
            Visibility = Visibility.Collapsed,
            Child = advancedDetailsList
        };
        advancedDetailsCard.SetResourceReference(Border.BackgroundProperty, "Raised");
        advancedDetailsCard.SetResourceReference(Border.BorderBrushProperty, "Border");

        var advancedExpanded = false;
        var advancedLabel = S("Settings.Companion.AdvancedDetails");
        System.Windows.Controls.Button? advancedToggle = null;
        advancedToggle = Button(advancedLabel, "QuietButton", () =>
        {
            advancedExpanded = !advancedExpanded;
            advancedDetailsList.Children.Clear();
            if (advancedExpanded)
            {
                var hostIdValue = string.IsNullOrWhiteSpace(store.State.Companion.HostId)
                    ? S("Settings.Companion.Advanced.HostIdPending")
                    : store.State.Companion.HostId;
                string[] lines =
                [
                    F("Settings.Companion.Advanced.Loopback", store.State.Companion.Port),
                    S("Settings.Companion.Advanced.Bluetooth"),
                    F("Settings.Companion.Advanced.Lan", LanCompanionServer.Port),
                    F("Settings.Companion.Advanced.HostId", hostIdValue),
                    F("Settings.Companion.Advanced.TailscaleCommand", store.State.Companion.Port),
                ];
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = Text(lines[i], 11);
                    line.TextWrapping = TextWrapping.Wrap;
                    line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    if (i > 0) line.Margin = new Thickness(0, 4, 0, 0);
                    advancedDetailsList.Children.Add(line);
                }
                advancedDetailsCard.Visibility = Visibility.Visible;
                AutomationProperties.SetItemStatus(advancedToggle!, "Expanded");
            }
            else
            {
                advancedDetailsCard.Visibility = Visibility.Collapsed;
                AutomationProperties.SetItemStatus(advancedToggle!, "Collapsed");
            }
            ContentChanged?.Invoke();
        });
        advancedToggle.HorizontalAlignment = WpfHorizontalAlignment.Left;
        advancedToggle.FontSize = 11.5;
        advancedToggle.Padding = new Thickness(10, 4, 10, 4);
        AutomationProperties.SetName(advancedToggle, advancedLabel);
        AutomationProperties.SetItemStatus(advancedToggle, "Collapsed");

        page.Children.Add(advancedToggle);
        page.Children.Add(advancedDetailsCard);
    }

    private FrameworkElement ThemeChoice(DisplayPreferences display)
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var theme in Enum.GetValues<ColorTheme>())
        {
            var label = AppStrings.Get($"Settings.Theme.{theme}", display);
            var button = Button(label, "SegmentButton", () =>
            {
                EditDisplay(d => d.Theme = theme);
                foreach (System.Windows.Controls.Button child in panel.Children)
                {
                    var selected = Equals(child.DataContext, theme);
                    child.Tag = selected ? "selected" : null;
                    AutomationProperties.SetItemStatus(child, selected ? "Selected" : "");
                }
            });
            var isSelected = display.Theme == theme;
            button.DataContext = theme;
            button.Tag = isSelected ? "selected" : null;
            AutomationProperties.SetItemStatus(button, isSelected ? "Selected" : "");
            button.FontSize = 11;
            button.Padding = new Thickness(10, 3, 10, 3);
            panel.Children.Add(button);
        }
        var frame = new Border { Child = panel, CornerRadius = new CornerRadius(7), Padding = new Thickness(2) };
        frame.SetResourceReference(Border.BackgroundProperty, "Track"); return frame;
    }

    private static StackPanel Group(StackPanel page, string title)
    {
        var heading = Text(title, 11, FontWeights.SemiBold);
        heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        heading.Margin = new Thickness(4, 0, 0, 6); page.Children.Add(heading);
        var rows = new StackPanel();
        var surface = new Border { Child = rows, CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 16) };
        surface.SetResourceReference(Border.BackgroundProperty, "Surface");
        page.Children.Add(surface);
        return rows;
    }
    private static Grid Row(StackPanel group, string label, string? hint, FrameworkElement control)
    {
        if (group.Children.Count > 0)
        {
            var separator = new Border { Height = 1 };
            separator.SetResourceReference(Border.BackgroundProperty, "Border");
            group.Children.Add(separator);
        }
        var grid = new Grid { MinHeight = 44 };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var labels = new StackPanel { Margin = new Thickness(0, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(Text(label, 12, FontWeights.Medium));
        if (hint is not null)
        {
            var description = Text(hint, 11);
            description.TextWrapping = TextWrapping.Wrap;
            description.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            description.Margin = new Thickness(0, 1, 0, 0);
            labels.Children.Add(description);
        }
        grid.Children.Add(labels);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1); grid.Children.Add(control);
        group.Children.Add(grid);
        return grid;
    }
    private static FrameworkElement Choice<T>(string name, IEnumerable<T> values, T selected, Action<T> changed, Func<T, string>? label = null)
    {
        var choice = new WpfComboBox { MinWidth = 76, FontSize = 12, Height = 22 };
        choice.SetResourceReference(StyleProperty, "Choice");
        AutomationProperties.SetName(choice, name);
        foreach (var value in values)
        {
            var item = new ComboBoxItem { Content = label?.Invoke(value) ?? value?.ToString(), Tag = value };
            choice.Items.Add(item);
            if (EqualityComparer<T>.Default.Equals(value, selected)) choice.SelectedItem = item;
        }
        choice.SelectionChanged += (_, _) => { if (choice.SelectedItem is ComboBoxItem { Tag: T value }) changed(value); };
        return choice;
    }
    private static void SelectChoice<T>(WpfComboBox choice, T value)
    {
        foreach (ComboBoxItem item in choice.Items)
            if (EqualityComparer<T>.Default.Equals((T)item.Tag, value)) { choice.SelectedItem = item; break; }
    }
    private static WpfCheckBox Toggle(string name, bool selected, Action<bool> changed)
    {
        var toggle = new WpfCheckBox { IsChecked = selected, VerticalAlignment = VerticalAlignment.Center };
        toggle.SetResourceReference(StyleProperty, "Switch");
        AutomationProperties.SetName(toggle, name);
        toggle.Checked += (_, _) => changed(true);
        toggle.Unchecked += (_, _) => changed(false);
        return toggle;
    }
}
