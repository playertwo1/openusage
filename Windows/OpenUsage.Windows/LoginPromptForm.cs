using W = System.Windows;
using C = System.Windows.Controls;

namespace OpenUsage.Windows;

internal sealed class LoginPromptForm : Form
{
    private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenRegistration registration;
    private readonly CancellationTokenSource copyLifetime = new();
    private readonly DisplayPreferences display;
    private readonly C.TextBlock copyStatus = DialogSurface.Text("", 11, true);
    private readonly Dictionary<C.Button, int> copyGenerations = [];
    public Task<string?> Result => result.Task;

    internal static string ResolveMessage(LoginPrompt prompt, DisplayPreferences? display)
        => !string.IsNullOrEmpty(prompt.MessageKey)
            ? (prompt.MessageArgs is { Length: > 0 } args
                ? AppStrings.Format(prompt.MessageKey, display, args)
                : AppStrings.Get(prompt.MessageKey, display))
            : prompt.Message;

    public LoginPromptForm(LoginPrompt prompt, CancellationToken ct, DisplayPreferences? display = null)
    {
        this.display = display ?? new();
        string S(string key) => AppStrings.Get(key, this.display);
        Text = S("LoginPrompt.Title"); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, prompt.AcceptsPastedCode ? 375 : 320); FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
        var content = new C.StackPanel { Margin = new W.Thickness(24) };
        var title = DialogSurface.Text(S("LoginPrompt.Heading"), 20); title.FontWeight = W.FontWeights.SemiBold; content.Children.Add(title);
        content.Children.Add(DialogSurface.Text(ResolveMessage(prompt, this.display), 12, true));
        if (prompt.Code is not null)
        {
            var code = new C.TextBox { Text = prompt.Code, IsReadOnly = true, FontSize = 24, FontWeight = W.FontWeights.SemiBold, Margin = new W.Thickness(0, 8, 0, 10) };
            System.Windows.Automation.AutomationProperties.SetName(code, S("LoginPrompt.DeviceCodeA11y")); content.Children.Add(code);
        }
        var actions = new C.WrapPanel { Margin = new W.Thickness(0, 8, 0, 8) };
        if (prompt.Url is not null)
        {
            actions.Children.Add(DialogSurface.Button(S("LoginPrompt.OpenBrowser"), () => Open(prompt.Url), true));
            actions.Children.Add(CopyButton(S("LoginPrompt.CopyLink"), prompt.Url, "LoginPromptCopyLink"));
            if (prompt.Code is not null) actions.Children.Add(CopyButton(S("LoginPrompt.CopyCode"), prompt.Code, "LoginPromptCopyCode"));
        }
        content.Children.Add(actions);
        copyStatus.Visibility = W.Visibility.Collapsed;
        copyStatus.Margin = new W.Thickness(0, 0, 0, 8);
        content.Children.Add(copyStatus);
        if (prompt.AcceptsPastedCode)
        {
            content.Children.Add(DialogSurface.Text(S("LoginPrompt.AuthorizationCode"), 12));
            var code = new C.TextBox { MaxLength = 16384, Margin = new W.Thickness(0, 0, 0, 8) }; System.Windows.Automation.AutomationProperties.SetName(code, S("LoginPrompt.AuthorizationCode")); content.Children.Add(code);
            var validation = DialogSurface.Text("", 11);
            validation.SetResourceReference(C.TextBlock.ForegroundProperty, "Danger");
            validation.Visibility = W.Visibility.Collapsed;
            validation.Margin = new W.Thickness(0, 0, 0, 12);
            content.Children.Add(validation);
            code.TextChanged += (_, _) =>
            {
                if (validation.Visibility == W.Visibility.Visible)
                {
                    validation.Text = "";
                    validation.Visibility = W.Visibility.Collapsed;
                }
            };
            var buttons = new C.WrapPanel();
            buttons.Children.Add(DialogSurface.Button(S("LoginPrompt.Continue"), () =>
            {
                if (string.IsNullOrWhiteSpace(code.Text))
                {
                    validation.Text = S("LoginPrompt.CodeRequired");
                    validation.Visibility = W.Visibility.Visible;
                    return;
                }
                result.TrySetResult(code.Text.Trim());
                Close();
            }, primary: true, isDefault: true));
            buttons.Children.Add(DialogSurface.Button(S("Main.Cancel"), Close, isCancel: true)); content.Children.Add(buttons);
        }
        else
        {
            content.Children.Add(DialogSurface.Text(S("LoginPrompt.WaitingBrowser"), 12, true));
            content.Children.Add(DialogSurface.Button(S("Main.Cancel"), Close, isCancel: true));
        }
        DialogSurface.Host(this, new C.ScrollViewer { Content = content, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }, this.display);
        FormClosed += (_, _) => result.TrySetResult(null);
        Shown += (_, _) => { if (prompt.Url is not null && !ct.IsCancellationRequested) Open(prompt.Url); };
        registration = ct.Register(() => { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => Close()); result.TrySetCanceled(ct); });
    }
    private C.Button CopyButton(string label, string value, string operation)
    {
        C.Button? button = null;
        button = DialogSurface.Button(label, () =>
        {
            if (WindowsIntegration.TryCopyToClipboard(value, operation, out _))
            {
                var generation = copyGenerations.GetValueOrDefault(button!) + 1;
                copyGenerations[button!] = generation;
                var copied = AppStrings.Get("Common.Copied", display);
                button!.Content = copied;
                System.Windows.Automation.AutomationProperties.SetName(button, copied);
                copyStatus.Text = "";
                copyStatus.Visibility = W.Visibility.Collapsed;
                _ = ResetCopyLabelAsync(button, label, generation);
            }
            else
            {
                copyStatus.Text = AppStrings.Get("Error.Clipboard", display);
                copyStatus.SetResourceReference(C.TextBlock.ForegroundProperty, "Danger");
                copyStatus.Visibility = W.Visibility.Visible;
            }
        });
        return button;
    }

    private async Task ResetCopyLabelAsync(C.Button button, string label, int generation)
    {
        var token = copyLifetime.Token;
        try { await Task.Delay(1800, token); }
        catch (OperationCanceledException) { return; }
        if (IsDisposed || token.IsCancellationRequested) return;
        void Restore()
        {
            if (IsDisposed || token.IsCancellationRequested) return;
            if (copyGenerations.GetValueOrDefault(button) != generation) return;
            button.Content = label;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
        }
        if (button.Dispatcher.CheckAccess()) Restore();
        else _ = button.Dispatcher.BeginInvoke(Restore);
    }

    private void Open(string url)
    {
        try { WindowsIntegration.OpenUrl(url); }
        catch (Exception error) { AppLog.Error("OpenBrowser", error); MessageBox.Show(this, AppStrings.Get("LoginPrompt.BrowserError", display), AppStrings.Get("LoginPrompt.BrowserErrorTitle", display)); }
    }
    internal static Task<string?> PromptAsync(Form owner, LoginPrompt prompt, DisplayPreferences display, CancellationToken ct)
    {
        if (ct.IsCancellationRequested || owner.IsDisposed) return Task.FromCanceled<string?>(ct.IsCancellationRequested ? ct : new CancellationToken(true));
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void ShowPrompt()
        {
            if (owner.IsDisposed || ct.IsCancellationRequested) { completion.TrySetCanceled(ct); return; }
            var form = new LoginPromptForm(prompt, ct, display); form.Show(owner); _ = FinishAsync();
            async Task FinishAsync()
            {
                try { completion.TrySetResult(await form.Result); }
                catch (OperationCanceledException) { completion.TrySetCanceled(ct); }
                finally { if (!form.IsDisposed) form.Close(); form.Dispose(); }
            }
        }
        if (owner.InvokeRequired) owner.BeginInvoke(ShowPrompt); else ShowPrompt();
        return completion.Task;
    }
    protected override void Dispose(bool disposing) { if (disposing) { registration.Dispose(); copyLifetime.Cancel(); copyLifetime.Dispose(); } base.Dispose(disposing); }
}
