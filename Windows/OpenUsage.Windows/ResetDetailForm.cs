using W = System.Windows;
using C = System.Windows.Controls;

namespace OpenUsage.Windows;

/// <summary>
/// Lists an account's accumulated resets and lets the user spend one manually.
/// Every spend needs an explicit confirmation that names the reset and the window it refills; cancelling never calls the claim.
/// </summary>
internal sealed class ResetDetailForm : Form
{
    private enum Tone { Muted, Success, Warning, Danger }

    private readonly Account account;
    private readonly DisplayPreferences display;
    private readonly Func<ResetItem, string, CancellationToken, Task<ResetClaimOutcome>> claimAsync;
    private readonly Func<Task<IReadOnlyList<ResetItem>>>? refreshItemsAsync;
    private readonly C.StackPanel list = new();
    private readonly C.TextBlock status = DialogSurface.Text("", 12, true);
    private readonly CancellationTokenSource lifetime = new();
    private IReadOnlyList<ResetItem> items;
    private ResetItem? pending;
    private bool busy;

    public ResetDetailForm(
        Account account,
        IReadOnlyList<ResetItem> items,
        DisplayPreferences display,
        Func<ResetItem, string, CancellationToken, Task<ResetClaimOutcome>> claimAsync,
        Func<Task<IReadOnlyList<ResetItem>>>? refreshItemsAsync = null)
    {
        this.account = account;
        this.items = items;
        this.display = display;
        this.claimAsync = claimAsync;
        this.refreshItemsAsync = refreshItemsAsync;
        Text = S("Resets.Title");
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(480, 520);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;

        var content = new C.StackPanel { Margin = new W.Thickness(24) };
        var heading = DialogSurface.Text(S("Resets.Heading"), 21); heading.FontWeight = W.FontWeights.SemiBold; content.Children.Add(heading);
        content.Children.Add(DialogSurface.Text(F("Resets.Subtitle", account.Kind.Name(), account.Label), 12, true));
        content.Children.Add(list);
        status.Margin = new W.Thickness(0, 12, 0, 12); content.Children.Add(status);
        var buttons = new C.WrapPanel(); buttons.Children.Add(DialogSurface.Button(S("Resets.Close"), Close)); content.Children.Add(buttons);
        DialogSurface.Host(this, new C.ScrollViewer { Content = content, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto }, display);
        Render();
        FormClosing += (_, _) => lifetime.Cancel();
    }

    private string S(string key) => AppStrings.Get(key, display);
    private string F(string key, params object[] args) => AppStrings.Format(key, display, args);

    private void Render()
    {
        list.Children.Clear();
        if (items.Count == 0)
        {
            list.Children.Add(DialogSurface.Text(S("Resets.Empty"), 13, true));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var item in items) list.Children.Add(Row(item, now));
    }

    private C.Border Row(ResetItem item, DateTimeOffset now)
    {
        var panel = new C.StackPanel();
        var title = DialogSurface.Text(TitleOf(item), 14); title.FontWeight = W.FontWeights.SemiBold; title.Margin = new W.Thickness(0, 0, 0, 2); panel.Children.Add(title);
        var refills = DialogSurface.Text(F("Resets.Refills", RefillsOf(item)), 12, true); refills.Margin = new W.Thickness(0, 0, 0, 2); panel.Children.Add(refills);
        panel.Children.Add(DialogSurface.Text(Expiry(item, now), 12, true));

        if (pending is { } p && p.Id == item.Id)
        {
            var confirm = DialogSurface.Text(F("Resets.Confirm", TitleOf(item), RefillsOf(item)), 12);
            confirm.FontWeight = W.FontWeights.SemiBold; panel.Children.Add(confirm);
            var row = new C.WrapPanel();
            row.Children.Add(DialogSurface.Button(S("Resets.ConfirmUse"), () => _ = ClaimAsync(item), primary: true));
            row.Children.Add(DialogSurface.Button(S("Main.Cancel"), () => { pending = null; Render(); }));
            panel.Children.Add(row);
        }
        else
        {
            var use = DialogSurface.Button(S("Resets.Use"), () => { pending = item; SetStatus("", Tone.Muted); Render(); }, primary: true);
            use.IsEnabled = item.UsableNow && !busy;
            System.Windows.Automation.AutomationProperties.SetName(use, F("Resets.UseA11y", TitleOf(item)));
            use.HorizontalAlignment = W.HorizontalAlignment.Left; use.Margin = new W.Thickness(0, 4, 0, 0);
            panel.Children.Add(use);
        }
        var card = new C.Border { Child = panel, CornerRadius = new W.CornerRadius(8), BorderThickness = new W.Thickness(1), Padding = new W.Thickness(12), Margin = new W.Thickness(0, 8, 0, 0) };
        card.SetResourceReference(C.Border.BackgroundProperty, "Surface");
        card.SetResourceReference(C.Border.BorderBrushProperty, "Border");
        return card;
    }

