using OpenUsage.Windows;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

var directory = Path.Combine(Path.GetTempPath(), "OpenUsage-Tests-" + Guid.NewGuid());
Directory.CreateDirectory(directory);
try
{
    void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    var store = new AccountStore(directory);
    var a = new Account(Guid.NewGuid(), ProviderKind.Codex, "First", new Credential("test-secret-one"));
    var b = new Account(Guid.NewGuid(), ProviderKind.Claude, "Second", new Credential("test-secret-two"));
    var c = new Account(Guid.NewGuid(), ProviderKind.Codex, "Third", new Credential("test-secret-three"));
    store.Add(a); store.Add(b); store.Add(c);
    Check(store.State.Accounts.Select(x => x.Id).SequenceEqual(new[] { a.Id, c.Id, b.Id }), "Accounts Must Stay In Provider Insertion Order");
    Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "accounts.dat"))).Contains("test-secret"), "Credentials Must Be Encrypted At Rest");
    Check(new AccountStore(directory).State.Accounts[0].Credential.AccessToken == "test-secret-one", "DPAPI Round Trip");
    store.MoveAccount(c.Id, -1);
    Check(store.State.Accounts[0].Id == c.Id, "Account Reorder");
    store.MoveProvider(ProviderKind.Claude, -1);
    Check(store.State.Accounts[0].Id == b.Id, "Provider Reorder");
    var claudeIdentity = new Credential("claude-access", "claude-refresh", Extras: new() { ["account_identity"] = "claude-account/organization-one" });
    var identifiedClaude = b with { Credential = claudeIdentity };
    store.Replace(identifiedClaude);
    store.Edit(state =>
    {
        state.Pins[AccountStore.MetricKey(b.Id, "Session")] = true;
        state.Hidden.Add(AccountStore.MetricKey(b.Id, "Weekly"));
        state.MetricOrder[b.Id] = ["Weekly", "Session"];
        state.History[b.Id] = [new WeekSample(DateTimeOffset.UtcNow.AddHours(-2), 18)];
    });
    store.SetCompanionShared(b.Id, true);
    var savedCompanionId = store.State.Companion.AccountIds[b.Id];
    var duplicateClaude = new Account(Guid.NewGuid(), ProviderKind.Claude, "Other Claude", new Credential(
        "other-access", Extras: new() { ["account_identity"] = "claude-account/organization-two" }));
    store.Add(duplicateClaude);
    Check(!ReauthenticateForm.IsDuplicateIdentity(store, identifiedClaude, claudeIdentity), "Re-Login Must Allow The Same Account Identity");
    Check(ReauthenticateForm.IsDuplicateIdentity(store, identifiedClaude, duplicateClaude.Credential), "Re-Login Must Reject Another Existing Account Identity");
    foreach (var oauthKind in new[] { ProviderKind.Claude, ProviderKind.Codex, ProviderKind.Cursor, ProviderKind.Antigravity, ProviderKind.Copilot, ProviderKind.Grok })
    {
        var dupStore = new AccountStore(Path.Combine(directory, "dup-" + oauthKind));
        var first = new Account(Guid.NewGuid(), oauthKind, "First", new Credential("t1", Extras: new() { ["account_identity"] = "id-one" }));
        var second = new Account(Guid.NewGuid(), oauthKind, "Second", new Credential("t2", Extras: new() { ["account_identity"] = "id-two" }));
        var otherKind = oauthKind == ProviderKind.Claude ? ProviderKind.Codex : ProviderKind.Claude;
        var unrelated = new Account(Guid.NewGuid(), otherKind, "Other", new Credential("t3", Extras: new() { ["account_identity"] = "id-three" }));
        dupStore.Add(first); dupStore.Add(second); dupStore.Add(unrelated);
        Check(!ReauthenticateForm.IsDuplicateIdentity(dupStore, first, first.Credential), $"{oauthKind} Re-Login Must Allow Own Identity");
        Check(ReauthenticateForm.IsDuplicateIdentity(dupStore, first, second.Credential), $"{oauthKind} Re-Login Must Reject Duplicate Identity");
        Check(!ReauthenticateForm.IsDuplicateIdentity(dupStore, first, unrelated.Credential), $"{oauthKind} Re-Login Must Not Collide With Other Providers");
    }
    var refreshedClaude = claudeIdentity with { AccessToken = "claude-new-access", RefreshToken = "claude-new-refresh" };
    try
    {
        store.UpdateCredential(b.Id, ProviderKind.Codex, refreshedClaude);
        throw new Exception("Mismatched Provider Kind Credential Update Accepted");
    }
    catch (InvalidOperationException) { }
    Check(store.State.Accounts.First(account => account.Id == b.Id).Credential.AccessToken == "claude-access", "Mismatched Provider Kind Must Not Mutate Stored Credential");
    store.UpdateCredential(b.Id, ProviderKind.Claude, refreshedClaude);
    Check(store.State.Accounts.Any(account => account.Id == b.Id && account.Label == b.Label && account.Credential.AccessToken == "claude-new-access"), "UpdateCredential Must Keep The Existing Account Card");
    Check(store.State.Pins[AccountStore.MetricKey(b.Id, "Session")], "UpdateCredential Must Keep Pins");
    Check(store.State.Hidden.Contains(AccountStore.MetricKey(b.Id, "Weekly")), "UpdateCredential Must Keep Hidden Metrics");
    Check(store.State.MetricOrder[b.Id].SequenceEqual(["Weekly", "Session"]), "UpdateCredential Must Keep Metric Order");
    Check(store.State.History[b.Id].Count == 1, "UpdateCredential Must Keep History");
    Check(store.State.Companion.SharedAccounts.Contains(b.Id) && store.State.Companion.AccountIds[b.Id] == savedCompanionId, "UpdateCredential Must Keep Companion Sharing");
    store.Edit(state =>
    {
        state.Pins.Remove(AccountStore.MetricKey(b.Id, "Session"));
        state.Hidden.Remove(AccountStore.MetricKey(b.Id, "Weekly"));
        state.MetricOrder.Remove(b.Id);
        state.History.Remove(b.Id);
    });
    store.SetCompanionShared(b.Id, false);
    Check(store.IsPinned(a, new Metric("Session", 10)), "Existing Codex Pin Default");
    Check(!store.IsPinned(a, new Metric("Spark", 10)), "Other Metrics Must Not Be Pinned By Default");
    Check(new[] { 60d, 50, 45, 40, 31, 30, 20, 10, 0 }.Select(MainForm.AlertLevel).SequenceEqual(new[] { 100, 50, 50, 40, 40, 30, 20, 10, 10 }), "Low Usage Alerts Must Fire At 50, 40, 30, 20 And 10 Percent Remaining");
    var pushed = new DisplayPreferences();
    pushed.SetCriticalLeft(25);
    Check(pushed.CriticalLeft == 25 && pushed.WarningLeft == 30, "Critical Default Push");
    pushed.SetWarningLeft(20);
    Check(pushed.WarningLeft == 20 && pushed.CriticalLeft == 15, "Setting Warning At Or Below Critical Must Push Critical Down");
    pushed.SetCriticalLeft(25);
    Check(pushed.CriticalLeft == 25 && pushed.WarningLeft == 30, "Setting Critical At Or Above Warning Must Push Warning Up");
    pushed.SetWarningLeft(12);
    Check(pushed.WarningLeft == 20 && pushed.IsValid, "Out Of Range Warning Must Clamp");
    Check(!new DisplayPreferences { WarningLeft = 20, CriticalLeft = 20 }.IsValid, "Equal Warning And Critical Must Be Rejected");
    Check(pushed.RefreshInterval == RefreshInterval.Adaptive, "Default RefreshInterval Must Be Adaptive");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(30) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(15), "Adaptive Default RefreshInterval Timers Must Match Idle Cap");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.Adaptive, TimeSpan.FromMinutes(2)) == TimeSpan.FromMinutes(2) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.Adaptive, TimeSpan.FromMinutes(2)) == TimeSpan.FromMinutes(1), "Adaptive Active RefreshInterval Timers Must Match");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.Manual) is null && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.Manual) is null, "Manual RefreshInterval Must Return Null Timers");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.OneMinute) == TimeSpan.FromMinutes(1) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.OneMinute) == TimeSpan.FromSeconds(30), "OneMinute RefreshInterval Timers Must Match");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.TwoMinutes) == TimeSpan.FromMinutes(2) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.TwoMinutes) == TimeSpan.FromMinutes(1), "TwoMinutes RefreshInterval Timers Must Match");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.FiveMinutes) == TimeSpan.FromMinutes(5) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.FiveMinutes) == TimeSpan.FromSeconds(150), "FiveMinutes RefreshInterval Timers Must Match");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.FifteenMinutes) == TimeSpan.FromMinutes(15) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.FifteenMinutes) == TimeSpan.FromSeconds(450), "FifteenMinutes RefreshInterval Timers Must Match");
    Check(DisplayPreferences.PrimaryRefreshInterval(RefreshInterval.ThirtyMinutes) == TimeSpan.FromMinutes(30) && DisplayPreferences.SecondaryRefreshInterval(RefreshInterval.ThirtyMinutes) == TimeSpan.FromMinutes(15), "ThirtyMinutes RefreshInterval Timers Must Match");
    Check(!new DisplayPreferences { RefreshInterval = (RefreshInterval)7 }.IsValid, "Invalid RefreshInterval Value Must Be Rejected");
    Check(!new DisplayPreferences { RefreshInterval = (RefreshInterval)(-1) }.IsValid, "Negative RefreshInterval Value Must Be Rejected");
    var staleCheckNow = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
    Check(!new DisplayPreferences { RefreshInterval = RefreshInterval.Manual }.IsStale(staleCheckNow.AddHours(-2), staleCheckNow), "Manual Mode Must Not Mark Snapshots Stale");
    Check(!new DisplayPreferences { RefreshInterval = RefreshInterval.FifteenMinutes }.IsStale(staleCheckNow.AddMinutes(-10), staleCheckNow), "FifteenMinutes Mode Must Not Mark 10m Snapshot Stale");
    Check(new DisplayPreferences { RefreshInterval = RefreshInterval.FifteenMinutes }.IsStale(staleCheckNow.AddMinutes(-16), staleCheckNow), "FifteenMinutes Mode Must Mark 16m Snapshot Stale");
    Check(!new DisplayPreferences { RefreshInterval = RefreshInterval.ThirtyMinutes }.IsStale(staleCheckNow.AddMinutes(-20), staleCheckNow), "ThirtyMinutes Mode Must Not Mark 20m Snapshot Stale");
    Check(new DisplayPreferences { RefreshInterval = RefreshInterval.ThirtyMinutes }.IsStale(staleCheckNow.AddMinutes(-31), staleCheckNow), "ThirtyMinutes Mode Must Mark 31m Snapshot Stale");
    foreach (var candidateInterval in Enum.GetValues<RefreshInterval>())
    {
        store.Edit(s => s.Display.RefreshInterval = candidateInterval);
        Check(new AccountStore(directory).State.Display.RefreshInterval == candidateInterval, $"RefreshInterval {candidateInterval} Must Persist Across Restarts");
    }
    store.Edit(s => s.Display.RefreshInterval = RefreshInterval.FiveMinutes);

    // Global shortcut preferences: defaults, validation, formatting, WPF key mapping, persistence, and legacy upgrade.
    var defaultShortcut = new DisplayPreferences();
    Check(defaultShortcut.GlobalShortcutEnabled
        && defaultShortcut.GlobalShortcutModifiers == GlobalShortcut.DefaultModifiers
        && defaultShortcut.GlobalShortcutKey == GlobalShortcut.DefaultKey
        && defaultShortcut.IsDefaultGlobalShortcut
        && defaultShortcut.IsValid,
        "Global Shortcut Must Default To Enabled Ctrl+Alt+U");
    Check(GlobalShortcut.FormatKeycaps(GlobalShortcut.DefaultModifiers, GlobalShortcut.DefaultKey).SequenceEqual(["Ctrl", "Alt", "U"]),
        "Default Global Shortcut Keycaps Must Be Ctrl Alt U");
    Check(GlobalShortcut.FormatDisplay(GlobalShortcut.ModControl | GlobalShortcut.ModShift, (uint)Keys.K) == "Ctrl+Shift+K",
        "FormatDisplay Must Join Keycaps With Plus");
    Check(GlobalShortcut.FormatAccessible(GlobalShortcut.ModWin, (uint)Keys.D5) == "Win 5",
        "FormatAccessible Must Format Digit Keys Cleanly");
    Check(GlobalShortcut.IsValid(GlobalShortcut.ModControl | GlobalShortcut.ModShift, (uint)Keys.F9),
        "Modifier Plus Function Key Must Be Valid");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModShift, (uint)Keys.K), "Shift Plus Letter Must Be Rejected So Typing Is Not Captured");
    Check(!GlobalShortcut.IsValid(0, (uint)Keys.U), "Bare Key Without Modifier Must Be Rejected");
    Check(!GlobalShortcut.IsValid(0x100, (uint)Keys.U), "Unknown Modifier Bits Must Be Rejected");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModControl, (uint)Keys.ControlKey), "Modifier-Only Virtual Key Must Be Rejected");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModAlt, (uint)Keys.Menu), "Alt Virtual Key Must Be Rejected");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModControl, (uint)Keys.Escape), "Escape Must Be Rejected As Hotkey");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModAlt, (uint)Keys.Tab), "Tab Must Be Rejected As Hotkey");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModControl | GlobalShortcut.ModAlt, (uint)Keys.Delete), "Ctrl+Alt+Delete Must Be Rejected");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModAlt, (uint)Keys.F4), "Alt+F4 Must Be Rejected");
    Check(!GlobalShortcut.IsValid(GlobalShortcut.ModWin, (uint)Keys.L), "Win+L Must Be Rejected");
    Check(!new DisplayPreferences { GlobalShortcutEnabled = true, GlobalShortcutModifiers = 0, GlobalShortcutKey = (uint)Keys.U }.IsValid,
        "DisplayPreferences Must Reject Enabled Shortcut Without Modifiers");
    Check(!new DisplayPreferences { GlobalShortcutEnabled = true, GlobalShortcutModifiers = GlobalShortcut.ModControl, GlobalShortcutKey = (uint)Keys.ControlKey }.IsValid,
        "DisplayPreferences Must Reject Enabled Modifier-Only Shortcut");
    Check(new DisplayPreferences { GlobalShortcutEnabled = false, GlobalShortcutModifiers = 0, GlobalShortcutKey = 0 }.IsValid,
        "DisplayPreferences Must Allow Disabled Shortcut Regardless Of Key Fields");
    Check(GlobalShortcut.TryFromWpfKey(System.Windows.Input.Key.K, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift, out var wpfMods, out var wpfKey)
        && wpfMods == (GlobalShortcut.ModControl | GlobalShortcut.ModShift) && wpfKey == (uint)Keys.K,
        "TryFromWpfKey Must Convert Valid WPF Key And Modifiers");
    Check(!GlobalShortcut.TryFromWpfKey(System.Windows.Input.Key.K, System.Windows.Input.ModifierKeys.None, out _, out _),
        "TryFromWpfKey Must Reject Bare Key");
    Check(!GlobalShortcut.TryFromWpfKey(System.Windows.Input.Key.F4, System.Windows.Input.ModifierKeys.Alt, out _, out _),
        "TryFromWpfKey Must Reject Reserved Alt+F4");
    store.Edit(s =>
    {
        s.Display.GlobalShortcutEnabled = true;
        s.Display.GlobalShortcutModifiers = GlobalShortcut.ModControl | GlobalShortcut.ModShift;
        s.Display.GlobalShortcutKey = (uint)Keys.K;
    });
    var reloadedShortcut = new AccountStore(directory).State.Display;
    Check(reloadedShortcut.GlobalShortcutEnabled
        && reloadedShortcut.GlobalShortcutModifiers == (GlobalShortcut.ModControl | GlobalShortcut.ModShift)
        && reloadedShortcut.GlobalShortcutKey == (uint)Keys.K
        && !reloadedShortcut.IsDefaultGlobalShortcut,
        "Custom Global Shortcut Must Persist Across Restarts");
    store.Edit(s => s.Display.GlobalShortcutEnabled = false);
    Check(!new AccountStore(directory).State.Display.GlobalShortcutEnabled,
        "Disabled Global Shortcut Must Persist Across Restarts");
    store.Edit(s => s.Display.ResetGlobalShortcut());
    Check(new AccountStore(directory).State.Display.IsDefaultGlobalShortcut,
        "ResetGlobalShortcut Must Restore Default Ctrl+Alt+U Across Restarts");

    // Work schedule preferences: defaults, clamping, validation, and persistence.
    var sched = new DisplayPreferences();
    Check(!sched.WorkScheduleEnabled && sched.ExcludeWeekends && sched.WorkStartHour == 9 && sched.WorkEndHour == 17 && sched.IsValid,
        "Work Schedule Must Default To Disabled Mon-Fri 09:00-17:00");
    sched.SetWorkStartHour(17);
    Check(sched.WorkStartHour == 17 && sched.WorkEndHour == 18 && sched.IsValid, "Setting WorkStartHour At Or Above End Must Push End Up");
    sched.SetWorkEndHour(17);
    Check(sched.WorkEndHour == 17 && sched.WorkStartHour == 16 && sched.IsValid, "Setting WorkEndHour At Or Below Start Must Push Start Down");
    sched.SetWorkStartHour(99);
    Check(sched.WorkStartHour == 23 && sched.WorkEndHour == 24 && sched.IsValid, "Out Of Range WorkStartHour Must Clamp To 23 And Push End To 24");
    sched.SetWorkEndHour(0);
    Check(sched.WorkEndHour == 1 && sched.WorkStartHour == 0 && sched.IsValid, "Out Of Range WorkEndHour Must Clamp To 1 And Push Start To 0");
    sched.SetWorkStartHour(-5);
    Check(sched.WorkStartHour == 0 && sched.IsValid, "Negative WorkStartHour Must Clamp To 0");
    sched.SetWorkEndHour(30);
    Check(sched.WorkEndHour == 24 && sched.IsValid, "High WorkEndHour Must Clamp To 24");
    Check(!new DisplayPreferences { WorkStartHour = 17, WorkEndHour = 17 }.IsValid, "Equal WorkStartHour And WorkEndHour Must Be Rejected");
    Check(!new DisplayPreferences { WorkStartHour = 18, WorkEndHour = 9 }.IsValid, "Inverted WorkStartHour And WorkEndHour Must Be Rejected");
    Check(!new DisplayPreferences { WorkStartHour = -1, WorkEndHour = 17 }.IsValid, "Negative WorkStartHour Must Be Rejected");
    Check(!new DisplayPreferences { WorkStartHour = 9, WorkEndHour = 25 }.IsValid, "WorkEndHour Above 24 Must Be Rejected");
    store.Edit(s =>
    {
        s.Display.WorkScheduleEnabled = true;
        s.Display.ExcludeWeekends = false;
        s.Display.SetWorkStartHour(8);
        s.Display.SetWorkEndHour(18);
    });
    var reloadedSchedule = new AccountStore(directory).State.Display;
    Check(reloadedSchedule.WorkScheduleEnabled && !reloadedSchedule.ExcludeWeekends && reloadedSchedule.WorkStartHour == 8 && reloadedSchedule.WorkEndHour == 18,
        "Work Schedule Preferences Must Persist Across Restarts");
    store.Edit(s =>
    {
        s.Display.WorkScheduleEnabled = false;
        s.Display.ExcludeWeekends = true;
        s.Display.SetWorkStartHour(DisplayPreferences.DefaultWorkStartHour);
        s.Display.SetWorkEndHour(DisplayPreferences.DefaultWorkEndHour);
    });

    // Work schedule pace: weekday-only math, chart calendar elapsed alignment, off-hours guard, post-workday floor, and weekend-skipping RunOutDay.
    static DateTimeOffset LocalTime(int year, int month, int day, int hour)
    {
        var local = new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }
    var weekdayDisplay = new DisplayPreferences { Language = AppLanguage.En, WorkScheduleEnabled = true, ExcludeWeekends = true, WorkStartHour = 9, WorkEndHour = 17 };
    var allDaysDisplay = new DisplayPreferences { Language = AppLanguage.En, WorkScheduleEnabled = true, ExcludeWeekends = false, WorkStartHour = 9, WorkEndHour = 17 };
    var monReset = LocalTime(2026, 1, 12, 0); // Monday 00:00 local (window: Mon Jan 5 00:00 -> Mon Jan 12 00:00)
    var tueEnd = LocalTime(2026, 1, 6, 17);   // Tuesday 17:00 local: 41 calendar hours, 16/40 active hours
    var tueCalendar = WeeklyPace.From(new Metric("Weekly", 40, ResetsAt: monReset), [], tueEnd)!;
    var tueWork = WeeklyPace.From(new Metric("Weekly", 40, ResetsAt: monReset), [], tueEnd, weekdayDisplay)!;
    Check(tueCalendar.RunsOut && !tueWork.RunsOut, "Weekday Schedule Must Avoid False Run-Out When Usage Matches Active Work Hours");
    Check(Math.Abs(tueWork.ElapsedHours - 41) < 0.01, "Work Schedule Pace Must Keep ElapsedHours In Calendar Hours For Chart Alignment");
    Check(Math.Abs(tueWork.Expected - 40) < 0.01 && Math.Abs(tueWork.Projection - 100) < 0.01 && Math.Abs(tueWork.PerDayLeft - 20) < 0.01,
        "Weekday Schedule Must Compute Expected, Projection, And PerDayLeft Over Active Work Hours");
    var tueAllDays = WeeklyPace.From(new Metric("Weekly", 40, ResetsAt: monReset), [], tueEnd, allDaysDisplay)!;
    Check(Math.Abs(tueAllDays.Expected - (16d / 56d * 100d)) < 0.01 && tueAllDays.RunsOut,
        "Including Weekends Must Count All Seven Days Of Active Hours");
    var monBeforeWork = LocalTime(2026, 1, 5, 8); // Before Monday 09:00 -> 0 active hours elapsed
    var offHoursPace = WeeklyPace.From(new Metric("Weekly", 12, ResetsAt: monReset), [], monBeforeWork, weekdayDisplay)!;
    Check(Math.Abs(offHoursPace.Projection - 12) < 0.01 && offHoursPace.RunOutHours is null && offHoursPace.IsPendingWorkdayRate,
        "Sub-Hour Active Elapsed Time Must Return Projection Equal To Used, Null RunOutHours, And IsPendingWorkdayRate");
    Check(offHoursPace.FormatVerdict(weekdayDisplay) == "Waiting for work hours",
        $"Pending Workday Rate Verdict Mismatch: {offHoursPace.FormatVerdict(weekdayDisplay)}");
    Check(tueWork.IsWorkScheduleActive && !tueCalendar.IsWorkScheduleActive, "IsWorkScheduleActive Must Reflect Active Work Schedule");
    Check(tueWork.ExpectedCurve.Count > 2 && tueWork.InactiveBands.Count > 0 && tueCalendar.InactiveBands.Count == 0,
        "Work Schedule Pace Must Generate Stepped ExpectedCurve And InactiveBands");
    Check(tueWork.ExpectedCurve[0].Day == 0 && Math.Abs(tueWork.ExpectedCurve[0].Percent) < 0.01
        && Math.Abs(tueWork.ExpectedCurve[^1].Day - 7) < 0.01 && Math.Abs(tueWork.ExpectedCurve[^1].Percent - 100) < 0.01,
        "Stepped ExpectedCurve Must Span 0..7 Days And 0..100%");
    Check(tueWork.ProjectionCurve.Count >= 2 && Math.Abs(tueWork.ProjectionCurve[0].Day - (tueWork.ElapsedHours / 24d)) < 0.01,
        "Work Schedule ProjectionCurve Must Start At Current Elapsed Day");
    Check(WeeklyPace.FormatWorkScheduleBadge(weekdayDisplay) == "Mon–Fri · 09:00–17:00",
        $"Weekday Badge Mismatch: {WeeklyPace.FormatWorkScheduleBadge(weekdayDisplay)}");
    Check(WeeklyPace.FormatWorkScheduleBadge(allDaysDisplay) == "Daily · 09:00–17:00",
        $"All-Days Badge Mismatch: {WeeklyPace.FormatWorkScheduleBadge(allDaysDisplay)}");
    var ptWeekdayDisplay = new DisplayPreferences { Language = AppLanguage.PtBr, WorkScheduleEnabled = true, ExcludeWeekends = true, WorkStartHour = 9, WorkEndHour = 17 };
    Check(WeeklyPace.FormatWorkScheduleBadge(ptWeekdayDisplay) == "Seg–Sex · 09:00–17:00",
        $"pt-BR Weekday Badge Mismatch: {WeeklyPace.FormatWorkScheduleBadge(ptWeekdayDisplay)}");
    Check(offHoursPace.FormatVerdict(ptWeekdayDisplay) == "Aguardando horário de trabalho",
        $"pt-BR Pending Workday Rate Verdict Mismatch: {offHoursPace.FormatVerdict(ptWeekdayDisplay)}");

    // Inline expected-pace tick position in Used vs Remaining modes, and suppression when Expected is out of bounds.
    var usedPrefs = new DisplayPreferences { Usage = UsageDisplay.Used };
    var remPrefs = new DisplayPreferences { Usage = UsageDisplay.Remaining };
    Check(Math.Abs(MetricPresentation.PaceMarkerPosition(tueWork, usedPrefs)!.Value - 40) < 0.01,
        "Used Mode Pace Marker Must Sit At Expected Percent");
    Check(Math.Abs(MetricPresentation.PaceMarkerPosition(tueWork, remPrefs)!.Value - 60) < 0.01,
        "Remaining Mode Pace Marker Must Sit At 100 - Expected Percent");
    Check(MetricPresentation.PaceMarkerPosition(null, usedPrefs) is null, "Null Pace Must Not Produce A Pace Marker");
    Check(MetricPresentation.PaceMarkerPosition(offHoursPace, usedPrefs) is null, "Zero Expected Pace Must Not Produce A Pace Marker");
    var satNoon = LocalTime(2026, 1, 10, 12); // After Friday 17:00 before Monday reset -> 0 active hours remaining
    var postWorkPace = WeeklyPace.From(new Metric("Weekly", 50, ResetsAt: monReset), [], satNoon, weekdayDisplay)!;
    Check(double.IsFinite(postWorkPace.PerDayLeft) && postWorkPace.PerDayLeft > 0,
        "Zero Remaining Active Hours Must Clamp PerDayLeft To A Finite Positive Value");
    // Weekend-skipping RunOutDay: Thu Jan 8 09:00 -> Thu Jan 15 09:00; on Fri Jan 9 13:00 (12 active hours), 60% used -> 20 active hours to run out -> Mon Jan 12 13:00.
    var thuReset = LocalTime(2026, 1, 15, 9);
    var friMidday = LocalTime(2026, 1, 9, 13);
    var skipWeekendPace = WeeklyPace.From(new Metric("Weekly", 60, ResetsAt: thuReset), [], friMidday, weekdayDisplay)!;
    Check(skipWeekendPace.RunsOut && skipWeekendPace.RunOutDay(weekdayDisplay) == "Mon",
        $"Work Schedule RunOutDay Must Skip Weekends (Expected Mon, Got '{skipWeekendPace.RunOutDay(weekdayDisplay)}')");

    // Schedule-aware UsageAlertTracker: Wednesday 17:00 with 50% used is on pace under Mon-Fri 09:00-17:00 (24/40 active hours) but runs out under 168h calendar pace.
    var wedEnd = LocalTime(2026, 1, 7, 17);
    var paceAlertStore = new AccountStore(Path.Combine(directory, "pace-alerts"));
    var paceAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work Claude", new Credential("token-pace"));
    paceAlertStore.Add(paceAccount);
    paceAlertStore.Edit(s => { s.Notifications = true; s.Display.Language = AppLanguage.En; s.Display.WorkScheduleEnabled = false; });
    var calendarAlerts = new UsageAlertTracker().Evaluate(paceAlertStore, paceAccount, new UsageSnapshot("Max", [new("Weekly", 50, ResetsAt: monReset)]), wedEnd);
    Check(calendarAlerts.Count == 1 && calendarAlerts[0].Body.Contains("runs out", StringComparison.OrdinalIgnoreCase),
        $"Calendar Alert Must Warn Of Run-Out Mid-Week, Got: {(calendarAlerts.Count > 0 ? calendarAlerts[0].Body : "<none>")}");
    paceAlertStore.Edit(s => { s.Display.WorkScheduleEnabled = true; s.Display.ExcludeWeekends = true; s.Display.SetWorkStartHour(9); s.Display.SetWorkEndHour(17); });
    var scheduleAlerts = new UsageAlertTracker().Evaluate(paceAlertStore, paceAccount, new UsageSnapshot("Max", [new("Weekly", 50, ResetsAt: monReset)]), wedEnd);
    Check(scheduleAlerts.Count == 1 && scheduleAlerts[0].Body.Contains("on pace", StringComparison.OrdinalIgnoreCase),
        $"Work Schedule Alert Must Report On Pace Mid-Week, Got: {(scheduleAlerts.Count > 0 ? scheduleAlerts[0].Body : "<none>")}");

    var alertStore = new AccountStore(Path.Combine(directory, "alerts"));
    var profileOne = new Account(Guid.NewGuid(), ProviderKind.Codex, "Profile One", new Credential("token-one"));
    var profileTwo = new Account(Guid.NewGuid(), ProviderKind.Claude, "Profile Two", new Credential("token-two"));
    alertStore.Add(profileOne); alertStore.Add(profileTwo);
    alertStore.Edit(s => { s.Notifications = true; s.Display.SetWarningLeft(45); s.Display.SetCriticalLeft(25); });
    var tracker = new UsageAlertTracker();
    var resetA = DateTimeOffset.UtcNow.AddHours(4);
    var resetB = resetA.AddHours(5);
    var firstDrop = tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 55, ResetsAt: resetA)]), DateTimeOffset.UtcNow);
    Check(firstDrop.Count == 1 && !firstDrop[0].Critical && firstDrop[0].Severity == UsageAlertSeverity.Warning, "Configured Warning Threshold Must Fire At 45 Percent Left With Warning Severity");
    var duplicateDrop = tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 56, ResetsAt: resetA)]), DateTimeOffset.UtcNow);
    Check(duplicateDrop.Count == 0, "Same Window And Level Must Deduplicate");
    var secondProfileDrop = tracker.Evaluate(alertStore, profileTwo, new UsageSnapshot("Max", [new("Session", 75, ResetsAt: resetA)]), DateTimeOffset.UtcNow);
    Check(secondProfileDrop.Count == 1 && secondProfileDrop[0].Critical && secondProfileDrop[0].Severity == UsageAlertSeverity.Critical, "Second Profile Must Evaluate Alerts Independently With Critical Severity");
    var slidingDrop = tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 55, ResetsAt: resetB)]), DateTimeOffset.UtcNow);
    Check(slidingDrop.Count == 0, "Sliding Reset Before Prior Reset Passes Must Not Start New Alert Window");
    var newWindowDrop = tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 55, ResetsAt: resetB.AddHours(5))]), resetB.AddMinutes(1));
    Check(newWindowDrop.Count == 1, "New Reset Window After Prior Reset Passes Must Allow Alert To Fire Again");
    var recovered = tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 10, ResetsAt: resetB.AddHours(5))]), resetB.AddMinutes(2));
    Check(recovered.Count == 0 && tracker.Evaluate(alertStore, profileOne, new UsageSnapshot("Pro", [new("Session", 76, ResetsAt: resetB.AddHours(5))]), resetB.AddMinutes(3)).Single().Critical, "Recovering Usage Must Reset Deduplication And Fire Critical");

    // Configurable alert thresholds and per-window toggles: defaults, custom thresholds, empty set, window filtering, and validation.
    var customAlertDir = Path.Combine(directory, "custom-alerts");
    var customAlertStore = new AccountStore(customAlertDir);
    var defaultPrefs = customAlertStore.State.NotificationPreferences;
    Check(defaultPrefs.SessionWindow && defaultPrefs.WeeklyWindow
        && defaultPrefs.BuiltInThresholds.SequenceEqual(NotificationPreferences.DefaultBuiltInThresholds)
        && defaultPrefs.CustomThresholds.Count == 0 && defaultPrefs.HasDefaultThresholds && defaultPrefs.IsValid,
        "NotificationPreferences Must Default To Both Windows Enabled And Built-In 10-50 Milestones");
    var customAlertAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "Alerts Work", new Credential("token-custom-alerts"));
    customAlertStore.Add(customAlertAccount);

    // Non-default Display WarningLeft/CriticalLeft are preserved when NotificationPreferences uses default thresholds.
    var nonDefaultDisplay = new DisplayPreferences { Language = AppLanguage.En };
    nonDefaultDisplay.SetWarningLeft(45);
    nonDefaultDisplay.SetCriticalLeft(25);
    Check(UsageAlertTracker.Milestones(nonDefaultDisplay, defaultPrefs).SequenceEqual([10, 20, 25, 30, 40, 45, 50]),
        "Default NotificationPreferences Must Preserve Non-Default Display WarningLeft And CriticalLeft Milestones");

    // Custom thresholds + subset of built-in thresholds.
    var customPrefs = new NotificationPreferences { BuiltInThresholds = [20, 40], CustomThresholds = [15, 75] };
    Check(!customPrefs.HasDefaultThresholds && customPrefs.IsValid, "Custom NotificationPreferences Must Be Valid And Non-Default");
    Check(UsageAlertTracker.Milestones(nonDefaultDisplay, customPrefs).SequenceEqual([15, 20, 40, 75]),
        "Custom NotificationPreferences Must Combine Enabled Built-In And Custom Thresholds");
    Check(UsageAlertTracker.AlertLevel(80, nonDefaultDisplay, customPrefs) == 100
        && UsageAlertTracker.AlertLevel(75, nonDefaultDisplay, customPrefs) == 75
        && UsageAlertTracker.AlertLevel(50, nonDefaultDisplay, customPrefs) == 75
        && UsageAlertTracker.AlertLevel(40, nonDefaultDisplay, customPrefs) == 40
        && UsageAlertTracker.AlertLevel(15, nonDefaultDisplay, customPrefs) == 15,
        "AlertLevel Must Evaluate Against Combined Built-In And Custom Thresholds");

    // Empty milestone set must return AlertLevel 100 and emit no low-usage alerts without throwing.
    var emptyPrefs = new NotificationPreferences { BuiltInThresholds = [], CustomThresholds = [] };
    Check(emptyPrefs.IsValid && UsageAlertTracker.Milestones(nonDefaultDisplay, emptyPrefs).Length == 0,
        "Empty Milestone Set Must Be Valid And Return No Milestones");
    Check(UsageAlertTracker.AlertLevel(5, nonDefaultDisplay, emptyPrefs) == 100
        && UsageAlertTracker.AlertLevel(0, null, emptyPrefs) == 100,
        "Empty Milestone Set Must Return AlertLevel 100 Without Throwing");
    customAlertStore.Edit(s =>
    {
        s.Notifications = true;
        s.Display.Language = AppLanguage.En;
        s.NotificationPreferences.BuiltInThresholds = [];
        s.NotificationPreferences.CustomThresholds = [];
    });
    var emptyTracker = new UsageAlertTracker();
    var customReset = DateTimeOffset.UtcNow.AddHours(3);
    Check(emptyTracker.Evaluate(customAlertStore, customAlertAccount, new UsageSnapshot("Max", [new("Session", 95, ResetsAt: customReset), new("Weekly", 95, ResetsAt: customReset.AddDays(3))]), DateTimeOffset.UtcNow).Count == 0,
        "Empty Milestone Set Must Emit No Low-Usage Alerts");

    // Per-window filtering and custom threshold firing.
    customAlertStore.Edit(s =>
    {
        s.Notifications = true;
        s.ResetNotifications = true;
        s.NotificationPreferences.SessionWindow = false;
        s.NotificationPreferences.WeeklyWindow = true;
        s.NotificationPreferences.BuiltInThresholds = [20];
        s.NotificationPreferences.CustomThresholds = [65];
    });
    var reloadedCustomPrefs = new AccountStore(customAlertDir).State.NotificationPreferences;
    Check(!reloadedCustomPrefs.SessionWindow && reloadedCustomPrefs.WeeklyWindow
        && reloadedCustomPrefs.BuiltInThresholds.SequenceEqual([20])
        && reloadedCustomPrefs.CustomThresholds.SequenceEqual([65]),
        "NotificationPreferences Must Persist Across AccountStore Restarts");
    var windowTracker = new UsageAlertTracker();
    var windowAlerts = windowTracker.Evaluate(customAlertStore, customAlertAccount, new UsageSnapshot("Max", [new("Session", 35, ResetsAt: customReset), new("Weekly", 35, ResetsAt: customReset.AddDays(3))]), DateTimeOffset.UtcNow);
    Check(windowAlerts.Count == 1 && windowAlerts[0].Body.StartsWith("Weekly: 65% left", StringComparison.Ordinal),
        $"SessionWindow=false Must Suppress 5h Low-Usage Alert While Weekly Custom 65% Fires, Got: {string.Join(" | ", windowAlerts.Select(a => a.Body))}");
    // Flip window toggles: SessionWindow=true, WeeklyWindow=false.
    customAlertStore.Edit(s =>
    {
        s.NotificationPreferences.SessionWindow = true;
        s.NotificationPreferences.WeeklyWindow = false;
    });
    var windowTracker2 = new UsageAlertTracker();
    var sessionOnlyAlerts = windowTracker2.Evaluate(customAlertStore, customAlertAccount, new UsageSnapshot("Max", [new("Session", 35, ResetsAt: customReset), new("Weekly", 35, ResetsAt: customReset.AddDays(3))]), DateTimeOffset.UtcNow);
    Check(sessionOnlyAlerts.Count == 1 && sessionOnlyAlerts[0].Body == "Session: 65% left",
        $"WeeklyWindow=false Must Suppress Weekly Low-Usage Alert While 5h Custom 65% Fires, Got: {string.Join(" | ", sessionOnlyAlerts.Select(a => a.Body))}");
    // Reset notifications must still fire even when SessionWindow=false.
    customAlertStore.Edit(s => s.NotificationPreferences.SessionWindow = false);
    var resetWithWindowOff = new UsageAlertTracker();
    Check(resetWithWindowOff.Evaluate(customAlertStore, customAlertAccount, new UsageSnapshot("Max", [new("Session", 100, ResetsAt: customReset)]), DateTimeOffset.UtcNow).Count == 0,
        "Depletion With SessionWindow=false Must Suppress Low-Usage Alert");
    var resetStillFires = resetWithWindowOff.Evaluate(customAlertStore, customAlertAccount, new UsageSnapshot("Max", [new("Session", 0, ResetsAt: customReset)]), DateTimeOffset.UtcNow);
    Check(resetStillFires.Count == 1 && resetStillFires[0].Severity == UsageAlertSeverity.Success,
        "Reset Notifications Must Still Fire When Low-Usage SessionWindow Is Disabled");

    // Invalid threshold rejection in AccountStore.Validate.
    foreach (var (name, mutate) in new (string, Action<AppState>)[]
    {
        ("Invalid Built-In Threshold", s => s.NotificationPreferences.BuiltInThresholds = [15]),
        ("Duplicate Built-In Threshold", s => s.NotificationPreferences.BuiltInThresholds = [10, 10]),
        ("Custom Threshold Below 1", s => s.NotificationPreferences.CustomThresholds = [0]),
        ("Custom Threshold Above 99", s => s.NotificationPreferences.CustomThresholds = [100]),
        ("Duplicate Custom Threshold", s => s.NotificationPreferences.CustomThresholds = [25, 25]),
        ("Null NotificationPreferences", s => s.NotificationPreferences = null!)
    })
    {
        try
        {
            customAlertStore.Edit(mutate);
            throw new Exception($"Invalid NotificationPreferences Accepted: {name}");
        }
        catch (InvalidDataException) { }
    }

    // Duration formatter: months as "mo", roll into years, drop zero trailing units.
    var fmtStart = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddHours(4)) == "4h", "Duration Drops Zero Trailing Minutes");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddHours(4).AddMinutes(12)) == "4h 12m", "Duration Shows Hours And Minutes");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddDays(3)) == "3d", "Duration Drops Zero Trailing Hours");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddMonths(3).AddDays(17)) == "3mo 17d", "Duration Shows Calendar Months As mo");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddYears(1).AddMonths(2)) == "1y 2mo", "Duration Rolls Into Years");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart.AddYears(1)) == "1y", "Duration Drops Zero Trailing Months");
    Check(MetricPresentation.FormatDuration(fmtStart, fmtStart) is null, "Duration Returns Null For Non-Positive Span");

    // Quota reset notifications: opt-in toggle default, depleted-to-restored, reset shift, jitter suppression, deduplication, hidden metrics, and privacy masking.
    var resetStoreDir = Path.Combine(directory, "reset-alerts");
    var resetStore = new AccountStore(resetStoreDir);
    Check(!resetStore.State.ResetNotifications, "ResetNotifications Must Default To False");
    var resetProfile = new Account(Guid.NewGuid(), ProviderKind.Codex, "Work Codex", new Credential("token-reset"));
    resetStore.Add(resetProfile);
    resetStore.Edit(s => { s.Notifications = false; s.ResetNotifications = true; s.Display.Language = AppLanguage.En; });
    Check(new AccountStore(resetStoreDir).State.ResetNotifications, "ResetNotifications Must Persist Across Restarts");
    var resetTracker = new UsageAlertTracker();
    var resetWin1 = DateTimeOffset.UtcNow.AddHours(4);
    var resetWin2 = resetWin1.AddHours(5);
    // First-ever reading (even at 0% used) must never emit a reset alert.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "First-Ever Reading Must Never Emit Reset Alert");
    // Usage drops to 100% used (0% left), then restores to 100% left -> emits non-critical reset alert even with Notifications=false.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 100, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "Depletion Must Not Emit Reset Alert");
    var restoredAlerts = resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow);
    Check(restoredAlerts.Count == 1 && !restoredAlerts[0].Critical && restoredAlerts[0].Severity == UsageAlertSeverity.Success && restoredAlerts[0].Title == "ChatGPT · Work Codex" && restoredAlerts[0].Body == "Session reset · 100% left", "Depleted-To-Restored Transition Must Emit Success Reset Alert");
    // Repeated poll in same window must deduplicate.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "Repeated Poll After Restore Must Deduplicate");
    // Jitter under 5 minutes with higher remaining quota (not depleted) must remain suppressed.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 60, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "Usage Drop Must Not Emit Reset Alert");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 20, ResetsAt: resetWin1.AddMinutes(3))]), DateTimeOffset.UtcNow).Count == 0, "Reset Jitter Under 5 Minutes Must Not Emit Reset Alert");
    // Backward shift (>5 minutes) or pre-expiry sliding forward shift with higher remaining quota must NOT emit a reset alert.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 10, ResetsAt: resetWin1.AddMinutes(-15))]), DateTimeOffset.UtcNow).Count == 0, "Backward Reset Shift Must Not Emit Reset Alert");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 60, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "Resetting Baseline Before Pre-Expiry Shift Must Not Emit");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 10, ResetsAt: resetWin2)]), DateTimeOffset.UtcNow).Count == 0, "Pre-Expiry Sliding Forward Shift Must Not Emit Reset Alert");
    // Reset baseline back to resetWin1 and advance clock past prior.ResetAt to verify genuine post-expiry rollover.
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 60, ResetsAt: resetWin1)]), DateTimeOffset.UtcNow).Count == 0, "Baseline For Post-Expiry Rollover Must Not Emit");
    // Confirmed post-expiry reset shift (>5 minutes) with higher remaining quota emits once and respects HideAccountNames.
    resetStore.Edit(s => s.Display.HideAccountNames = true);
    var afterResetWin1 = resetWin1.AddMinutes(1);
    var shiftAlerts = resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin2)]), afterResetWin1);
    Check(shiftAlerts.Count == 1 && !shiftAlerts[0].Critical && shiftAlerts[0].Title == "ChatGPT · Account 1" && shiftAlerts[0].Body == "Session reset · 100% left", "Confirmed Reset Shift Must Emit Privacy-Masked Reset Alert");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin2)]), afterResetWin1.AddMinutes(1)).Count == 0, "Repeated Poll In New Reset Window Must Deduplicate");
    // Hidden metric and opt-in toggle disabled must suppress reset alerts.
    resetStore.Edit(s => s.Hidden.Add(AccountStore.MetricKey(resetProfile.Id, "Session")));
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 100, ResetsAt: resetWin2)]), DateTimeOffset.UtcNow).Count == 0, "Hidden Metric Depletion Must Not Emit");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin2.AddHours(5))]), DateTimeOffset.UtcNow).Count == 0, "Hidden Metric Reset Must Be Suppressed");
    resetStore.Edit(s => { s.Hidden.Clear(); s.ResetNotifications = false; });
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 100, ResetsAt: resetWin2.AddHours(5))]), DateTimeOffset.UtcNow).Count == 0, "Opt-Out Depletion Must Not Emit");
    Check(resetTracker.Evaluate(resetStore, resetProfile, new UsageSnapshot("Pro", [new("Session", 0, ResetsAt: resetWin2.AddHours(10))]), DateTimeOffset.UtcNow).Count == 0, "Disabled ResetNotifications Must Suppress Reset Alert");

    // Unused-quota pre-reset alerts: opt-in default, persistence, legacy accounts.dat compatibility, launch priming,
    // 24h/1h staged alerts, <=50% suppression, session/usd/unknown exclusion, deduplication, 5m jitter, rollover re-arming,
    // hidden-metric and paused-account suppression, and HideAccountNames masking.
    var unusedStoreDir = Path.Combine(directory, "unused-quota-alerts");
    var unusedStore = new AccountStore(unusedStoreDir);
    Check(!unusedStore.State.UnusedQuotaAlerts, "UnusedQuotaAlerts Must Default To False");
    var unusedProfile = new Account(Guid.NewGuid(), ProviderKind.Claude, "Work Claude", new Credential("token-unused"));
    unusedStore.Add(unusedProfile);
    unusedStore.Edit(s => { s.Notifications = false; s.ResetNotifications = false; s.UnusedQuotaAlerts = true; s.Display.Language = AppLanguage.En; });
    Check(new AccountStore(unusedStoreDir).State.UnusedQuotaAlerts, "UnusedQuotaAlerts Must Persist Across Restarts");

    // Legacy accounts.dat without UnusedQuotaAlerts property must deserialize cleanly with UnusedQuotaAlerts == false.
    var legacyUnusedDir = Path.Combine(directory, "unused-quota-legacy");
    Directory.CreateDirectory(legacyUnusedDir);
    var protectedBytes = File.ReadAllBytes(Path.Combine(unusedStoreDir, "accounts.dat"));
    var legacyNode = JsonNode.Parse(ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser))!.AsObject();
    legacyNode.Remove("UnusedQuotaAlerts");
    File.WriteAllBytes(Path.Combine(legacyUnusedDir, "accounts.dat"),
        ProtectedData.Protect(Encoding.UTF8.GetBytes(legacyNode.ToJsonString()), null, DataProtectionScope.CurrentUser));
    Check(!new AccountStore(legacyUnusedDir).State.UnusedQuotaAlerts, "Legacy accounts.dat Without UnusedQuotaAlerts Must Upgrade With Default False");

    var unusedBase = DateTimeOffset.Parse("2026-04-01T12:00:00Z");
    var unusedReset1 = unusedBase.AddDays(3);
    // Launch priming inside the 24h window must NOT emit an alert on the first observation, nor on a repeat poll in the same stage,
    // but must still emit LastCall when entering <=1h.
    var primedTracker = new UsageAlertTracker();
    Check(primedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 20, ResetsAt: unusedReset1)]), unusedReset1.AddHours(-12)).Count == 0,
        "First Observation Inside 24h Window Must Prime Without Emitting");
    Check(primedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 20, ResetsAt: unusedReset1)]), unusedReset1.AddHours(-10)).Count == 0,
        "Subsequent Poll In Primed 24h Stage Must Not Emit");
    var primedLastCall = primedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 20, ResetsAt: unusedReset1)]), unusedReset1.AddMinutes(-45));
    Check(primedLastCall.Count == 1 && primedLastCall[0].Severity == UsageAlertSeverity.Warning && !primedLastCall[0].Critical
        && primedLastCall[0].Title == "Claude · Work Claude" && primedLastCall[0].Body == "Weekly resets in 45m · 80% left",
        $"Primed Tracker Must Emit LastCall At <=1h, Got: {(primedLastCall.Count > 0 ? primedLastCall[0].Body : "<none>")}");

    // Full cycle: prime outside 24h -> 24h EarlyWarning -> dedupe -> 5m jitter -> 1h LastCall -> dedupe -> rollover re-arming.
    var unusedTracker = new UsageAlertTracker();
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1)]), unusedBase).Count == 0,
        "Outside 24h Window Must Prime Silently");
    var earlyAlerts = unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1)]), unusedReset1.AddHours(-23));
    Check(earlyAlerts.Count == 1 && earlyAlerts[0].Severity == UsageAlertSeverity.Warning && earlyAlerts[0].Title == "Claude · Work Claude"
        && earlyAlerts[0].Body == "Weekly resets in 23h · 75% left",
        $"24h Unused Quota Alert Mismatch: {(earlyAlerts.Count > 0 ? earlyAlerts[0].Body : "<none>")}");
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1)]), unusedReset1.AddHours(-12)).Count == 0,
        "Same-Cycle EarlyWarning Poll Must Deduplicate");
    // 5-minute jitter tolerance: shifting ResetsAt by <=5m must not re-arm or duplicate.
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1.AddMinutes(4))]), unusedReset1.AddHours(-11)).Count == 0,
        "Pre-Expiry 4-Minute Jitter Must Not Re-Arm EarlyWarning");
    var lastCallAlerts = unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1.AddMinutes(4))]), unusedReset1.AddMinutes(-26));
    Check(lastCallAlerts.Count == 1 && lastCallAlerts[0].Severity == UsageAlertSeverity.Warning && lastCallAlerts[0].Body == "Weekly resets in 30m · 75% left",
        $"1h LastCall Alert Mismatch: {(lastCallAlerts.Count > 0 ? lastCallAlerts[0].Body : "<none>")}");
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 25, ResetsAt: unusedReset1.AddMinutes(4))]), unusedReset1.AddMinutes(-10)).Count == 0,
        "Same-Cycle LastCall Poll Must Deduplicate");
    // Post-expiry <=5m jitter must NOT re-arm; real rollover (>5m after prior reset passes) MUST re-arm.
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 10, ResetsAt: unusedReset1.AddMinutes(8))]), unusedReset1.AddMinutes(5)).Count == 0,
        "Post-Expiry <=5m Jitter Must Not Re-Arm Unused Quota Stage");
    var unusedReset2 = unusedReset1.AddDays(7);
    Check(unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 10, ResetsAt: unusedReset2)]), unusedReset1.AddMinutes(10)).Count == 0,
        "Rollover Outside 24h Must Re-Arm Silently");
    unusedStore.Edit(s => s.Display.HideAccountNames = true);
    var rearmedAlerts = unusedTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Weekly", 10, ResetsAt: unusedReset2)]), unusedReset2.AddHours(-20));
    Check(rearmedAlerts.Count == 1 && rearmedAlerts[0].Title == "Claude · Account 1" && rearmedAlerts[0].Body == "Weekly resets in 20h · 90% left",
        $"Re-Armed Rollover Must Emit Privacy-Masked Alert, Got: {(rearmedAlerts.Count > 0 ? $"{rearmedAlerts[0].Title} | {rearmedAlerts[0].Body}" : "<none>")}");
    unusedStore.Edit(s => s.Display.HideAccountNames = false);

    // <=50% remaining suppression (50% exact and 40% remaining), plus exclusion of Session/5h/unknown/missing-reset/usd/text metrics,
    // and inclusion of other multi-day windows (Monthly, Sonnet, Spark Weekly).
    var filterTracker = new UsageAlertTracker();
    var filterReset = unusedBase.AddDays(5);
    Metric[] mixedMetrics =
    [
        new("Weekly", 50, ResetsAt: filterReset),                    // exactly 50% remaining -> suppressed
        new("Gemini", 60, ResetsAt: filterReset),                    // 40% remaining -> suppressed
        new("Session", 10, ResetsAt: filterReset),                   // 5h session -> excluded
        new("Gemini 5h", 10, ResetsAt: filterReset),                 // 5h session -> excluded
        new("Claude 5h", 10, ResetsAt: filterReset),                 // 5h session -> excluded
        new("Daily", 10, ResetsAt: filterReset),                     // unknown window -> excluded
        new("Monthly", 10, ResetsAt: null),                          // missing reset -> excluded
        new("Claude Weekly", 10, Limit: 100, Unit: "usd", ResetsAt: filterReset), // usd balance -> excluded
        new("Spark Weekly", 10, ResetsAt: filterReset, Text: "OK"),  // text metric -> excluded
        new("Sonnet", 20, ResetsAt: filterReset)                     // eligible multi-day -> fires
    ];
    Check(filterTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", mixedMetrics), unusedBase).Count == 0, "Mixed Metrics Must Prime Silently");
    var filteredAlerts = filterTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", mixedMetrics), filterReset.AddHours(-18));
    Check(filteredAlerts.Count == 1 && filteredAlerts[0].Body == "Sonnet resets in 18h · 80% left",
        $"Only Eligible Multi-Day >50% Percent Metric Must Fire, Got {filteredAlerts.Count}: {(filteredAlerts.Count > 0 ? filteredAlerts[0].Body : "<none>")}");

    // Hidden metric, paused account, and opt-out suppression.
    var suppressTracker = new UsageAlertTracker();
    var suppressReset = unusedBase.AddDays(4);
    Check(suppressTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Monthly", 10, ResetsAt: suppressReset)]), unusedBase).Count == 0, "Suppress Test Prime");
    unusedStore.Edit(s => s.Hidden.Add(AccountStore.MetricKey(unusedProfile.Id, "Monthly")));
    Check(suppressTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Monthly", 10, ResetsAt: suppressReset)]), suppressReset.AddHours(-12)).Count == 0,
        "Hidden Metric Must Suppress Unused Quota Alert");
    unusedStore.Edit(s => s.Hidden.Clear());
    unusedStore.SetEnabled(unusedProfile.Id, false);
    Check(suppressTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Monthly", 10, ResetsAt: suppressReset)]), suppressReset.AddMinutes(-30)).Count == 0,
        "Paused Account Must Suppress Unused Quota Alert");
    unusedStore.SetEnabled(unusedProfile.Id, true);
    unusedStore.Edit(s => s.UnusedQuotaAlerts = false);
    Check(suppressTracker.Evaluate(unusedStore, unusedProfile, new UsageSnapshot("Max", [new("Monthly", 10, ResetsAt: suppressReset)]), suppressReset.AddMinutes(-20)).Count == 0,
        "Disabled UnusedQuotaAlerts Must Suppress Unused Quota Alert");

    // Credential-expiry alerts: opt-in default, persistence, legacy accounts.dat compatibility, privacy-safe copy
    // (OAuth and API key), deduplication, recovery reset on fresh snapshot, and ForgetAccount reset.
    var expiryStoreDir = Path.Combine(directory, "credential-expiry-alerts");
    var expiryStore = new AccountStore(expiryStoreDir);
    Check(!expiryStore.State.CredentialExpiryAlerts, "CredentialExpiryAlerts Must Default To False");
    var oauthAccount = new Account(Guid.NewGuid(), ProviderKind.Claude, "alice@secret-corp.example", new Credential("sk-secret-oauth-token"));
    var apiKeyAccount = new Account(Guid.NewGuid(), ProviderKind.OpenRouter, "billing@secret-corp.example", new Credential("sk-or-secret-api-key"));
    expiryStore.Add(oauthAccount);
    expiryStore.Add(apiKeyAccount);
    var expiryTracker = new UsageAlertTracker();
    Check(expiryTracker.EvaluateCredentialExpiry(expiryStore, oauthAccount) is null,
        "Disabled CredentialExpiryAlerts Must Suppress Alert Without Consuming Episode");
    expiryStore.Edit(s => { s.CredentialExpiryAlerts = true; s.Display.Language = AppLanguage.En; });
    Check(new AccountStore(expiryStoreDir).State.CredentialExpiryAlerts, "CredentialExpiryAlerts Must Persist Across Restarts");

    var legacyExpiryDir = Path.Combine(directory, "credential-expiry-legacy");
    Directory.CreateDirectory(legacyExpiryDir);
    var expiryProtectedBytes = File.ReadAllBytes(Path.Combine(expiryStoreDir, "accounts.dat"));
    var legacyExpiryNode = JsonNode.Parse(ProtectedData.Unprotect(expiryProtectedBytes, null, DataProtectionScope.CurrentUser))!.AsObject();
    legacyExpiryNode.Remove("CredentialExpiryAlerts");
    File.WriteAllBytes(Path.Combine(legacyExpiryDir, "accounts.dat"),
        ProtectedData.Protect(Encoding.UTF8.GetBytes(legacyExpiryNode.ToJsonString()), null, DataProtectionScope.CurrentUser));
    Check(!new AccountStore(legacyExpiryDir).State.CredentialExpiryAlerts,
        "Legacy accounts.dat Without CredentialExpiryAlerts Must Upgrade With Default False");

    var oauthAlert = expiryTracker.EvaluateCredentialExpiry(expiryStore, oauthAccount);
    Check(oauthAlert is not null && oauthAlert.Severity == UsageAlertSeverity.Warning && !oauthAlert.Critical
        && oauthAlert.Title == "Claude"
        && oauthAlert.Body == "Your sign-in has expired. Sign in again in OpenUsage."
        && !oauthAlert.Title.Contains("alice", StringComparison.OrdinalIgnoreCase)
        && !oauthAlert.Body.Contains("alice", StringComparison.OrdinalIgnoreCase)
        && !oauthAlert.Body.Contains("sk-secret", StringComparison.OrdinalIgnoreCase),
        $"OAuth Credential Expiry Alert Must Be Privacy-Safe, Got: {oauthAlert?.Title} | {oauthAlert?.Body}");
    Check(expiryTracker.EvaluateCredentialExpiry(expiryStore, oauthAccount) is null,
        "Repeated Credential Expiry Failure In Same Episode Must Deduplicate");

    var apiKeyAlert = expiryTracker.EvaluateCredentialExpiry(expiryStore, apiKeyAccount);
    Check(apiKeyAlert is not null && apiKeyAlert.Severity == UsageAlertSeverity.Warning
        && apiKeyAlert.Title == "OpenRouter"
        && apiKeyAlert.Body == "Your API key was rejected. Update your API key in OpenUsage."
        && !apiKeyAlert.Title.Contains("billing", StringComparison.OrdinalIgnoreCase)
        && !apiKeyAlert.Body.Contains("sk-or", StringComparison.OrdinalIgnoreCase),
        $"API Key Credential Expiry Alert Must Be Privacy-Safe, Got: {apiKeyAlert?.Title} | {apiKeyAlert?.Body}");
    Check(expiryTracker.EvaluateCredentialExpiry(expiryStore, apiKeyAccount) is null,
        "Repeated API Key Expiry Failure In Same Episode Must Deduplicate");

    // Fresh snapshot clears the episode so a subsequent failure alerts again.
    _ = expiryTracker.Evaluate(expiryStore, oauthAccount, new UsageSnapshot("Max", [new("Session", 10, ResetsAt: DateTimeOffset.UtcNow.AddHours(4))]), DateTimeOffset.UtcNow);
    Check(expiryTracker.EvaluateCredentialExpiry(expiryStore, oauthAccount) is not null,
        "Fresh Snapshot Must Clear Credential Expiry Episode");
    // ForgetAccount clears episode state on removal.
    expiryTracker.ForgetAccount(apiKeyAccount.Id);
    Check(expiryTracker.EvaluateCredentialExpiry(expiryStore, apiKeyAccount) is not null,
        "ForgetAccount Must Clear Credential Expiry Episode");
    store.Edit(s => s.Hidden.Add(AccountStore.MetricKey(a.Id, "Weekly")));
    store.Remove(a.Id);
    Check(!store.State.Hidden.Any(), "Removing An Account Must Clear Its Layout Settings");
    var oldCount = store.State.Accounts.Count;
    try { store.Add(c); throw new Exception("Duplicate Account Accepted"); } catch (InvalidDataException) { }
    Check(store.State.Accounts.Count == oldCount, "Failed Saves Must Not Mutate State");
    var until = DateTimeOffset.UtcNow.AddHours(1);
    store.Edit(s => s.RetryAfter[c.Id] = until);
    Check(new AccountStore(directory).State.RetryAfter[c.Id] == until, "Rate Limit Wait Must Survive Relaunch");
    Check(!AccountStore.ValidSecret("secret\r\nInjected: value"), "Reject Header Injection");
    var rotated = new Credential("rotated-access", "rotated-refresh");
    store.Replace(c with { Credential = rotated });
    store.Rename(c.Id, "New Name");
    Check(store.State.Accounts.First(x => x.Id == c.Id).Credential.RefreshToken == "rotated-refresh", "Rename Must Preserve Concurrently Rotated Credentials");
    Check(JsonNode.Parse("true").Number() is null, "Booleans Are Not Numbers");
    Check(JsonValue.Create(42).Number() == 42, "CLR Integer JSON Values Are Numbers");
    var now = DateTimeOffset.UtcNow;
    var expiring = new Credential("access", "refresh", now.AddDays(6));
    Check(ProviderLogin.NeedsRefresh(ProviderKind.Cursor, expiring, now), "Cursor Must Renew Before A Week-Long Sleep");
    Check(!ProviderLogin.NeedsRefresh(ProviderKind.Codex, expiring, now), "Other Providers Must Keep Their Existing Renewal Margin");
    Check(!ProviderLogin.NeedsRefresh(ProviderKind.Cursor, expiring with { ExpiresAt = now.AddDays(8) }, now), "Cursor Must Not Renew Too Early");
    Check(ProviderLogin.NeedsRefresh(ProviderKind.Codex, expiring with { ExpiresAt = now.AddMinutes(4) }, now), "Normal Five-Minute Renewal Margin");
    Check(!ProviderLogin.NeedsRefresh(ProviderKind.Amp, expiring with { ExpiresAt = now.AddMinutes(5) }, now), "Fresh Five-Minute Amp Token Must Not Renew Immediately");
    Check(!ProviderLogin.NeedsRefresh(ProviderKind.Amp, expiring with { ExpiresAt = now.AddMinutes(2) }, now), "Amp Token Above One-Minute Lead Time Must Not Renew");
    Check(ProviderLogin.NeedsRefresh(ProviderKind.Amp, expiring with { ExpiresAt = now.AddMinutes(1) }, now), "Amp Token At One-Minute Lead Time Must Renew");
    Check(ProviderLogin.NeedsRefresh(ProviderKind.Amp, expiring with { ExpiresAt = now.AddSeconds(30) }, now), "Amp Token Below One-Minute Lead Time Must Renew");
    Check(JsonNode.Parse("\"NaN\"").Number() is null, "Reject Nonfinite Values");
    Check(new Metric("Usage", 25, 100, "usd").Percent == 25, "Dollar Utilization");
    var legacy = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = 1,
        Accounts = store.State.Accounts,
        Pins = store.State.Pins,
        Hidden = store.State.Hidden,
        MetricOrder = store.State.MetricOrder,
        RetryAfter = store.State.RetryAfter,
        Notifications = store.State.Notifications
    });
    File.WriteAllBytes(Path.Combine(directory, "accounts.dat"), ProtectedData.Protect(legacy, null, DataProtectionScope.CurrentUser));
    var upgraded = new AccountStore(directory);
    Check(upgraded.State.Display.IsValid && upgraded.State.Display.RefreshInterval == RefreshInterval.Adaptive && !upgraded.State.ResetNotifications && upgraded.State.Accounts.Count == store.State.Accounts.Count, "Existing Account Files Must Acquire Display And ResetNotifications Defaults Without Losing Accounts");
    Check(upgraded.State.NotificationPreferences.IsValid
        && upgraded.State.NotificationPreferences.SessionWindow
        && upgraded.State.NotificationPreferences.WeeklyWindow
        && upgraded.State.NotificationPreferences.BuiltInThresholds.SequenceEqual(NotificationPreferences.DefaultBuiltInThresholds)
        && upgraded.State.NotificationPreferences.CustomThresholds.Count == 0,
        "Legacy Account Files Must Acquire Default NotificationPreferences With Both Windows And 10-50 Milestones");
    Check(upgraded.State.Accounts.First(x => x.Id == c.Id).Credential.RefreshToken == "rotated-refresh", "Display Upgrade Must Preserve Saved Tokens");
    var legacyWithDisplay = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = 1,
        Accounts = store.State.Accounts,
        Pins = store.State.Pins,
        Hidden = store.State.Hidden,
        MetricOrder = store.State.MetricOrder,
        RetryAfter = store.State.RetryAfter,
        Notifications = store.State.Notifications,
        Display = new { Theme = ColorTheme.Dark, TextSize = 110 }
    });
    File.WriteAllBytes(Path.Combine(directory, "accounts.dat"), ProtectedData.Protect(legacyWithDisplay, null, DataProtectionScope.CurrentUser));
    var upgradedDisplay = new AccountStore(directory);
    Check(upgradedDisplay.State.Display.IsValid && upgradedDisplay.State.Display.RefreshInterval == RefreshInterval.Adaptive && upgradedDisplay.State.Display.Theme == ColorTheme.Dark && upgradedDisplay.State.Display.IsDefaultGlobalShortcut, "Existing Account Files Without RefreshInterval Or GlobalShortcut Must Acquire Defaults");
    var legacyWithFixedInterval = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = 1,
        Accounts = store.State.Accounts,
        Pins = store.State.Pins,
        Hidden = store.State.Hidden,
        MetricOrder = store.State.MetricOrder,
        RetryAfter = store.State.RetryAfter,
        Notifications = store.State.Notifications,
        Display = new { Theme = ColorTheme.Dark, TextSize = 110, RefreshInterval = RefreshInterval.FiveMinutes }
    });
    File.WriteAllBytes(Path.Combine(directory, "accounts.dat"), ProtectedData.Protect(legacyWithFixedInterval, null, DataProtectionScope.CurrentUser));
    var preservedFixed = new AccountStore(directory);
    Check(preservedFixed.State.Display.IsValid && preservedFixed.State.Display.RefreshInterval == RefreshInterval.FiveMinutes, "Existing Account Files With Explicit Fixed RefreshInterval Must Preserve It");
    File.WriteAllBytes(Path.Combine(directory, "accounts.dat"), [1, 2, 3]);
    try { _ = new AccountStore(directory); throw new Exception("Corruption Silently Accepted"); } catch (CryptographicException) { }

    var concurrentDir = Path.Combine(directory, "concurrent");
    Directory.CreateDirectory(concurrentDir);
    var concurrentStore = new AccountStore(concurrentDir);
    var weeklyAccount = new Account(Guid.NewGuid(), ProviderKind.Codex, "Weekly Worker", new Credential("weekly-token"));
    var replaceAccountA = new Account(Guid.NewGuid(), ProviderKind.Claude, "Replace A", new Credential("replace-a-0"));
    var replaceAccountB = new Account(Guid.NewGuid(), ProviderKind.Cursor, "Replace B", new Credential("replace-b-0"));
    var removedAccount = new Account(Guid.NewGuid(), ProviderKind.Codex, "Removed Worker", new Credential("removed-token"));
    concurrentStore.Add(weeklyAccount);
    concurrentStore.Add(replaceAccountA);
    concurrentStore.Add(replaceAccountB);
    concurrentStore.Add(removedAccount);
    concurrentStore.Remove(removedAccount.Id);

    var weekStart = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    var weekReset = weekStart.AddDays(7);
    const int editWorkers = 4;
    const int editsPerWorker = 15;
    const int weeklySamples = 20;
    const int replaceIterations = 20;
    using var startGate = new ManualResetEventSlim(false);
    var concurrentTasks = new List<Task>();

    for (var worker = 0; worker < editWorkers; worker++)
    {
        var workerId = worker;
        concurrentTasks.Add(Task.Run(() =>
        {
            startGate.Wait();
            for (var i = 0; i < editsPerWorker; i++)
            {
                var key = $"concurrent-{workerId}/{i}";
                concurrentStore.Edit(s => s.Hidden.Add(key));
            }
        }));
    }

    concurrentTasks.Add(Task.Run(() =>
    {
        startGate.Wait();
        for (var i = 0; i < weeklySamples; i++)
        {
            var sampleTime = weekStart.AddHours(i * 6);
            var snapshot = new UsageSnapshot("Pro", [new("Weekly", i * 4, ResetsAt: weekReset)]);
            concurrentStore.RecordWeeklyBatch([(weeklyAccount, snapshot, sampleTime)]);
        }
    }));

    concurrentTasks.Add(Task.Run(() =>
    {
        startGate.Wait();
        for (var i = 1; i <= replaceIterations; i++)
            concurrentStore.Replace(replaceAccountA with { Credential = new Credential($"replace-a-{i}") });
    }));

    concurrentTasks.Add(Task.Run(() =>
    {
        startGate.Wait();
        for (var i = 1; i <= replaceIterations; i++)
            concurrentStore.Replace(replaceAccountB with { Credential = new Credential($"replace-b-{i}") });
    }));

    concurrentTasks.Add(Task.Run(() =>
    {
        startGate.Wait();
        var snapshot = new UsageSnapshot("Pro", [new("Weekly", 50, ResetsAt: weekReset)]);
        for (var i = 0; i < 10; i++)
            concurrentStore.RecordWeeklyBatch([(removedAccount, snapshot, weekStart.AddHours(i * 6))]);
    }));

    startGate.Set();
    Task.WhenAll(concurrentTasks).GetAwaiter().GetResult();

    var metricSnapshot = new UsageSnapshot("Pro", [new("Session", 10), new("Weekly", 20), new("Sonnet", 30)]);
    concurrentStore.MoveMetric(weeklyAccount, metricSnapshot, "Sonnet", -1);
    Check(Directory.GetFiles(concurrentDir, "*.tmp").Length == 0, "Concurrent Edits Must Not Leave Temporary Files Behind");

    var reloadedConcurrent = new AccountStore(concurrentDir);
    for (var worker = 0; worker < editWorkers; worker++)
        for (var i = 0; i < editsPerWorker; i++)
            Check(reloadedConcurrent.State.Hidden.Contains($"concurrent-{worker}/{i}"), $"Concurrent Edit Lost Key concurrent-{worker}/{i}");
    Check(reloadedConcurrent.State.History.TryGetValue(weeklyAccount.Id, out var recordedWeekly) && recordedWeekly.Count == weeklySamples,
        $"Concurrent RecordWeeklyBatch Must Retain All {weeklySamples} Samples");
    Check(!reloadedConcurrent.State.History.ContainsKey(removedAccount.Id), "RecordWeeklyBatch Must Not Re-Add History For Removed Accounts");
    Check(reloadedConcurrent.State.Accounts.First(x => x.Id == replaceAccountA.Id).Credential.AccessToken == $"replace-a-{replaceIterations}",
        "Concurrent Replace Must Retain Final Account A Credential");
    Check(reloadedConcurrent.State.Accounts.First(x => x.Id == replaceAccountB.Id).Credential.AccessToken == $"replace-b-{replaceIterations}",
        "Concurrent Replace Must Retain Final Account B Credential");
    Check(reloadedConcurrent.Ordered(weeklyAccount, metricSnapshot).Select(m => m.Label).SequenceEqual(new[] { "Session", "Sonnet", "Weekly" }),
        "MoveMetric Must Persist Updated Metric Order");

    if (args.Length == 2 && args[0] == "--window") { UiChecks.WindowSmoke(directory, args[1]); return; }
    LoginChecks.Run();
    Check(WindowsIntegration.IsStartupApproved(null) && WindowsIntegration.IsStartupApproved([2, 0, 0]) && !WindowsIntegration.IsStartupApproved([3, 0, 0]) && !WindowsIntegration.IsStartupApproved([7]), "Launch At Sign-In Must Report Off When Disabled In Windows Startup Apps");
    // U1.1: Refuse sending credentials over insecure/invalid URLs before making any HTTP call.
    var rejectedInsecure = false;
    var insecureHandlerCalled = false;
    using (var guardApi = new Api(new LambdaHandler(_ => { insecureHandlerCalled = true; return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("{}") }; })))
    {
        try { guardApi.GetAsync("http://api.example.com/usage", token: "secret-token").GetAwaiter().GetResult(); }
        catch (ProviderException) { rejectedInsecure = true; }
        Check(rejectedInsecure && !insecureHandlerCalled, "Api Must Reject Non-Loopback HTTP Credential URL Without Sending Request");
        Api.ValidateCredentialUrl("https://api.anthropic.com/usage");
        Api.ValidateCredentialUrl("http://127.0.0.1:12345/callback");
        var badUrlRejected = false;
        try { Api.ValidateCredentialUrl("not-a-url"); } catch (ProviderException) { badUrlRejected = true; }
        Check(badUrlRejected, "Api.ValidateCredentialUrl Must Reject Invalid URLs");
    }

    // U1.2: Offline errors retry inside the same refresh without flashing an account error on transient drop.
    Check(AccountRefreshCoordinator.IsOfflineError(new HttpRequestException(HttpRequestError.NameResolutionError, "dns")), "DNS Error Must Be Classified As Offline");
    Check(AccountRefreshCoordinator.IsOfflineError(new HttpRequestException(HttpRequestError.ConnectionError, "conn")), "Connection Error Must Be Classified As Offline");
    Check(!AccountRefreshCoordinator.IsOfflineError(new ProviderException("denied", 403)), "HTTP 403 Must Not Be Classified As Offline");
    {
        var offlineDir = Path.Combine(directory, "offline-retry");
        var offlineStore = new AccountStore(offlineDir);
        var offlineAcct = new Account(Guid.NewGuid(), ProviderKind.Ollama, "Offline Test", new Credential("key-offline"));
        offlineStore.Add(offlineAcct);
        var attempts = 0;
        using var offlineApi = new Api(new LambdaHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/balance")
            {
                attempts++;
                if (attempts == 1) throw new HttpRequestException(HttpRequestError.NameResolutionError, "offline");
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"included":{"session":{"remaining_percent":80}}}""") };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"plan":"pro"}""") };
        }));
        var statusesMap = new System.Collections.Concurrent.ConcurrentDictionary<Guid, AccountStatus>();
        using var lifetimeCts = new CancellationTokenSource();
        var coord = new AccountRefreshCoordinator(offlineStore, new UsageService(offlineApi), new ProviderLogin(offlineApi),
            statusesMap, lifetimeCts.Token, (_, _) => { }, () => { }, offlineRetryDelay: TimeSpan.FromMilliseconds(5));
        coord.RefreshAsync(force: true).GetAwaiter().GetResult();
        Check(attempts == 2 && statusesMap[offlineAcct.Id].Snapshot is not null && statusesMap[offlineAcct.Id].Error is null,
            "Transient Offline Error Must Retry And Succeed Without Setting Account Error");
    }

    // Global shortcut preferences: defaults, validation, tokens, reset, and persistence.
    {
        var shortcutPrefs = new DisplayPreferences();
        Check(shortcutPrefs.GlobalShortcutEnabled && shortcutPrefs.IsDefaultGlobalShortcut && shortcutPrefs.IsValid,
            "Global Shortcut Must Default To Enabled Ctrl+Alt+U");
        Check(GlobalShortcut.FormatKeycaps(shortcutPrefs.GlobalShortcutModifiers, shortcutPrefs.GlobalShortcutKey).SequenceEqual(["Ctrl", "Alt", "U"]),
            "Default Global Shortcut Tokens Must Be Ctrl, Alt, U");
        Check(!GlobalShortcut.IsValid(0, 0x55), "Bare Key Without Modifier Must Be Rejected");
        Check(!GlobalShortcut.IsValid(0x0002, 0x11), "Bare Modifier Key Must Be Rejected");
        Check(GlobalShortcut.IsValid(0x0002 | 0x0004, 0x70)
            && GlobalShortcut.FormatKeycaps(0x0002 | 0x0004, 0x70).SequenceEqual(["Ctrl", "Shift", "F1"]),
            "Ctrl+Shift+F1 Must Be Valid And Tokenized");
        store.Edit(s =>
        {
            s.Display.GlobalShortcutEnabled = true;
            s.Display.GlobalShortcutModifiers = 0x0002 | 0x0004;
            s.Display.GlobalShortcutKey = 0x4F; // O
        });
        var reloadedCustomShortcut = new AccountStore(directory).State.Display;
        Check(reloadedCustomShortcut.GlobalShortcutEnabled && reloadedCustomShortcut.GlobalShortcutModifiers == (0x0002 | 0x0004) && reloadedCustomShortcut.GlobalShortcutKey == 0x4F && !reloadedCustomShortcut.IsDefaultGlobalShortcut,
            "Custom Global Shortcut Must Persist Across Restarts");
        reloadedCustomShortcut.ResetGlobalShortcut();
        Check(reloadedCustomShortcut.IsDefaultGlobalShortcut && reloadedCustomShortcut.GlobalShortcutEnabled, "ResetGlobalShortcut Must Restore Default Ctrl+Alt+U");
        store.Edit(s => s.Display.ResetGlobalShortcut());
    }

    UsageChecks.Run();
    HistoryChecks.Run(directory);
    CursorUnifiedChecks.Run();
    OpenCodeChecks.Run();
    ResetClaimChecks.Run();
    UnifiedAccountsChecks.Run();
    AmbientProjectionChecks.Run(directory);
    AmpChecks.Run();
    CapyChecks.Run();
    LegacyMigrationChecks.Run();
    CliRefreshPipeChecks.Run();
    LimitsCacheChecks.Run(directory);
    AdaptiveRefreshChecks.Run(directory);
    DisabledAccountChecks.Run(directory);
    StorageConcurrencyChecks.Run(directory);
    RefreshConcurrencyChecks.Run(directory);
    CompanionChecks.Run(directory);
    BluetoothCompanionChecks.Run(directory);
    LanCompanionChecks.Run(directory);
    LocalizationChecks.Run(directory);
    UpdateChecks.Run(directory);
    var uiDirectory = Path.Combine(directory, "ui");
    Directory.CreateDirectory(uiDirectory);
    UiChecks.Run(uiDirectory, args.Length == 2 && args[0] == "--render" ? args[1] : null);
    TrayIconChecks.Run(uiDirectory);
    PerformanceChecks.Run(uiDirectory);
    Console.WriteLine("PASS: Storage, Ordering, Credential Protection, OAuth, Usage And Rendered UI Regression Checks");
}
finally
{
    // This directory is unique to this test invocation and contains no user data.
    Directory.Delete(directory, recursive: true);
}

sealed class LambdaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(respond(request));
}
