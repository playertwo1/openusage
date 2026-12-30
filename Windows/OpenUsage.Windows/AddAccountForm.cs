using W = System.Windows;
using C = System.Windows.Controls;
using A = System.Windows.Automation.AutomationProperties;

namespace OpenUsage.Windows;

internal sealed class AddAccountForm : Form
{
    private readonly C.ComboBox provider = new() { MinHeight = 40 };
    private readonly C.TextBox label = new() { MaxLength = 100 };
    private readonly DialogSurface.SecretFieldControl key;
    private readonly C.RadioButton methodConsole = new() { GroupName = "OpenCodeMethod", IsChecked = true, Margin = new W.Thickness(0, 6, 0, 0) };
    private readonly C.RadioButton methodKey = new() { GroupName = "OpenCodeMethod", Margin = new W.Thickness(0, 6, 0, 0) };
    private readonly C.StackPanel methodBlock = new() { Margin = new W.Thickness(0, 16, 0, 0) };
    private readonly Api api;
    private readonly C.StackPanel keyBlock = new() { Margin = new W.Thickness(0, 16, 0, 0) };
    private readonly C.TextBlock status = DialogSurface.Text("", 11, true);
    private readonly C.Button keyPage;
    private readonly C.Button signIn;
    private readonly ProviderLogin login;
    private readonly AccountStore store;
    private CancellationTokenSource? signingIn;
    private readonly CancellationTokenSource lifetime = new();

    public AddAccountForm(AccountStore store, Api api)
    {
        this.store = store; this.api = api; login = new ProviderLogin(api, () => store.State.Display);
        var display = store.State.Display;
        string S(string key) => AppStrings.Get(key, display);
        Text = S("AddAccount.Title"); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(430, 540); FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
        var content = new C.StackPanel { Margin = new W.Thickness(24) };
        var heading = DialogSurface.Text(S("AddAccount.Heading"), 21); heading.FontWeight = W.FontWeights.SemiBold; content.Children.Add(heading);
        content.Children.Add(DialogSurface.Text(S("AddAccount.Subtitle"), 12, true));
        content.Children.Add(DialogSurface.Text(S("AddAccount.Provider"), 12));
        provider.SetResourceReference(W.FrameworkElement.StyleProperty, "Choice"); A.SetName(provider, S("AddAccount.Provider"));
        foreach (var kind in Enum.GetValues<ProviderKind>())
        {
            provider.Items.Add(new C.ComboBoxItem { Content = kind.Name(), Tag = kind });
        }
        content.Children.Add(provider);
        var nameLabel = DialogSurface.Text(S("AddAccount.AccountNameOptional"), 12); nameLabel.Margin = new W.Thickness(0, 18, 0, 8); content.Children.Add(nameLabel);
        A.SetName(label, S("AddAccount.AccountNameA11y")); content.Children.Add(label);
        methodConsole.Content = S("AddAccount.MethodConsole"); methodKey.Content = S("AddAccount.MethodApiKey");
        A.SetName(methodConsole, S("AddAccount.MethodConsole")); A.SetName(methodKey, S("AddAccount.MethodApiKey"));
        methodConsole.SetResourceReference(C.Control.ForegroundProperty, "Foreground"); methodKey.SetResourceReference(C.Control.ForegroundProperty, "Foreground");
        methodBlock.Children.Add(DialogSurface.Text(S("AddAccount.Method"), 12)); methodBlock.Children.Add(methodConsole); methodBlock.Children.Add(methodKey); content.Children.Add(methodBlock);
        key = DialogSurface.SecretField(S("AddAccount.ApiKey"), S("AddAccount.ShowApiKeyA11y"), S("AddAccount.HideApiKeyA11y"));
        keyBlock.Children.Add(DialogSurface.Text(S("AddAccount.ApiKey"), 12)); keyBlock.Children.Add(key.Root);
        keyPage = DialogSurface.Button(S("AddAccount.CreateApiKey"), () =>
        {
            try { WindowsIntegration.OpenUrl(Selected.KeyPage()!); }
            catch (Exception error) { AppLog.Error("KeyPage", error); SetStatus(AppLog.Friendly(error, display), isError: true); }
        });
        keyPage.HorizontalAlignment = W.HorizontalAlignment.Left; keyPage.Margin = new W.Thickness(0, 5, 0, 0); keyBlock.Children.Add(keyPage); content.Children.Add(keyBlock);
        status.Margin = new W.Thickness(0, 16, 0, 16); content.Children.Add(status);
        var buttons = new C.WrapPanel(); signIn = DialogSurface.Button(S("AddAccount.SignIn"), () => _ = SignInAsync(), primary: true, isDefault: true); buttons.Children.Add(signIn); buttons.Children.Add(DialogSurface.Button(S("Main.Cancel"), Close, isCancel: true)); content.Children.Add(buttons);
        DialogSurface.Host(this, new C.ScrollViewer { Content = content, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }, display);
        void SyncMethod()
        {
            methodBlock.Visibility = Selected.OffersConsoleSignIn() ? W.Visibility.Visible : W.Visibility.Collapsed;
            keyBlock.Visibility = UsesKey ? W.Visibility.Visible : W.Visibility.Collapsed;
            signIn.Content = UsesKey ? S("AddAccount.Title") : S("AddAccount.SignIn");
            SetStatus(UsesKey ? S("AddAccount.StatusApiKey") : S("AddAccount.StatusBrowser"), isError: false);
        }
        provider.SelectionChanged += (_, _) => SyncMethod();
        methodConsole.Checked += (_, _) => SyncMethod(); methodKey.Checked += (_, _) => SyncMethod();
        provider.SelectedIndex = 0;
        FormClosing += (_, _) => lifetime.Cancel();
    }
    private ProviderKind Selected => (ProviderKind)((C.ComboBoxItem)provider.SelectedItem).Tag;