    private bool Portuguese => AppStrings.CultureFor(display).Name == AppStrings.PtBrCode;

    private string TitleOf(ResetItem item) => !Portuguese ? item.Title : item.Kind switch
    {
        ResetKind.Session => "Sessão", ResetKind.Weekly => "Semanal", ResetKind.Fable => "Fable", ResetKind.FullReset => "Reset completo", _ => "Outro"
    };

    /// <summary>The mappers describe a reset in English; in pt-BR the known phrasings are translated so the row never mixes languages.</summary>
    private string RefillsOf(ResetItem item)
    {
        var text = item.RefillsDescription;
        if (!Portuguese) return text;
        const string giveBack = " and gives back what Fable used of your weekly limit";
        var suffix = "";
        if (text.EndsWith(giveBack, StringComparison.Ordinal)) { text = text[..^giveBack.Length]; suffix = " e devolve o que o Fable usou do seu limite semanal"; }
        static string Name(string n) => n switch { "session" => "sessão", "weekly" => "semanal", _ => n };
        string translated;
        if (text == "Refills all your limits") translated = "todos os seus limites";
        else if (text == "Refills your limits") translated = "seus limites";
        else if (text.StartsWith("Refills your ", StringComparison.Ordinal) && text.EndsWith(" limit", StringComparison.Ordinal))
            translated = "seu limite de " + Name(text["Refills your ".Length..^" limit".Length]);
        else if (text.StartsWith("Refills your ", StringComparison.Ordinal) && text.EndsWith(" limits", StringComparison.Ordinal))
        {
            var list = text["Refills your ".Length..^" limits".Length].Replace(" and ", ", ").Split(", ").Select(Name).ToList();
            translated = "seus limites de " + (list.Count == 1 ? list[0] : string.Join(", ", list.Take(list.Count - 1)) + " e " + list[^1]);
        }
        else return item.RefillsDescription;
        return translated + suffix;
    }

    private string Expiry(ResetItem item, DateTimeOffset now)
    {
        if (item.ExpiresAt is not { } at) return S("Resets.NoExpiry");
        if (at <= now || MetricPresentation.FormatDuration(now, at) is not { } duration) return S("Resets.Expiring");
        var date = at.ToLocalTime().ToString("ddd, dd MMM · HH:mm", AppStrings.CultureFor(display));
        return F("Resets.ExpiresIn", duration, date);
    }

    private async Task ClaimAsync(ResetItem item)
    {
        if (busy || IsDisposed) return;
        pending = null; busy = true; Render();
        SetStatus(S("Resets.Claiming"), Tone.Muted);
        var requestId = Guid.NewGuid().ToString("N");
        try
        {
            // The POST is never cancelled by closing the form: an abandoned request may still land, so it finishes and the service keeps its request id.
            var outcome = await claimAsync(item, requestId, CancellationToken.None);
            if (IsDisposed) return;
            SetStatus(outcome.Message, outcome.Status switch
            {
                ResetClaimStatus.Claimed => Tone.Success,
                ResetClaimStatus.Refused => Tone.Warning,
                ResetClaimStatus.Ambiguous => Tone.Warning,
                _ => Tone.Danger
            });
            if (outcome.ShouldRefresh && refreshItemsAsync is not null)
            {
                try { var fresh = await refreshItemsAsync(); if (!lifetime.IsCancellationRequested) items = fresh; }
                catch (OperationCanceledException) { }
                catch (Exception error) { AppLog.Error("ResetRefresh", error, account.Id); if (!IsDisposed) SetStatus(AppLog.Friendly(error, display), Tone.Danger); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { AppLog.Error("ResetClaim", error, account.Id); if (!IsDisposed) SetStatus(AppLog.Friendly(error, display), Tone.Danger); }
        finally { busy = false; if (!IsDisposed) Render(); }
    }

    private void SetStatus(string text, Tone tone)
    {
        status.Text = text;
        status.SetResourceReference(C.TextBlock.ForegroundProperty, tone switch
        {
            Tone.Success => "Success",
            Tone.Warning => "Warning",
            Tone.Danger => "Danger",
            _ => "Muted"
        });
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { lifetime.Cancel(); lifetime.Dispose(); }
        base.Dispose(disposing);
    }
}
