using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using WpfButton = System.Windows.Controls.Button;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using WpfTextBox = System.Windows.Controls.TextBox;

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
        Action? pageSyncShortcutState = null;
        Action? pageSyncUpdateState = null;
        Action? pageStopShortcutRecording = null;
        syncSettingsDisplayState = null;
        syncSettingsShortcutState = null;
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
            if (pageSyncShortcutState is not null && ReferenceEquals(syncSettingsShortcutState, pageSyncShortcutState))
                syncSettingsShortcutState = null;
            if (pageSyncUpdateState is not null && ReferenceEquals(syncSettingsUpdateState, pageSyncUpdateState))
                syncSettingsUpdateState = null;
            pageStopShortcutRecording?.Invoke();
            pageCts.Cancel();
            pageCts.Dispose();
        };
        unloadSettingsPage = unloadPage;
        page.Unloaded += (_, _) => unloadPage();

        switch (currentSettingsTab)
        {
            case SettingsTab.General:
                (pageSyncShortcutState, pageStopShortcutRecording) = BuildGeneralSettingsTab(page, display);
                syncSettingsShortcutState = pageSyncShortcutState;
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

    private (Action SyncShortcut, Action StopRecording) BuildGeneralSettingsTab(StackPanel page, DisplayPreferences display)
    {
        string S(string key) => AppStrings.Get(key, display);
        string F(string key, params object[] args) => AppStrings.Format(key, display, args);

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
        Action<bool>? syncLowUsageAlertControls = null;
        Row(general, S("Settings.LowUsageAlerts"), S("Settings.LowUsageAlerts.Hint"), Toggle(S("Settings.LowUsageAlerts"), store.State.Notifications, value =>
        {
            try
            {
                store.Edit(state => state.Notifications = value);
                syncLowUsageAlertControls?.Invoke(value);
            }
            catch (Exception error) { HandleSettingsError("Notifications", error, "Settings"); }
        }));

        var notificationPrefs = store.State.NotificationPreferences;
        var sessionWindowToggle = Toggle(S("Settings.LowUsageAlerts.SessionWindow"), notificationPrefs.SessionWindow, value =>
        {
            try { store.Edit(state => state.NotificationPreferences.SessionWindow = value); }
            catch (Exception error) { HandleSettingsError("NotificationSessionWindow", error, "Settings"); }
        });
        var weeklyWindowToggle = Toggle(S("Settings.LowUsageAlerts.WeeklyWindow"), notificationPrefs.WeeklyWindow, value =>
        {
            try { store.Edit(state => state.NotificationPreferences.WeeklyWindow = value); }
            catch (Exception error) { HandleSettingsError("NotificationWeeklyWindow", error, "Settings"); }
        });

        var builtInPanel = new StackPanel { Orientation = WpfOrientation.Horizontal };
        var builtInButtons = new List<WpfButton>();
        foreach (var threshold in NotificationPreferences.DefaultBuiltInThresholds.OrderByDescending(t => t))
        {
            var value = threshold;
            WpfButton? thresholdButton = null;
            thresholdButton = Button($"{value}%", "SegmentButton", () =>
            {
                var currentlyEnabled = store.State.NotificationPreferences.BuiltInThresholds.Contains(value);
                try
                {
                    store.Edit(state =>
                    {
                        if (currentlyEnabled) state.NotificationPreferences.BuiltInThresholds.Remove(value);
                        else if (!state.NotificationPreferences.BuiltInThresholds.Contains(value))
                        {
                            state.NotificationPreferences.BuiltInThresholds.Add(value);
                            state.NotificationPreferences.BuiltInThresholds.Sort();
                        }
                    });
                    var nowEnabled = store.State.NotificationPreferences.BuiltInThresholds.Contains(value);
                    thresholdButton!.Tag = nowEnabled ? "selected" : null;
                    AutomationProperties.SetItemStatus(thresholdButton, nowEnabled ? "Selected" : "");
                }
                catch (Exception error) { HandleSettingsError("NotificationBuiltInThreshold", error, "Settings"); }
            });
            var selected = notificationPrefs.BuiltInThresholds.Contains(value);
            thresholdButton.Tag = selected ? "selected" : null;
            AutomationProperties.SetName(thresholdButton, F("Settings.LowUsageAlerts.ThresholdA11y", value));
            AutomationProperties.SetItemStatus(thresholdButton, selected ? "Selected" : "");
            thresholdButton.FontSize = 11;
            thresholdButton.Padding = new Thickness(7, 3, 7, 3);
            builtInPanel.Children.Add(thresholdButton);
            builtInButtons.Add(thresholdButton);
        }
        var builtInFrame = new Border { Child = builtInPanel, CornerRadius = new CornerRadius(7), Padding = new Thickness(2) };
        builtInFrame.SetResourceReference(Border.BackgroundProperty, "Track");

        var customEntryPanel = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var customInput = new WpfTextBox
        {
            Width = 54,
            MaxLength = 3,
            FontSize = 12,
            Padding = new Thickness(6, 3, 6, 3),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(customInput, S("Settings.LowUsageAlerts.CustomInputA11y"));
        var customAddButton = Button(S("Settings.LowUsageAlerts.AddCustom"), "QuietButton", () => { });
        customAddButton.FontSize = 11;
        customAddButton.Padding = new Thickness(8, 3, 8, 3);
        customAddButton.MinHeight = 26;
        customAddButton.BorderThickness = new Thickness(1);
        customAddButton.SetResourceReference(WpfButton.BorderBrushProperty, "Border");
        customAddButton.Margin = new Thickness(6, 0, 0, 0);
        customEntryPanel.Children.Add(customInput);
        customEntryPanel.Children.Add(customAddButton);

        var customNotice = Text("", 11);
        customNotice.TextWrapping = TextWrapping.Wrap;
        customNotice.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        customNotice.Margin = new Thickness(0, 0, 0, 6);
        customNotice.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(customNotice, AutomationLiveSetting.Polite);

        var customChipsPanel = new WrapPanel { Orientation = WpfOrientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };

        void RenderCustomThresholdChips()
        {
            customChipsPanel.Children.Clear();
            var enabled = store.State.Notifications;
            var customValues = store.State.NotificationPreferences.CustomThresholds.OrderByDescending(t => t).ToArray();
            customChipsPanel.Visibility = customValues.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            customChipsPanel.IsEnabled = enabled;
            customChipsPanel.Opacity = enabled ? 1.0 : 0.55;
            foreach (var value in customValues)
            {
                var chipValue = value;
                var chipContent = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var chipText = Text($"{chipValue}%", 11, FontWeights.Medium);
                chipText.Margin = new Thickness(0, 0, 4, 0);
                var removeButton = Button("×", "QuietButton", () =>
                {
                    try
                    {
                        store.Edit(state => state.NotificationPreferences.CustomThresholds.Remove(chipValue));
                        customNotice.Text = "";
                        customNotice.Visibility = Visibility.Collapsed;
                        RenderCustomThresholdChips();
                    }
                    catch (Exception error) { HandleSettingsError("NotificationRemoveCustomThreshold", error, "Settings"); }
                });
                AutomationProperties.SetName(removeButton, F("Settings.LowUsageAlerts.RemoveCustomA11y", chipValue));
                removeButton.FontSize = 11;
                removeButton.Padding = new Thickness(4, 0, 4, 0);
                removeButton.MinHeight = 18;
                removeButton.IsEnabled = enabled;
                chipContent.Children.Add(chipText);
                chipContent.Children.Add(removeButton);
                var chip = new Border
                {
                    Child = chipContent,
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(7, 2, 3, 2),
                    Margin = new Thickness(0, 0, 6, 4),
                    BorderThickness = new Thickness(1)
                };
                chip.SetResourceReference(Border.BackgroundProperty, "Track");
                chip.SetResourceReference(Border.BorderBrushProperty, "Border");
                customChipsPanel.Children.Add(chip);
            }
        }

        void TryAddCustomThreshold()
        {
            var raw = customInput.Text.Trim().TrimEnd('%').Trim();
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value is < 1 or > 99)
            {
                customNotice.Text = S("Settings.LowUsageAlerts.CustomInvalid");
                customNotice.Visibility = Visibility.Visible;
                return;
            }
            var prefs = store.State.NotificationPreferences;
            if (prefs.CustomThresholds.Contains(value) || NotificationPreferences.DefaultBuiltInThresholds.Contains(value))
            {
                customNotice.Text = S("Settings.LowUsageAlerts.CustomDuplicate");
                customNotice.Visibility = Visibility.Visible;
                return;
            }
            try
            {
                store.Edit(state =>
                {
                    state.NotificationPreferences.CustomThresholds.Add(value);
                    state.NotificationPreferences.CustomThresholds.Sort();
                });
                customInput.Text = "";
                customNotice.Text = "";
                customNotice.Visibility = Visibility.Collapsed;
                RenderCustomThresholdChips();
            }
            catch (Exception error) { HandleSettingsError("NotificationAddCustomThreshold", error, "Settings"); }
        }

        customAddButton.Click += (_, _) => TryAddCustomThreshold();
        customInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                TryAddCustomThreshold();
            }
        };

        Grid[] lowUsageAlertDependentRows =
        [
            Row(general, S("Settings.LowUsageAlerts.SessionWindow"), S("Settings.LowUsageAlerts.SessionWindow.Hint"), sessionWindowToggle),
            Row(general, S("Settings.LowUsageAlerts.WeeklyWindow"), S("Settings.LowUsageAlerts.WeeklyWindow.Hint"), weeklyWindowToggle),
            Row(general, S("Settings.LowUsageAlerts.Thresholds"), S("Settings.LowUsageAlerts.Thresholds.Hint"), builtInFrame),
            Row(general, S("Settings.LowUsageAlerts.CustomThresholds"), S("Settings.LowUsageAlerts.CustomThresholds.Hint"), customEntryPanel),
        ];
        general.Children.Add(customNotice);
        general.Children.Add(customChipsPanel);

        FrameworkElement[] lowUsageAlertDependentControls =
        [
            sessionWindowToggle,
            weeklyWindowToggle,
            builtInFrame,
            .. builtInButtons,
            customInput,
            customAddButton
        ];

        void SyncLowUsageAlertControls(bool enabled)
        {
            foreach (var row in lowUsageAlertDependentRows)
            {
                row.IsEnabled = enabled;
                if (row.Children.Count > 0 && row.Children[0] is UIElement labels)
                    labels.Opacity = enabled ? 1.0 : 0.55;
            }
            foreach (var control in lowUsageAlertDependentControls)
                control.IsEnabled = enabled;
            customChipsPanel.IsEnabled = enabled;
            customChipsPanel.Opacity = enabled ? 1.0 : 0.55;
            foreach (var chip in customChipsPanel.Children.OfType<Border>())
                if (chip.Child is StackPanel sp)
                    foreach (var btn in sp.Children.OfType<WpfButton>())
                        btn.IsEnabled = enabled;
        }
        syncLowUsageAlertControls = SyncLowUsageAlertControls;
        RenderCustomThresholdChips();
        SyncLowUsageAlertControls(store.State.Notifications);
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
        Row(general, S("Settings.CredentialExpiryAlerts"), S("Settings.CredentialExpiryAlerts.Hint"), Toggle(S("Settings.CredentialExpiryAlerts"), store.State.CredentialExpiryAlerts, value =>
        {
            try { store.Edit(state => state.CredentialExpiryAlerts = value); }
            catch (Exception error) { HandleSettingsError("CredentialExpiryAlerts", error, "Settings"); }
        }));

        var isRecording = false;
        string? invalidShortcutMessage = null;
        var shortcutControls = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var recordButton = new WpfButton
        {
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(8, 4, 8, 4),
            MinHeight = 28,
            BorderThickness = new Thickness(1)
        };
        recordButton.SetResourceReference(StyleProperty, "QuietButton");
        var disableButton = Button(S("Settings.GlobalShortcut.Disable"), "QuietButton", () => { });
        disableButton.FontSize = 11;
        disableButton.Padding = new Thickness(8, 3, 8, 3);
        disableButton.MinHeight = 26;
        disableButton.Margin = new Thickness(6, 0, 0, 0);
        AutomationProperties.SetName(disableButton, S("Settings.GlobalShortcut.DisableA11y"));

        var resetButton = Button(S("Settings.GlobalShortcut.Reset"), "QuietButton", () => { });
        resetButton.FontSize = 11;
        resetButton.Padding = new Thickness(8, 3, 8, 3);
        resetButton.MinHeight = 26;
        resetButton.Margin = new Thickness(4, 0, 0, 0);
        AutomationProperties.SetName(resetButton, S("Settings.GlobalShortcut.ResetA11y"));

        shortcutControls.Children.Add(recordButton);
        shortcutControls.Children.Add(disableButton);
        shortcutControls.Children.Add(resetButton);

        var shortcutNotice = Text("", 11);
        shortcutNotice.TextWrapping = TextWrapping.Wrap;
        shortcutNotice.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
        shortcutNotice.Margin = new Thickness(0, 0, 0, 8);
        shortcutNotice.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(shortcutNotice, AutomationLiveSetting.Polite);

        void SyncShortcutUi()
        {
            var current = store.State.Display;
            if (isRecording)
            {
                var recordingLabel = Text(S("Settings.GlobalShortcut.Recording"), 11, FontWeights.Medium);
                recordingLabel.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
                recordButton.Content = recordingLabel;
                recordButton.SetResourceReference(WpfButton.BackgroundProperty, "AccentSoft");
                recordButton.SetResourceReference(WpfButton.BorderBrushProperty, "Accent");
                AutomationProperties.SetName(recordButton, S("Settings.GlobalShortcut.RecordingA11y"));
            }
            else if (current.GlobalShortcutEnabled)
            {
                var caps = new StackPanel { Orientation = WpfOrientation.Horizontal };
                foreach (var key in GlobalShortcut.FormatKeycaps(current.GlobalShortcutModifiers, current.GlobalShortcutKey))
                {
                    var cap = new Border
                    {
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(6, 1, 6, 1),
                        Margin = new Thickness(caps.Children.Count == 0 ? 0 : 4, 0, 0, 0),
                        BorderThickness = new Thickness(0, 0, 0, 1),
                        Child = Text(key, 11, FontWeights.Medium)
                    };
                    cap.SetResourceReference(Border.BackgroundProperty, "Track");
                    cap.SetResourceReference(Border.BorderBrushProperty, "Border");
                    caps.Children.Add(cap);
                }
                recordButton.Content = caps;
                recordButton.ClearValue(WpfButton.BackgroundProperty);
                if (globalShortcutConflict)
                    recordButton.SetResourceReference(WpfButton.BorderBrushProperty, "Warning");
                else
                    recordButton.SetResourceReference(WpfButton.BorderBrushProperty, "Border");
                AutomationProperties.SetName(
                    recordButton,
                    F("Settings.GlobalShortcut.CurrentA11y", GlobalShortcut.FormatAccessible(current.GlobalShortcutModifiers, current.GlobalShortcutKey)));
            }
            else
            {
                var disabledLabel = Text(S("Settings.GlobalShortcut.Disabled"), 11, FontWeights.Medium);
                disabledLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                recordButton.Content = disabledLabel;
                recordButton.ClearValue(WpfButton.BackgroundProperty);
                recordButton.SetResourceReference(WpfButton.BorderBrushProperty, "Border");
                AutomationProperties.SetName(recordButton, S("Settings.GlobalShortcut.DisabledA11y"));
            }

            disableButton.IsEnabled = current.GlobalShortcutEnabled;
            resetButton.IsEnabled = !current.IsDefaultGlobalShortcut;

            if (isRecording && invalidShortcutMessage is not null)
            {
                shortcutNotice.Text = invalidShortcutMessage;
                shortcutNotice.Visibility = Visibility.Visible;
            }
            else if (!isRecording && current.GlobalShortcutEnabled && globalShortcutConflict)
            {
                shortcutNotice.Text = F(
                    "Settings.GlobalShortcut.Conflict",
                    GlobalShortcut.FormatDisplay(current.GlobalShortcutModifiers, current.GlobalShortcutKey));
                shortcutNotice.Visibility = Visibility.Visible;
            }
            else
            {
                shortcutNotice.Text = "";
                shortcutNotice.Visibility = Visibility.Collapsed;
            }
        }

        void StartRecording()
        {
            if (isRecording) return;
            isRecording = true;
            invalidShortcutMessage = null;
            recordButton.Focus();
            ShortcutRecordingChanged?.Invoke(true);
            SyncShortcutUi();
        }

        void StopRecording()
        {
            if (!isRecording) return;
            isRecording = false;
            invalidShortcutMessage = null;
            ShortcutRecordingChanged?.Invoke(false);
            SyncShortcutUi();
        }

        recordButton.Click += (_, _) =>
        {
            if (isRecording) StopRecording();
            else StartRecording();
        };
        recordButton.LostKeyboardFocus += (_, _) => StopRecording();
        recordButton.PreviewKeyDown += (_, e) =>
        {
            if (!isRecording) return;
            var actualKey = e.Key == Key.System ? e.SystemKey : e.Key;
            var modifiers = KeyboardModifiersReader();
            if (actualKey == Key.Escape && modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                StopRecording();
                return;
            }
            if (GlobalShortcut.IsModifierKey(actualKey))
            {
                e.Handled = true;
                return;
            }
            e.Handled = true;
            if (!GlobalShortcut.TryFromWpfKey(actualKey, modifiers, out var win32Modifiers, out var win32Key))
            {
                invalidShortcutMessage = S("Settings.GlobalShortcut.Invalid");
                SyncShortcutUi();
                return;
            }
            invalidShortcutMessage = null;
            EditDisplay(d =>
            {
                d.GlobalShortcutEnabled = true;
                d.GlobalShortcutModifiers = win32Modifiers;
                d.GlobalShortcutKey = win32Key;
            });
            StopRecording();
        };

        disableButton.Click += (_, _) =>
        {
            StopRecording();
            EditDisplay(d => d.GlobalShortcutEnabled = false);
            SyncShortcutUi();
        };
        resetButton.Click += (_, _) =>
        {
            StopRecording();
            EditDisplay(d => d.ResetGlobalShortcut());
            SyncShortcutUi();
        };

        Row(general, S("Settings.GlobalShortcut"), S("Settings.GlobalShortcut.Hint"), shortcutControls);
        general.Children.Add(shortcutNotice);
        SyncShortcutUi();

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
        return (SyncShortcutUi, StopRecording);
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