    // OpenCode lets the user pick Console sign-in or a Go API key; every other API-key provider is key-only.
    private bool UsesKey => Selected.UsesApiKey() && (!Selected.OffersConsoleSignIn() || methodKey.IsChecked == true);
    // Select the API-key method for OpenCode (tests drive the form through this).
    internal void ChooseApiKeyMethod(bool apiKey) => (apiKey ? methodKey : methodConsole).IsChecked = true;

    internal Task SubmitAsync() => SignInAsync();

    private async Task SignInAsync()
    {
        if (signingIn is not null) return;
        var kind = Selected;
        var display = store.State.Display;
        var usesKey = UsesKey;
        if (usesKey && !AccountStore.ValidSecret(key.Value.Trim())) { SetStatus(AppStrings.Get("AddAccount.InvalidApiKey", display), isError: true); return; }
        signingIn = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token); signingIn.CancelAfter(TimeSpan.FromMinutes(15));
        provider.IsEnabled = signIn.IsEnabled = key.IsEnabled = keyPage.IsEnabled = label.IsEnabled = methodConsole.IsEnabled = methodKey.IsEnabled = false; SetStatus(AppStrings.Get(kind.OffersConsoleSignIn() && usesKey ? "AddAccount.CheckingKey" : "AddAccount.Connecting", display), isError: false);
        try
        {
            var trimmedKey = usesKey ? key.Value.Trim() : "";
            if (kind.OffersConsoleSignIn() && usesKey)
                // A rejected key or a missing Go subscription surfaces here, before anything is saved.
                await new UsageService(api).FetchAsync(kind, new Credential(trimmedKey), signingIn.Token);
            string? capyName = null;
            if (kind == ProviderKind.Capy && usesKey)
            {
                // A rejected Capy key surfaces here, before anything is saved.
                var body = await UsageMappers.CapyBalanceBodyAsync(api, new Credential(trimmedKey), signingIn.Token);
                capyName = CapyUsage.OrganizationName(body) ?? "Capy";
            }
            var result = usesKey ? new LoginResult(capyName ?? kind.Name() + " Account", new Credential(trimmedKey)) : await login.SignInAsync(kind, (prompt, ct) => LoginPromptForm.PromptAsync(this, prompt, store.State.Display, ct), signingIn.Token);
            signingIn.Token.ThrowIfCancellationRequested();
            var name = string.IsNullOrWhiteSpace(label.Text) ? result.Label : label.Text.Trim();
            store.Add(new Account(Guid.NewGuid(), kind, name, result.Credential));
            DialogResult = DialogResult.OK; Close();
        }
        catch (OperationCanceledException) { if (!IsDisposed) SetStatus(AppStrings.Get("AddAccount.Cancelled", display), isError: false); }
        catch (Exception error) { AppLog.Error("SignIn", error); if (!IsDisposed) SetStatus(AppLog.Friendly(error, display), isError: true); }
        finally { signingIn.Dispose(); signingIn = null; if (!IsDisposed) provider.IsEnabled = signIn.IsEnabled = key.IsEnabled = keyPage.IsEnabled = label.IsEnabled = methodConsole.IsEnabled = methodKey.IsEnabled = true; }
    }

    private void SetStatus(string text, bool isError)
    {
        status.Text = text;
        status.SetResourceReference(C.TextBlock.ForegroundProperty, isError ? "Danger" : "Muted");
        DialogSurface.Announce(status, isError ? System.Windows.Automation.AutomationLiveSetting.Assertive : System.Windows.Automation.AutomationLiveSetting.Polite);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { lifetime.Cancel(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
}
