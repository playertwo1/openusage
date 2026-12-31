using W = System.Windows;
using C = System.Windows.Controls;
using A = System.Windows.Automation.AutomationProperties;

namespace OpenUsage.Windows;

internal sealed class ReauthenticateForm : Form
{
    private readonly AccountStore store;
    private readonly Account account;
    private readonly Func<ProviderKind, Func<LoginPrompt, CancellationToken, Task<string?>>, CancellationToken, Task<LoginResult>> signInAsync;
    private readonly Func<string, CancellationToken, Task>? validateKey;
    private readonly DialogSurface.SecretFieldControl? key;
    private readonly C.Button? keyPage;
    private readonly C.TextBlock status;
    private readonly C.Button actionButton;
    private CancellationTokenSource? signingIn;
    private CancellationTokenSource? lifetime = new();

    public (ProviderKind Kind, Credential Credential)? Result { get; private set; }

    public ReauthenticateForm(AccountStore store, Api api, Account account)
        : this(store, account, (kind, prompt, ct) => new ProviderLogin(api).SignInAsync(kind, prompt, ct, store.State.Display),
            account.Kind == ProviderKind.Capy ? (key, ct) => UsageMappers.CapyBalanceBodyAsync(api, new Credential(key), ct)
                : account.Kind.OffersConsoleSignIn() ? (key, ct) => new UsageService(api).FetchAsync(account.Kind, new Credential(key), ct) : null)
    { }

    internal ReauthenticateForm(
        AccountStore store,
        Account account,
        Func<ProviderKind, Func<LoginPrompt, CancellationToken, Task<string?>>, CancellationToken, Task<LoginResult>> signInAsync,
        Func<string, CancellationToken, Task>? validateKey = null)
    {
        this.validateKey = validateKey;
        this.store = store;
        this.account = account;
        this.signInAsync = signInAsync;
        var display = store.State.Display;
        var usesApiKey = account.Kind.UsesApiKey(account.Credential);
        var providerName = account.Kind.Name();
        string S(string id) => AppStrings.Get(id, display);
        string F(string id, params object[] args) => AppStrings.Format(id, display, args);

        Text = S(usesApiKey ? "Reauth.TitleApiKey" : "Reauth.TitleOAuth");
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, usesApiKey ? 420 : 320);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;

        var content = new C.StackPanel { Margin = new W.Thickness(24) };

        var heading = DialogSurface.Text(F(usesApiKey ? "Reauth.HeadingApiKey" : "Reauth.HeadingOAuth", providerName), 20);
        heading.FontWeight = W.FontWeights.SemiBold;
        heading.Margin = new W.Thickness(0, 0, 0, 6);
        content.Children.Add(heading);

        var subtitle = DialogSurface.Text(F(usesApiKey ? "Reauth.SubtitleApiKey" : "Reauth.SubtitleOAuth", providerName), 12, true);
        subtitle.Margin = new W.Thickness(0, 0, 0, 14);
        content.Children.Add(subtitle);

