using W = System.Windows;
using C = System.Windows.Controls;

namespace OpenUsage.Windows;

internal sealed class LoginPromptForm : Form
{
    private readonly TaskCompletionSource<string?> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenRegistration registration;
    private readonly DisplayPreferences display;
    public Task<string?> Result => result.Task;
    public LoginPromptForm(LoginPrompt prompt, CancellationToken ct, DisplayPreferences? display = null)
    {
        this.display = display ?? new();
        string S(string key) => AppStrings.Get(key, this.display);
        Text = S("LoginPrompt.Title"); AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, prompt.AcceptsPastedCode ? 375 : 320); FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
        var content = new C.StackPanel { Margin = new W.Thickness(24) };
        var title = DialogSurface.Text(S("LoginPrompt.Heading"), 20); title.FontWeight = W.FontWeights.SemiBold; content.Children.Add(title);
        content.Children.Add(DialogSurface.Text(prompt.Message, 12, true));
        if (prompt.Code is not null)
        {
            var code = new C.TextBox { Text = prompt.Code, IsReadOnly = true, FontSize = 24, FontWeight = W.FontWeights.SemiBold, Margin = new W.Thickness(0, 8, 0, 10) };
            System.Windows.Automation.AutomationProperties.SetName(code, S("LoginPrompt.DeviceCodeA11y")); content.Children.Add(code);
        }
        var actions = new C.WrapPanel { Margin = new W.Thickness(0, 8, 0, 16) };
        if (prompt.Url is not null)
        {
            actions.Children.Add(DialogSurface.Button(S("LoginPrompt.OpenBrowser"), () => Open(prompt.Url), true));
            actions.Children.Add(DialogSurface.Button(S("LoginPrompt.CopyLink"), () => System.Windows.Clipboard.SetText(prompt.Url)));
            if (prompt.Code is not null) actions.Children.Add(DialogSurface.Button(S("LoginPrompt.CopyCode"), () => System.Windows.Clipboard.SetText(prompt.Code)));
        }
        content.Children.Add(actions);
        if (prompt.AcceptsPastedCode)
        {
            content.Children.Add(DialogSurface.Text(S("LoginPrompt.AuthorizationCode"), 12));
            var code = new C.TextBox { MaxLength = 16384, Margin = new W.Thickness(0, 0, 0, 12) }; System.Windows.Automation.AutomationProperties.SetName(code, S("LoginPrompt.AuthorizationCode")); content.Children.Add(code);
            var buttons = new C.WrapPanel();
            buttons.Children.Add(DialogSurface.Button(S("LoginPrompt.Continue"), () => { if (string.IsNullOrWhiteSpace(code.Text)) return; result.TrySetResult(code.Text.Trim()); Close(); }, primary: true, isDefault: true));
            buttons.Children.Add(DialogSurface.Button(S("Main.Cancel"), Close)); content.Children.Add(buttons);
        }
        else
        {
            content.Children.Add(DialogSurface.Text(S("LoginPrompt.WaitingBrowser"), 12, true));
            content.Children.Add(DialogSurface.Button(S("Main.Cancel"), Close));
        }
        DialogSurface.Host(this, new C.ScrollViewer { Content = content, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }, this.display);
        FormClosed += (_, _) => result.TrySetResult(null);
        Shown += (_, _) => { if (prompt.Url is not null && !ct.IsCancellationRequested) Open(prompt.Url); };
        registration = ct.Register(() => { if (IsHandleCreated && !IsDisposed) BeginInvoke(() => Close()); result.TrySetCanceled(ct); });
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
    protected override void Dispose(bool disposing) { if (disposing) registration.Dispose(); base.Dispose(disposing); }
}
