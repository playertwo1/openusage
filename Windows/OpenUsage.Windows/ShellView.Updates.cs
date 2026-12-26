using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WpfButton = System.Windows.Controls.Button;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace OpenUsage.Windows;

public enum UpdateUiStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    DownloadingChecksums,
    DownloadingInstaller,
    VerifyingChecksum,
    LaunchingInstaller,
    RateLimited,
    Offline,
    ChecksumMismatch,
    MissingChecksum,
    LaunchFailed,
    Error
}

public sealed record UpdateUiState(
    UpdateUiStatus Status,
    string CurrentVersion,
    bool IsInstalledCopy,
    UpdateRelease? AvailableRelease = null)
{
    public bool IsBusy => Status is
        UpdateUiStatus.Checking or
        UpdateUiStatus.DownloadingChecksums or
        UpdateUiStatus.DownloadingInstaller or
        UpdateUiStatus.VerifyingChecksum or
        UpdateUiStatus.LaunchingInstaller;

    public bool HasError => Status is
        UpdateUiStatus.RateLimited or
        UpdateUiStatus.Offline or
        UpdateUiStatus.ChecksumMismatch or
        UpdateUiStatus.MissingChecksum or
        UpdateUiStatus.LaunchFailed or
        UpdateUiStatus.Error;

    public string ReleasePageUrl => AvailableRelease?.ReleaseUrl ?? WindowsUpdateService.ReleasesPageUrl;
}

public sealed partial class ShellView
{
    public event Action? CheckForUpdatesRequested;
    public event Action<UpdateRelease>? InstallUpdateRequested;
    public event Action<string>? OpenReleasePageRequested;
    public event Action<bool>? AutoCheckUpdatesChanged;
    public event Action<string>? SnoozeUpdateRequested;

    private UpdateUiState updateState = new(
        UpdateUiStatus.Idle,
        WindowsUpdateService.ReadAssemblyVersion(),
        IsInstalledCopy: true);

    private Border? updateBanner;
    private TextBlock? updateBannerTitle;
    private TextBlock? updateBannerDetail;
    private WpfButton? updateBannerAction;
    private WpfButton? updateBannerLater;
    private Action? syncSettingsUpdateState;

    public void SetUpdateState(UpdateUiState state)
    {
        updateState = state;
        var bannerChanged = SyncUpdateBanner();
        if (currentPage == "Settings") syncSettingsUpdateState?.Invoke();
        if (bannerChanged) ContentChanged?.Invoke();
    }

    private Border CreateUpdateBanner()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        updateBannerTitle = Text("", 12, FontWeights.SemiBold);
        updateBannerDetail = Text("", 11);
        updateBannerDetail.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        updateBannerDetail.TextWrapping = TextWrapping.Wrap;
        textStack.Children.Add(updateBannerTitle);
        textStack.Children.Add(updateBannerDetail);
        grid.Children.Add(textStack);