        // Read-only inset summary row: provider icon, static provider name + account label, and lock icon.
        var summaryGrid = new C.Grid();
        summaryGrid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });
        summaryGrid.ColumnDefinitions.Add(new() { Width = new W.GridLength(1, W.GridUnitType.Star) });
        summaryGrid.ColumnDefinitions.Add(new() { Width = W.GridLength.Auto });

        var iconFrame = new C.Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new W.CornerRadius(6),
            BorderThickness = new W.Thickness(1),
            Margin = new W.Thickness(0, 0, 10, 0),
            Child = PresentationTheme.ProviderIcon(account.Kind, 18)
        };
        iconFrame.SetResourceReference(C.Border.BackgroundProperty, "Raised");
        iconFrame.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        summaryGrid.Children.Add(iconFrame);

        var identityText = new C.TextBlock
        {
            VerticalAlignment = W.VerticalAlignment.Center,
            TextTrimming = W.TextTrimming.CharacterEllipsis,
            FontSize = 13
        };
        var providerRun = new System.Windows.Documents.Run(providerName) { FontWeight = W.FontWeights.SemiBold };
        var separatorRun = new System.Windows.Documents.Run(" · ");
        separatorRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
        var labelRun = new System.Windows.Documents.Run(account.Label);
        labelRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
        identityText.Inlines.Add(providerRun);
        identityText.Inlines.Add(separatorRun);
        identityText.Inlines.Add(labelRun);
        C.Grid.SetColumn(identityText, 1);
        summaryGrid.Children.Add(identityText);

        var lockIcon = PresentationTheme.Icon("lock", 15);
        lockIcon.Margin = new W.Thickness(10, 0, 0, 0);
        lockIcon.VerticalAlignment = W.VerticalAlignment.Center;
        lockIcon.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Muted");
        A.SetName(lockIcon, S("Reauth.LockedA11y"));
        C.Grid.SetColumn(lockIcon, 2);
        summaryGrid.Children.Add(lockIcon);

        var summaryRow = new C.Border
        {
            CornerRadius = new W.CornerRadius(8),
            BorderThickness = new W.Thickness(1),
            Padding = new W.Thickness(12, 10, 12, 10),
            Margin = new W.Thickness(0, 0, 0, 14),
            Child = summaryGrid
        };
        summaryRow.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        summaryRow.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        A.SetName(summaryRow, $"{providerName} · {account.Label}");
        content.Children.Add(summaryRow);

        if (usesApiKey)
        {
            var keyLabel = DialogSurface.Text(S("AddAccount.ApiKey"), 12);
            keyLabel.Margin = new W.Thickness(0, 0, 0, 6);
            content.Children.Add(keyLabel);

            key = DialogSurface.SecretField(S("AddAccount.ApiKey"), S("AddAccount.ShowApiKeyA11y"), S("AddAccount.HideApiKeyA11y"));
            content.Children.Add(key.Root);

            keyPage = DialogSurface.Button(S("AddAccount.CreateApiKey"), () =>
            {
                try { WindowsIntegration.OpenUrl(account.Kind.KeyPage()!); }
                catch (Exception error) { AppLog.Error("KeyPage", error, account.Id); SetStatus(AppLog.Friendly(error, display), isError: true); }
            });
            keyPage.HorizontalAlignment = W.HorizontalAlignment.Left;
            keyPage.Margin = new W.Thickness(0, 6, 0, 12);
            content.Children.Add(keyPage);
        }

        status = DialogSurface.Text(F(usesApiKey ? "Reauth.StatusApiKey" : "Reauth.StatusOAuth", providerName), 12, true);
        status.Margin = new W.Thickness(0, 0, 0, 18);
        A.SetLiveSetting(status, System.Windows.Automation.AutomationLiveSetting.Polite);
        content.Children.Add(status);

        var buttons = new C.StackPanel
        {
            Orientation = C.Orientation.Horizontal,
            HorizontalAlignment = W.HorizontalAlignment.Right
        };
        var cancelButton = DialogSurface.Button(S("Main.Cancel"), Close, isCancel: true);
        cancelButton.Margin = new W.Thickness(0, 0, 8, 0);
        actionButton = DialogSurface.Button(S(usesApiKey ? "Reauth.ActionApiKey" : "Reauth.ActionOAuth"), () => _ = SubmitAsync(), primary: true, isDefault: true);
        actionButton.Margin = new W.Thickness(0);
        buttons.Children.Add(cancelButton);
        buttons.Children.Add(actionButton);
        content.Children.Add(buttons);

        DialogSurface.Host(this, new C.ScrollViewer { Content = content, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }, display);
        FormClosing += (_, _) => lifetime?.Cancel();
    }

    internal static bool IsDuplicateIdentity(AccountStore store, Account current, Credential replacement)
    {
        var identity = replacement.Extras?.GetValueOrDefault("account_identity");
        return !string.IsNullOrWhiteSpace(identity) && store.State.Accounts.Any(saved =>
            saved.Id != current.Id
            && saved.Kind == current.Kind
            && string.Equals(saved.Credential.Extras?.GetValueOrDefault("account_identity"), identity, StringComparison.Ordinal));
    }

    internal Task SubmitAsync() => SubmitCoreAsync();

    private async Task SubmitCoreAsync()
    {
        if (signingIn is not null || IsDisposed || lifetime is not { } formLifetime) return;
        var display = store.State.Display;
        var usesApiKey = account.Kind.UsesApiKey(account.Credential);
        var trimmedKey = usesApiKey ? key?.Value.Trim() : null;
        if (usesApiKey && !AccountStore.ValidSecret(trimmedKey))
        {
            SetStatus(AppStrings.Get("AddAccount.InvalidApiKey", display), isError: true);
            return;
        }
        var cts = CancellationTokenSource.CreateLinkedTokenSource(formLifetime.Token);
        signingIn = cts;
        cts.CancelAfter(TimeSpan.FromMinutes(15));
        SetBusy(true);
        SetStatus(AppStrings.Get("AddAccount.Connecting", display), isError: false);
        try
        {
            if (usesApiKey && validateKey is not null)
                // A key OpenCode rejects never replaces the one in use.
                await validateKey(trimmedKey!, cts.Token);
            var loginResult = usesApiKey
                ? new LoginResult(account.Label, new Credential(trimmedKey!))
                : await signInAsync(account.Kind, (prompt, ct) => LoginPromptForm.PromptAsync(this, prompt, store.State.Display, ct), cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (!usesApiKey && IsDuplicateIdentity(store, account, loginResult.Credential))
                throw new ProviderException(AppStrings.Format("Reauth.DuplicateAccount", display, account.Kind.Name()));
            Result = (account.Kind, loginResult.Credential);
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (OperationCanceledException)
        {
            if (!IsDisposed) SetStatus(AppStrings.Get("AddAccount.Cancelled", display), isError: false);
        }
        catch (Exception error)
        {
            AppLog.Error("Reauthenticate", error, account.Id);
            if (!IsDisposed) SetStatus(AppLog.Friendly(error, display), isError: true);
        }
        finally
        {
            signingIn = null;
            cts.Dispose();
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        actionButton.IsEnabled = !busy;
        if (key is not null) key.IsEnabled = !busy;
        if (keyPage is not null) keyPage.IsEnabled = !busy;
    }

    private void SetStatus(string text, bool isError)
    {
        status.Text = text;
        status.SetResourceReference(C.TextBlock.ForegroundProperty, isError ? "Danger" : "Muted");
        DialogSurface.Announce(status, isError ? System.Windows.Automation.AutomationLiveSetting.Assertive : System.Windows.Automation.AutomationLiveSetting.Polite);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref lifetime, null) is { } cts)
        {
            cts.Cancel();
            cts.Dispose();
        }
        base.Dispose(disposing);
    }
}
