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
    private FrameworkElement SettingsPage()
    {
        var page = new StackPanel { Margin = new Thickness(20, 18, 20, 12) };
        var heading = Text("Settings", 15, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 12); page.Children.Add(heading);

        var appearance = Group(page, "Appearance");
        Row(appearance, "Soft Transparency", "A subtle see-through window; turn off for solid black", Toggle("Soft Transparency", store.State.Display.SoftTransparency,
            value => EditDisplay(display => display.SoftTransparency = value)));
        Row(appearance, "Theme", "Follow Windows or choose your own", ThemeChoice());
        Row(appearance, "Text Size", "Keep the numbers easy to read", Choice("Text Size", new[] { 100, 110, 125 }, store.State.Display.TextSize,
            value => EditDisplay(display => display.TextSize = value), value => $"{value}%"));

        var displayGroup = Group(page, "Usage Display");
        Row(displayGroup, "Show Usage As", null, Choice("Show Usage As", Enum.GetValues<UsageDisplay>(), store.State.Display.Usage,
            value => EditDisplay(display => display.Usage = value)));
        Row(displayGroup, "Reset Times", null, Choice("Reset Times", Enum.GetValues<ResetDisplay>(), store.State.Display.Reset,
            value => EditDisplay(display => display.Reset = value), value => value == ResetDisplay.Countdown ? "Countdown" : "Date & Time"));
        Row(displayGroup, "Favorites Only", "Show only starred metrics in Overview", Toggle("Favorites Only", store.State.Display.FavoritesOnly,
            value => EditDisplay(display => display.FavoritesOnly = value)));
        Row(displayGroup, "Hide Account Names", "Keep your account labels private", Toggle("Hide Account Names", store.State.Display.HideAccountNames,
            value => EditDisplay(display => display.HideAccountNames = value)));

        var limits = Group(page, "Priority Limits");
        WpfComboBox? warningChoice = null, criticalChoice = null;
        var syncingLimits = false;
        warningChoice = (WpfComboBox)Choice("Priority Warning", DisplayPreferences.WarningOptions, store.State.Display.WarningLeft, value =>
        {
            if (syncingLimits) return;
            EditDisplay(display => display.SetWarningLeft(value));
            if (criticalChoice is not null)
            {
                syncingLimits = true;
                SelectChoice(criticalChoice, store.State.Display.CriticalLeft);
                syncingLimits = false;
            }
        }, value => $"{value}% left");
        criticalChoice = (WpfComboBox)Choice("Priority Critical", DisplayPreferences.CriticalOptions, store.State.Display.CriticalLeft, value =>
        {
            if (syncingLimits) return;
            EditDisplay(display => display.SetCriticalLeft(value));
            if (warningChoice is not null)
            {
                syncingLimits = true;
                SelectChoice(warningChoice, store.State.Display.WarningLeft);
                syncingLimits = false;
            }
        }, value => $"{value}% left");
        Row(limits, "Warning", "Highlight a limit at this much left or less", warningChoice);
        Row(limits, "Critical", "Flag a limit as critical at this much left or less", criticalChoice);

        var general = Group(page, "General");
        Row(general, "Launch At Sign-In", "Keep OpenUsage in the Windows tray", Toggle("Launch At Windows Sign-In", launchAtLogin, value =>
        {
            try { LaunchAtLoginChanged?.Invoke(value); launchAtLogin = value; }
            catch (Exception error)
            {
                AppLog.Error("LaunchAtLogin", error);
                System.Windows.MessageBox.Show(AppLog.Friendly(error), "OpenUsage", MessageBoxButton.OK, MessageBoxImage.Error);
                Navigate("Settings");
            }
        }));
        Row(general, "Low Usage Alerts", "Notify at 50%, 40%, 30%, 20% and 10% left in the 5h and weekly windows", Toggle("Low Usage Alerts", store.State.Notifications, value =>
        {
            try { store.Edit(state => state.Notifications = value); }
            catch (Exception error)
            {
                AppLog.Error("Notifications", error);
                System.Windows.MessageBox.Show(AppLog.Friendly(error), "OpenUsage", MessageBoxButton.OK, MessageBoxImage.Error);
                Navigate("Settings");
            }
        }));
        var shortcut = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var key in new[] { "Ctrl", "Alt", "U" })
        {
            var cap = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(shortcut.Children.Count == 0 ? 0 : 4, 0, 0, 0), BorderThickness = new Thickness(0, 0, 0, 1), Child = Text(key, 11, FontWeights.Medium) };
            cap.SetResourceReference(Border.BackgroundProperty, "Track"); cap.SetResourceReference(Border.BorderBrushProperty, "Border"); shortcut.Children.Add(cap);
        }
        AutomationProperties.SetName(shortcut, "Global Shortcut Ctrl Alt U");
        Row(general, "Global Shortcut", "Open or hide the panel from anywhere", shortcut);

        Row(general, "Mini Widget", "Show a floating usage panel you can place anywhere", Toggle("Mini Widget", store.State.Display.MiniWidget,
            value => EditDisplay(display => display.MiniWidget = value)));
        Row(general, "Mini Widget Style", "Choose the expanded panel or provider icons", Choice("Mini Widget Style", new[] { false, true }, store.State.Display.MiniCollapsed,
            value => EditDisplay(display => display.MiniCollapsed = value), value => value ? "Provider icons" : "Expanded panel"));
        Row(general, "Orientation", null, Choice("Mini Widget Orientation", new[] { false, true }, store.State.Display.MiniVertical,
            value => EditDisplay(display => display.MiniVertical = value), value => value ? "Vertical" : "Horizontal"));
        Row(general, "Always On Top", null, Toggle("Mini Widget Always On Top", store.State.Display.MiniOnTop,
            value => EditDisplay(display => display.MiniOnTop = value)));
        Row(general, "Lock Position", null, Toggle("Mini Widget Lock Position", store.State.Display.MiniLocked,
            value => EditDisplay(display => display.MiniLocked = value)));

        var companionGroup = Group(page, "Android Companion");
        TextBlock? pairCodeText = null;
        Row(companionGroup, "Local Tailscale Bridge", $"Loopback HTTP on 127.0.0.1:{store.State.Companion.Port} (off by default)", Toggle("Local Tailscale Bridge", store.State.Companion.Enabled, value =>
        {
            try
            {
                store.Edit(state =>
                {
                    state.Companion.Enabled = value;
                    if (value) state.Companion.EnsureHostId();
                    if (!value) state.Companion.PairedDevices.RemoveAll(d => string.Equals(d.Channel, "https", StringComparison.OrdinalIgnoreCase));
                });
                CompanionChanged?.Invoke();
                Navigate("Settings");
            }
            catch (Exception error)
            {
                AppLog.Error("CompanionToggle", error);
                System.Windows.MessageBox.Show(AppLog.Friendly(error), "OpenUsage", MessageBoxButton.OK, MessageBoxImage.Error);
                Navigate("Settings");
            }
        }));

        var bluetoothHint = Text("Read-only GATT peripheral over encrypted Bluetooth LE (off by default)", 11);
        bluetoothHint.TextWrapping = TextWrapping.Wrap;
        bluetoothHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var bluetoothToggle = Toggle("Compartilhar por Bluetooth", store.State.Companion.BluetoothEnabled, value =>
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
            catch (Exception error)
            {
                AppLog.Error("BluetoothCompanionToggle", error);
                System.Windows.MessageBox.Show(AppLog.Friendly(error), "OpenUsage", MessageBoxButton.OK, MessageBoxImage.Error);
                Navigate("Settings");
            }
        });
        Row(companionGroup, "Compartilhar por Bluetooth", "Read-only GATT peripheral over encrypted Bluetooth LE (off by default)", bluetoothToggle);
        bluetoothHint.Visibility = Visibility.Collapsed;
        bluetoothHint.Margin = new Thickness(0, 2, 0, 6);
        companionGroup.Children.Add(bluetoothHint);
        if (BluetoothAvailabilityRequested is not null)
        {
            _ = BluetoothAvailabilityRequested().ContinueWith(t =>
            {
                if (t.IsFaulted || t.IsCanceled) return;
                var availability = t.Result;
                Dispatcher.BeginInvoke(() =>
                {
                    if (!availability.IsSupported)
                    {
                        bluetoothToggle.IsEnabled = false;
                        bluetoothHint.Text = availability.Message ?? BluetoothCompanionServer.UnavailableMessage;
                        bluetoothHint.Visibility = Visibility.Visible;
                        ContentChanged?.Invoke();
                    }
                });
            });
        }

        if (store.State.Companion.Enabled || store.State.Companion.BluetoothEnabled)
        {
            foreach (var account in store.State.Accounts)
            {
                var shared = store.State.Companion.SharedAccounts.Contains(account.Id);
                Row(companionGroup, $"Share {account.Kind.Name()}", account.Label, Toggle($"Share {account.Label}", shared, value =>
                {
                    try { store.SetCompanionShared(account.Id, value); }
                    catch (Exception error) { AppLog.Error("CompanionShare", error); }
                }));
            }
        }

        if (store.State.Companion.BluetoothEnabled)
        {
            TextBlock? bleCodeText = null;
            var bleActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            bleActions.Children.Add(Button("Generate Bluetooth Code", "QuietButton", () =>
            {
                if (BluetoothPairRequested is null || bleCodeText is null) return;
                var (code, expires) = BluetoothPairRequested();
                var hostId = store.State.Companion.HostId;
                bleCodeText.Text = $"Bluetooth Code: {code} (expires {expires.ToLocalTime():HH:mm}) · Host: {hostId}";
                ContentChanged?.Invoke();
            }));
            Row(companionGroup, "Pair via Bluetooth", $"Host ID: {store.State.Companion.HostId} · 5-minute one-time code", bleActions);
            bleCodeText = Text("Press Generate Bluetooth Code, then tap Adicionar por Bluetooth on Android.", 11);
            bleCodeText.TextWrapping = TextWrapping.Wrap;
            bleCodeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            bleCodeText.Margin = new Thickness(0, 4, 0, 6);
            companionGroup.Children.Add(bleCodeText);
        }

        if (store.State.Companion.Enabled)
        {

            string? discoveredServeUrl = null;
            var serveHint = Text("Checking Tailscale Serve…", 11);
            serveHint.TextWrapping = TextWrapping.Wrap;
            serveHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            serveHint.Margin = new Thickness(0, 2, 0, 8);

            var serveActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            var copyServeButton = Button("Copy URL", "QuietButton", () =>
            {
                if (discoveredServeUrl is null) return;
                try { System.Windows.Clipboard.SetText(discoveredServeUrl); }
                catch (Exception error) { AppLog.Error("CompanionCopyUrl", error); }
            });
            copyServeButton.IsEnabled = false;
            serveActions.Children.Add(copyServeButton);

            var exposeServeButton = Button("Enable HTTPS", "QuietButton", () => { });
            exposeServeButton.Margin = new Thickness(6, 0, 0, 0);
            exposeServeButton.Visibility = Visibility.Collapsed;
            serveActions.Children.Add(exposeServeButton);

            Row(companionGroup, "Tailscale HTTPS", "Private tailnet URL for Android", serveActions);
            companionGroup.Children.Add(serveHint);

            var qrImage = new WpfImage
            {
                Width = 152,
                Height = 152,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
            };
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
                        serveHint.Text = $"{serveError} Run: tailscale serve --bg --https=8444 http://127.0.0.1:{store.State.Companion.Port}";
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
                        ? $"Not exposed yet. Click Enable HTTPS or run tailscale serve --bg --https=8444 http://127.0.0.1:{store.State.Companion.Port}"
                        : error;
                    copyServeButton.IsEnabled = false;
                    exposeServeButton.Visibility = Visibility.Visible;
                }
                ContentChanged?.Invoke();
            }

            var port = store.State.Companion.Port;
            exposeServeButton.Click += (_, _) =>
            {
                exposeServeButton.IsEnabled = false;
                serveHint.Text = "Configuring Tailscale Serve…";
                _ = Task.Run(() => TailscaleBridgeHelper.EnsureServeHttpsUrl(port)).ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        exposeServeButton.IsEnabled = true;
                        var result = t.Result;
                        UpdateServeUi(result.Url, result.Error);
                    });
                });
            };

            _ = Task.Run(() => TailscaleBridgeHelper.FindServeHttpsUrl(port)).ContinueWith(t =>
            {
                Dispatcher.BeginInvoke(() => UpdateServeUi(t.Result));
            });

            var pairActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
            var generate = Button("Generate Code", "QuietButton", () =>
            {
                if (CompanionPairRequested is null || pairCodeText is null) return;
                var (code, expires) = CompanionPairRequested();
                pairCodeText.Text = $"Code: {code} (expires {expires.ToLocalTime():HH:mm}) — scan QR or enter code";
                if (!string.IsNullOrWhiteSpace(discoveredServeUrl))
                {
                    ShowPairingQr(discoveredServeUrl, code);
                    return;
                }

                pairCodeText.Text = $"Code: {code} (expires {expires.ToLocalTime():HH:mm}) — preparing QR…";
                _ = Task.Run(() => TailscaleBridgeHelper.EnsureServeHttpsUrl(port)).ContinueWith(t =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        var result = t.Result;
                        UpdateServeUi(result.Url, result.Error);
                        pairCodeText.Text = $"Code: {code} (expires {expires.ToLocalTime():HH:mm})";
                        ShowPairingQr(result.Url, code, result.Error);
                    });
                });
            });
            pairActions.Children.Add(generate);
            var revoke = Button($"Revoke ({store.State.Companion.PairedDevices.Count})", "QuietButton", () =>
            {
                qrCard.Visibility = Visibility.Collapsed;
                qrImage.Source = null;
                CompanionRevokeRequested?.Invoke();
                Navigate("Settings");
            });
            revoke.Margin = new Thickness(6, 0, 0, 0);
            pairActions.Children.Add(revoke);
            Row(companionGroup, "Pair Android", "5-minute one-time code & QR for Tailscale Serve", pairActions);
            pairCodeText = Text("Press Generate Code to show pairing code & QR.", 11);
            pairCodeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            pairCodeText.Margin = new Thickness(0, 4, 0, 6);
            companionGroup.Children.Add(pairCodeText);
            companionGroup.Children.Add(qrCard);
        }

        if ((store.State.Companion.Enabled || store.State.Companion.BluetoothEnabled) && store.State.Companion.PairedDevices.Count > 0)
        {
            foreach (var device in store.State.Companion.PairedDevices.ToList())
            {
                var label = string.IsNullOrWhiteSpace(device.Label) ? device.Id : $"{device.Label} ({device.Id})";
                var channelLabel = string.Equals(device.Channel, "bluetooth", StringComparison.OrdinalIgnoreCase) ? "Bluetooth" : "Tailscale HTTPS";
                var deviceId = device.Id;
                Row(companionGroup, label, $"{channelLabel} · Paired {device.PairedAt.ToLocalTime():dd/MM HH:mm}", Button("Revoke", "QuietButton", () =>
                {
                    CompanionRevokeDeviceRequested?.Invoke(deviceId);
                    Navigate("Settings");
                }));
            }
        }

        var privacy = Text("Accounts stay on this computer. Credentials are protected by your Windows account.", 11);
        privacy.TextWrapping = TextWrapping.Wrap;
        privacy.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        privacy.Margin = new Thickness(0, 8, 0, 14); page.Children.Add(privacy);
        var actions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
        actions.Children.Add(Button("Open Data Folder", "QuietButton", () => OpenDataRequested?.Invoke()));
        var exit = Button("Exit OpenUsage", "QuietButton", () => ExitRequested?.Invoke());
        exit.Margin = new Thickness(6, 0, 0, 0); actions.Children.Add(exit);
        page.Children.Add(actions);
        return new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private FrameworkElement ThemeChoice()
    {
        var panel = new StackPanel { Orientation = WpfOrientation.Horizontal };
        foreach (var theme in Enum.GetValues<ColorTheme>())
        {
            var button = Button(theme.ToString(), "SegmentButton", () =>
            {
                EditDisplay(display => display.Theme = theme);
                foreach (System.Windows.Controls.Button child in panel.Children) child.Tag = Equals(child.DataContext, theme) ? "selected" : null;
            });
            button.DataContext = theme;
            button.Tag = store.State.Display.Theme == theme ? "selected" : null;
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
    private static void Row(StackPanel group, string label, string? hint, FrameworkElement control)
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
        var labels = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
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