        var actions = new StackPanel { Orientation = WpfOrientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        updateBannerAction = Button("", "PrimaryButton", OnBannerPrimaryAction);
        updateBannerAction.FontSize = 11;
        updateBannerAction.MinHeight = 26;
        updateBannerAction.Padding = new Thickness(10, 4, 10, 4);

        updateBannerLater = Button("", "QuietButton", OnBannerSnooze);
        updateBannerLater.FontSize = 11;
        updateBannerLater.MinHeight = 26;
        updateBannerLater.Padding = new Thickness(8, 4, 8, 4);
        updateBannerLater.Margin = new Thickness(6, 0, 0, 0);

        actions.Children.Add(updateBannerAction);
        actions.Children.Add(updateBannerLater);
        Grid.SetColumn(actions, 1);
        grid.Children.Add(actions);

        updateBanner = new Border
        {
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 10, 8),
            Margin = new Thickness(16, 4, 16, 6),
            Visibility = Visibility.Collapsed,
            Child = grid
        };
        updateBanner.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
        updateBanner.SetResourceReference(Border.BorderBrushProperty, "Border");
        return updateBanner;
    }

    private bool SyncUpdateBanner()
    {
        if (updateBanner is null || updateBannerTitle is null || updateBannerDetail is null || updateBannerAction is null || updateBannerLater is null)
            return false;

        var wasVisible = updateBanner.Visibility == Visibility.Visible;
        var release = updateState.AvailableRelease;
        var snoozed = release is not null
            && string.Equals(store.State.Updates.SnoozedTag, release.TagName, StringComparison.OrdinalIgnoreCase);
        var show = release is not null && !snoozed && (updateState.Status == UpdateUiStatus.UpdateAvailable || updateState.HasError);

        if (!show || release is null)
        {
            updateBanner.Visibility = Visibility.Collapsed;
            return wasVisible;
        }

        var display = store.State.Display;
        var title = AppStrings.Get("Banner.Update.Title", display);
        var detail = AppStrings.Format("Banner.Update.Detail", display, release.Version.ToString());
        var actionLabel = updateState.IsInstalledCopy
            ? AppStrings.Get("Banner.Update.Action", display)
            : AppStrings.Get("Banner.Update.ActionPortable", display);
        var laterLabel = AppStrings.Get("Banner.Update.Later", display);

        updateBannerTitle.Text = title;
        updateBannerDetail.Text = detail;
        updateBannerAction.Content = actionLabel;
        AutomationProperties.SetName(updateBannerAction, actionLabel);
        updateBannerAction.IsEnabled = !updateState.IsBusy;
        updateBannerLater.Content = laterLabel;
        AutomationProperties.SetName(updateBannerLater, AppStrings.Format("Banner.Update.SnoozeA11y", display, release.Version.ToString()));
        updateBanner.Visibility = Visibility.Visible;
        return !wasVisible;
    }

    private void OnBannerPrimaryAction()
    {
        var release = updateState.AvailableRelease;
        if (release is null) return;
        if (!updateState.IsInstalledCopy)
        {
            OpenReleasePageRequested?.Invoke(release.ReleaseUrl);
            return;
        }
        Navigate("Settings", SettingsTab.Updates);
    }

    private void OnBannerSnooze()
    {
        var release = updateState.AvailableRelease;
        if (release is null) return;
        try
        {
            store.Edit(state => state.Updates.SnoozedTag = release.TagName);
            SnoozeUpdateRequested?.Invoke(release.TagName);
            if (SyncUpdateBanner()) ContentChanged?.Invoke();
        }
        catch (Exception error)
        {
            HandleSettingsError("SnoozeUpdate", error, currentPage);
        }
    }

    private Action AddUpdatesGroup(StackPanel page, DisplayPreferences display)
    {
        string S(string key) => AppStrings.Get(key, display);

        var updatesGroup = Group(page, S("Settings.Group.Updates"));

        var versionBadge = Text($"v{updateState.CurrentVersion}", 12, FontWeights.SemiBold);
        versionBadge.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(versionBadge, $"{S("Settings.Updates.CurrentVersion")} v{updateState.CurrentVersion}");
        Row(
            updatesGroup,
            S("Settings.Updates.CurrentVersion"),
            updateState.IsInstalledCopy ? S("Settings.Updates.InstalledHint") : S("Settings.Updates.PortableHint"),
            versionBadge);

        var autoCheckToggle = Toggle(S("Settings.Updates.CheckAutomatically"), store.State.Updates.AutoCheck, value =>
        {
            try
            {
                store.Edit(state => state.Updates.AutoCheck = value);
                AutoCheckUpdatesChanged?.Invoke(value);
            }
            catch (Exception error)
            {
                HandleSettingsError("AutoCheckUpdates", error, "Settings");
            }
        });
        Row(updatesGroup, S("Settings.Updates.CheckAutomatically"), S("Settings.Updates.CheckAutomatically.Hint"), autoCheckToggle);

        var actionButtons = new WrapPanel { Orientation = WpfOrientation.Horizontal };
        var checkButton = Button(S("Settings.Updates.CheckButton"), "QuietButton", () => CheckForUpdatesRequested?.Invoke());
        actionButtons.Children.Add(checkButton);

        var installButton = Button(S("Settings.Updates.InstallButton"), "PrimaryButton", () =>
        {
            if (updateState.AvailableRelease is { } release)
                InstallUpdateRequested?.Invoke(release);
        });
        installButton.Margin = new Thickness(6, 0, 0, 0);
        installButton.Visibility = Visibility.Collapsed;
        actionButtons.Children.Add(installButton);

        var releasePageButton = Button(S("Settings.Updates.OpenReleasePage"), "QuietButton", () =>
        {
            OpenReleasePageRequested?.Invoke(updateState.ReleasePageUrl);
        });
        releasePageButton.Margin = new Thickness(6, 0, 0, 0);
        releasePageButton.Visibility = Visibility.Collapsed;
        actionButtons.Children.Add(releasePageButton);

        Row(updatesGroup, S("Settings.Updates.CheckNow"), S("Settings.Updates.CheckNow.Hint"), actionButtons);

        var statusBlock = Text("", 11);
        statusBlock.TextWrapping = TextWrapping.Wrap;
        statusBlock.Margin = new Thickness(0, 2, 0, 8);
        statusBlock.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetName(statusBlock, S("Settings.Updates.StatusA11y"));
        AutomationProperties.SetLiveSetting(statusBlock, AutomationLiveSetting.Polite);
        updatesGroup.Children.Add(statusBlock);

        var notesHeading = Text(S("Settings.Updates.ReleaseNotes"), 11, FontWeights.SemiBold);
        notesHeading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        notesHeading.Margin = new Thickness(0, 0, 0, 4);

        var notesText = Text("", 11);
        notesText.TextWrapping = TextWrapping.Wrap;
        var notesScroll = new ScrollViewer
        {
            Content = notesText,
            MaxHeight = 140,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var notesCard = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 10),
            Child = notesScroll
        };
        notesCard.SetResourceReference(Border.BackgroundProperty, "Raised");
        notesCard.SetResourceReference(Border.BorderBrushProperty, "Border");

        var notesContainer = new StackPanel { Visibility = Visibility.Collapsed };
        notesContainer.Children.Add(notesHeading);
        notesContainer.Children.Add(notesCard);
        updatesGroup.Children.Add(notesContainer);

        void SyncSection()
        {
            var currentDisplay = store.State.Display;
            var culture = AppStrings.CultureFor(currentDisplay);
            var release = updateState.AvailableRelease;

            versionBadge.Text = $"v{updateState.CurrentVersion}";
            checkButton.IsEnabled = !updateState.IsBusy;

            var canInstall = release is not null && updateState.IsInstalledCopy && !string.IsNullOrWhiteSpace(release.InstallerDownloadUrl);
            installButton.Visibility = canInstall ? Visibility.Visible : Visibility.Collapsed;
            installButton.IsEnabled = !updateState.IsBusy;

            var showReleasePage = (release is not null && !updateState.IsInstalledCopy) || updateState.HasError || (release is not null && !canInstall);
            releasePageButton.Visibility = showReleasePage ? Visibility.Visible : Visibility.Collapsed;
            releasePageButton.SetResourceReference(StyleProperty, !updateState.IsInstalledCopy && release is not null ? "PrimaryButton" : "QuietButton");

            statusBlock.Text = FormatUpdateStatus(updateState, store.State.Updates.LastCheckedAt, currentDisplay, culture);
            statusBlock.SetResourceReference(TextBlock.ForegroundProperty, updateState.HasError ? "Danger" : "Muted");

            if (release is not null && !string.IsNullOrWhiteSpace(release.ReleaseNotes))
            {
                notesText.Text = release.ReleaseNotes;
                AutomationProperties.SetName(notesText, AppStrings.Format("Settings.Updates.ReleaseNotesA11y", currentDisplay, release.Version.ToString()));
                notesContainer.Visibility = Visibility.Visible;
            }
            else
            {
                notesContainer.Visibility = Visibility.Collapsed;
            }
        }

        SyncSection();
        return SyncSection;
    }

    internal static string FormatUpdateStatus(
        UpdateUiState state,
        DateTimeOffset? lastCheckedAt,
        DisplayPreferences display,
        System.Globalization.CultureInfo culture)
    {
        var version = state.AvailableRelease?.Version.ToString() ?? state.CurrentVersion;
        return state.Status switch
        {
            UpdateUiStatus.Checking => AppStrings.Get("Settings.Updates.Status.Checking", display),
            UpdateUiStatus.UpToDate => AppStrings.Format("Settings.Updates.Status.UpToDate", display, state.CurrentVersion),
            UpdateUiStatus.UpdateAvailable => state.IsInstalledCopy
                ? AppStrings.Format("Settings.Updates.Status.Available", display, version)
                : AppStrings.Format("Settings.Updates.Status.AvailablePortable", display, version),
            UpdateUiStatus.DownloadingChecksums => AppStrings.Get("Settings.Updates.Status.DownloadingChecksums", display),
            UpdateUiStatus.DownloadingInstaller => AppStrings.Format("Settings.Updates.Status.DownloadingInstaller", display, version),
            UpdateUiStatus.VerifyingChecksum => AppStrings.Get("Settings.Updates.Status.VerifyingChecksum", display),
            UpdateUiStatus.LaunchingInstaller => AppStrings.Get("Settings.Updates.Status.LaunchingInstaller", display),
            UpdateUiStatus.RateLimited => AppStrings.Get("Settings.Updates.Status.RateLimited", display),
            UpdateUiStatus.Offline => AppStrings.Get("Settings.Updates.Status.Offline", display),
            UpdateUiStatus.ChecksumMismatch => AppStrings.Get("Settings.Updates.Status.ChecksumMismatch", display),
            UpdateUiStatus.MissingChecksum => AppStrings.Get("Settings.Updates.Status.MissingChecksum", display),
            UpdateUiStatus.LaunchFailed => AppStrings.Get("Settings.Updates.Status.LaunchFailed", display),
            UpdateUiStatus.Error => AppStrings.Get("Settings.Updates.Status.Error", display),
            _ => lastCheckedAt is { } checkedAt
                ? AppStrings.Format("Settings.Updates.Status.LastChecked", display, checkedAt.ToLocalTime().ToString("g", culture))
                : AppStrings.Get("Settings.Updates.Status.Idle", display)
        };
    }
}
