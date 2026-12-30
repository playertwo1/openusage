using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfImage = System.Windows.Controls.Image;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace OpenUsage.Windows;

public sealed partial class ShellView
{
    private void BuildCompanionSettingsTab(StackPanel page, DisplayPreferences display, System.Globalization.CultureInfo culture, CancellationToken pageToken)
    {
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

        static Border CreateSeparator()
        {
            var separator = new Border { Height = 1 };
            separator.SetResourceReference(Border.BackgroundProperty, "Border");
            return separator;
        }

        static void InsertTopSeparator(StackPanel section)
        {
            if (section.Children.Count > 0)
                section.Children.Insert(0, CreateSeparator());
        }

        static bool HasKeyboardFocus(UIElement element)
            => element.IsKeyboardFocusWithin || element.IsFocused || ReferenceEquals(Keyboard.FocusedElement, element);

        static bool TryFocus(UIElement? target)
        {
            if (target is null || !target.IsEnabled || target.Visibility != Visibility.Visible || !target.Focusable)
                return false;
            return target.Focus() || ReferenceEquals(Keyboard.Focus(target), target);
        }

        Action<bool, bool, int, bool>? syncCompanionState = null;
        Action? clearTailscalePairing = null;
        PairingCodeStrip? bleCodeStrip = null;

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
                if (!value) clearTailscalePairing?.Invoke();
                CompanionChanged?.Invoke();
                syncCompanionState?.Invoke(value, false, -1, true);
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
                if (!value) bleCodeStrip?.Reset();
                BluetoothCompanionChanged?.Invoke();
                syncCompanionState?.Invoke(false, false, -1, true);
            }
            catch (Exception error) { HandleSettingsError("BluetoothCompanionToggle", error, "Settings"); }
        });
        Row(companionGroup, S("Settings.Companion.Bluetooth"), S("Settings.Companion.Bluetooth.Hint"), bluetoothToggle);
        bluetoothHint.Visibility = Visibility.Collapsed;
        bluetoothHint.Margin = new Thickness(0, 2, 0, 6);
        companionGroup.Children.Add(bluetoothHint);

        var lanToggle = Toggle(S("Settings.Companion.Lan"), store.State.Companion.LanEnabled, value =>
        {
            try
            {
                store.Edit(state => state.Companion.LanEnabled = value);
                CompanionChanged?.Invoke();
                syncCompanionState?.Invoke(false, false, -1, true);
            }
            catch (Exception error) { HandleSettingsError("LanCompanionToggle", error, "Settings"); }
        });
        var lanRow = Row(
            companionGroup,
            S("Settings.Companion.Lan"),
            S("Settings.Companion.Lan.NeedsPairingHint"),
            lanToggle);
        var lanHintText = lanRow.Children.Count > 0 && lanRow.Children[0] is StackPanel lanLabels && lanLabels.Children.Count > 1
            ? lanLabels.Children[1] as TextBlock
            : null;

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

        var sharedAccountsSection = new StackPanel { Visibility = Visibility.Collapsed };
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
            Row(sharedAccountsSection, F("Settings.Companion.ShareProvider", account.Kind.Name()), account.Label, shareToggle);
        }
        InsertTopSeparator(sharedAccountsSection);
        companionGroup.Children.Add(sharedAccountsSection);

        var bluetoothSection = new StackPanel { Visibility = Visibility.Collapsed };
        bleCodeStrip = CreatePairingCodeStrip(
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
        Row(bluetoothSection, S("Settings.Companion.PairViaBluetooth"), S("Settings.Companion.PairViaBluetooth.Hint"), bleActions);
        bluetoothSection.Children.Add(bleCodeStrip.Root);
        InsertTopSeparator(bluetoothSection);
        companionGroup.Children.Add(bluetoothSection);

        var tailscaleSection = new StackPanel { Visibility = Visibility.Collapsed };
        string? discoveredServeUrl = null;
        Task? inFlightServeStatusTask = null;
        var serveHint = Text(S("Settings.Companion.CheckingServe"), 11);
        serveHint.TextWrapping = TextWrapping.Wrap;
        serveHint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        serveHint.Margin = new Thickness(0, 2, 0, 8);

        var serveActions = new WrapPanel { Orientation = WpfOrientation.Horizontal };
        var copyServeLabel = S("Settings.Companion.CopyUrl");
        var copyServeGeneration = 0;
        WpfButton? copyServeButton = null;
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

        Row(tailscaleSection, S("Settings.Companion.TailscaleHttps"), S("Settings.Companion.TailscaleHttps.Hint"), serveActions);
        tailscaleSection.Children.Add(serveHint);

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
                    return await EnsureServeHttpsUrlAsync(store.State.Companion.Port, pageToken);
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
                var url = await FindServeHttpsUrlAsync(store.State.Companion.Port, pageToken);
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

        void EnsureServeStatusLoaded()
        {
            if (!store.State.Companion.Enabled) return;
            if (!string.IsNullOrWhiteSpace(discoveredServeUrl)) return;
            if (inFlightServeStatusTask is not null && !inFlightServeStatusTask.IsCompleted) return;
            serveHint.Text = S("Settings.Companion.CheckingServe");
            copyServeButton.IsEnabled = false;
            exposeServeButton.Visibility = Visibility.Collapsed;
            inFlightServeStatusTask = LoadServeStatusAsync();
        }

        var pairCodeStrip = CreatePairingCodeStrip(
            display,
            pageToken,
            S("Settings.Companion.PairInstruction"),
            S("Settings.Companion.PairingCodeA11y"),
            "CompanionCopyPairingCode");

        clearTailscalePairing = () =>
        {
            pairGeneration++;
            pairCodeStrip.Reset();
            qrCard.Visibility = Visibility.Collapsed;
            qrImage.Source = null;
        };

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
        Row(tailscaleSection, S("Settings.Companion.PairAndroid"), S("Settings.Companion.PairAndroid.Hint"), pairActions);
        tailscaleSection.Children.Add(pairCodeStrip.Root);
        tailscaleSection.Children.Add(qrCard);
        InsertTopSeparator(tailscaleSection);
        companionGroup.Children.Add(tailscaleSection);

        var pairedDevicesList = new StackPanel();
        var pairedDeviceRows = new List<(string DeviceId, Border Separator, Grid Row, WpfButton RevokeButton)>();
        WpfButton? bulkRevokeButton = null;
        bulkRevokeButton = Button(F("Settings.Companion.RevokeCount", store.State.Companion.PairedDevices.Count), "QuietButton", () =>
        {
            var count = store.State.Companion.PairedDevices.Count;
            if (count == 0) return;
            var message = count == 1
                ? S("Settings.Companion.RevokeAll.ConfirmSingle")
                : F("Settings.Companion.RevokeAll.ConfirmPlural", count);
            if (!ConfirmRequested(message, S("Settings.Companion.RevokeAll.Title"))) return;
            var hadFocus = HasKeyboardFocus(bulkRevokeButton!);
            try
            {
                clearTailscalePairing();
                bleCodeStrip.Reset();
                CompanionRevokeRequested?.Invoke();
                syncCompanionState?.Invoke(false, hadFocus, -1, true);
            }
            catch (Exception error) { HandleSettingsError("CompanionRevoke", error, "Settings"); }
        });

        var pairedDevicesHeader = new Grid { MinHeight = 40 };
        pairedDevicesHeader.ColumnDefinitions.Add(new ColumnDefinition());
        pairedDevicesHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pairedDevicesTitle = Text(S("Settings.Companion.PairedDevices"), 12, FontWeights.SemiBold);
        pairedDevicesTitle.Margin = new Thickness(0, 8, 12, 8);
        pairedDevicesHeader.Children.Add(pairedDevicesTitle);
        Grid.SetColumn(bulkRevokeButton, 1);
        pairedDevicesHeader.Children.Add(bulkRevokeButton);

        var pairedDevicesStack = new StackPanel();
        pairedDevicesStack.Children.Add(pairedDevicesHeader);
        pairedDevicesStack.Children.Add(pairedDevicesList);
        var pairedDevicesSection = new Border
        {
            Child = pairedDevicesStack,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 0, 16),
            Visibility = Visibility.Collapsed
        };
        pairedDevicesSection.SetResourceReference(Border.BackgroundProperty, "Surface");
        page.Children.Add(pairedDevicesSection);

        void SyncPairedDevices()
        {
            var currentDevices = store.State.Companion.PairedDevices;
            var currentIds = new HashSet<string>(currentDevices.Select(d => d.Id), StringComparer.Ordinal);
            for (var i = pairedDeviceRows.Count - 1; i >= 0; i--)
            {
                var existing = pairedDeviceRows[i];
                if (!currentIds.Contains(existing.DeviceId))
                {
                    pairedDevicesList.Children.Remove(existing.Separator);
                    pairedDevicesList.Children.Remove(existing.Row);
                    pairedDeviceRows.RemoveAt(i);
                }
            }

            var renderedIds = new HashSet<string>(pairedDeviceRows.Select(r => r.DeviceId), StringComparer.Ordinal);
            foreach (var device in currentDevices)
            {
                if (!renderedIds.Add(device.Id)) continue;
                var label = string.IsNullOrWhiteSpace(device.Label) ? device.Id : $"{device.Label} ({device.Id})";
                var channelLabel = string.Equals(device.Channel, "bluetooth", StringComparison.OrdinalIgnoreCase)
                    ? S("Settings.Companion.Channel.Bluetooth")
                    : S("Settings.Companion.Channel.TailscaleHttps");
                var deviceId = device.Id;
                WpfButton? revokeDeviceButton = null;
                revokeDeviceButton = Button(S("Settings.Companion.Revoke"), "QuietButton", () =>
                {
                    if (!ConfirmRequested(F("Settings.Companion.RevokeDevice.Confirm", label), S("Settings.Companion.RevokeDevice.Title"))) return;
                    var hadFocus = HasKeyboardFocus(revokeDeviceButton!);
                    var removedIndex = pairedDeviceRows.FindIndex(r => string.Equals(r.DeviceId, deviceId, StringComparison.Ordinal));
                    try
                    {
                        CompanionRevokeDeviceRequested?.Invoke(deviceId);
                        syncCompanionState?.Invoke(false, hadFocus, removedIndex, true);
                    }
                    catch (Exception error) { HandleSettingsError("CompanionRevokeDevice", error, "Settings"); }
                });
                AutomationProperties.SetName(revokeDeviceButton, F("Settings.Companion.RevokeDeviceA11y", label));

                var separator = CreateSeparator();
                pairedDevicesList.Children.Add(separator);
                var row = new Grid { MinHeight = 44 };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var labels = new StackPanel { Margin = new Thickness(0, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(Text(label, 12, FontWeights.Medium));
                var subtitle = Text(F("Settings.Companion.PairedAt", channelLabel, device.PairedAt.ToLocalTime().ToString("dd/MM HH:mm", culture)), 11);
                subtitle.TextWrapping = TextWrapping.Wrap;
                subtitle.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                subtitle.Margin = new Thickness(0, 1, 0, 0);
                labels.Children.Add(subtitle);
                row.Children.Add(labels);
                revokeDeviceButton.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(revokeDeviceButton, 1);
                row.Children.Add(revokeDeviceButton);
                pairedDevicesList.Children.Add(row);
                pairedDeviceRows.Add((deviceId, separator, row, revokeDeviceButton));
            }
        }

        var refreshAdvancedDetails = AddCompanionAdvancedDetails(page, display);

        syncCompanionState = (checkServeStatus, restoreFocus, removedDeviceIndex, notifyContentChanged) =>
        {
            var companion = store.State.Companion;
            var deviceCount = companion.PairedDevices.Count;
            var hasPairedDevices = deviceCount > 0;

            lanToggle.IsEnabled = hasPairedDevices;
            lanRow.IsEnabled = hasPairedDevices;
            if (lanRow.Children.Count > 0 && lanRow.Children[0] is UIElement lanLabelsElement)
                lanLabelsElement.Opacity = hasPairedDevices ? 1.0 : 0.72;
            if (lanHintText is not null)
                lanHintText.Text = hasPairedDevices
                    ? S("Settings.Companion.Lan.Hint")
                    : S("Settings.Companion.Lan.NeedsPairingHint");

            sharedAccountsSection.Visibility = store.State.Accounts.Count > 0
                && (companion.Enabled || companion.BluetoothEnabled || (companion.LanEnabled && hasPairedDevices))
                ? Visibility.Visible
                : Visibility.Collapsed;
            bluetoothSection.Visibility = companion.BluetoothEnabled ? Visibility.Visible : Visibility.Collapsed;
            tailscaleSection.Visibility = companion.Enabled ? Visibility.Visible : Visibility.Collapsed;

            if (checkServeStatus && companion.Enabled)
                EnsureServeStatusLoaded();

            SyncPairedDevices();

            var revokeLabel = F("Settings.Companion.RevokeCount", deviceCount);
            bulkRevokeButton.Content = revokeLabel;
            AutomationProperties.SetName(bulkRevokeButton, revokeLabel);
            bulkRevokeButton.IsEnabled = hasPairedDevices;
            pairedDevicesSection.Visibility = (companion.Enabled || companion.BluetoothEnabled || companion.LanEnabled) && hasPairedDevices
                ? Visibility.Visible
                : Visibility.Collapsed;

            refreshAdvancedDetails();

            if (restoreFocus)
            {
                UIElement? focusTarget = null;
                if (pairedDevicesSection.Visibility == Visibility.Visible && pairedDeviceRows.Count > 0)
                {
                    var nextIndex = removedDeviceIndex < 0 ? 0 : Math.Min(removedDeviceIndex, pairedDeviceRows.Count - 1);
                    focusTarget = pairedDeviceRows[nextIndex].RevokeButton;
                }
                else if (pairedDevicesSection.Visibility == Visibility.Visible && bulkRevokeButton.IsEnabled)
                {
                    focusTarget = bulkRevokeButton;
                }

                if (!TryFocus(focusTarget) && !TryFocus(bulkRevokeButton))
                    TryFocus(localBridgeToggle);
            }

            if (notifyContentChanged) ContentChanged?.Invoke();
        };

        syncCompanionState(store.State.Companion.Enabled, false, -1, false);
    }

    private sealed class PairingCodeStrip(Border root, Action<string, string> updateCode, Action resetCode)
    {
        public Border Root { get; } = root;
        public void Show(string code, string statusMessage) => updateCode(code, statusMessage);
        public void Reset() => resetCode();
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

        WpfButton? copyButton = null;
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

        return new PairingCodeStrip(
            card,
            (code, statusMessage) =>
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
            },
            () =>
            {
                activeCode = null;
                copyGeneration++;
                card.BorderThickness = new Thickness(0);
                card.Background = WpfBrushes.Transparent;
                card.Padding = new Thickness(0);
                codeBox.Text = "";
                codeBox.Visibility = Visibility.Collapsed;
                copyButton.Content = copyLabel;
                AutomationProperties.SetName(copyButton, copyLabel);
                copyButton.Visibility = Visibility.Collapsed;
                copyErrorText.Text = "";
                copyErrorText.Visibility = Visibility.Collapsed;
                statusText.Text = instructionText;
            });
    }

    private Action AddCompanionAdvancedDetails(StackPanel page, DisplayPreferences display)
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
        void PopulateAdvancedDetails()
        {
            advancedDetailsList.Children.Clear();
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
        }

        var advancedLabel = S("Settings.Companion.AdvancedDetails");
        WpfButton? advancedToggle = null;
        advancedToggle = Button(advancedLabel, "QuietButton", () =>
        {
            advancedExpanded = !advancedExpanded;
            if (advancedExpanded)
            {
                PopulateAdvancedDetails();
                advancedDetailsCard.Visibility = Visibility.Visible;
                AutomationProperties.SetItemStatus(advancedToggle!, "Expanded");
            }
            else
            {
                advancedDetailsList.Children.Clear();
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

        return () =>
        {
            if (advancedExpanded) PopulateAdvancedDetails();
        };
    }
}
