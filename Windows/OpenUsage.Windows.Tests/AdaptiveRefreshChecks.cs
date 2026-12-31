using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace OpenUsage.Windows;

public static class AdaptiveRefreshChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("AdaptiveRefresh: " + message);
    }

    public static void Run(string directory)
    {
        RunPolicyTierBoundaryChecks();
        RunPowerCapChecks();
        RunTrackerChecks();
        RunStalenessAndDownstreamTtlChecks();
        RunCoordinatorAdaptiveAndBackoffChecks(Path.Combine(directory, "adaptive-coordinator")).GetAwaiter().GetResult();
        RunPowerNotificationAndMarshalingChecks(Path.Combine(directory, "power-marshaling"));
    }

    private static void RunPolicyTierBoundaryChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var normal = AdaptiveRefreshPolicy.PowerState.Normal;

        // No recorded interaction -> 30m idle cap.
        Check(AdaptiveRefreshPolicy.ComputeInterval(null, now, normal) == TimeSpan.FromMinutes(30),
            "Missing interaction must return 30m");

        // Future interaction timestamp (clock skew) -> treat as active (2m).
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddMinutes(1), now, normal) == TimeSpan.FromMinutes(2),
            "Future interaction timestamp must return 2m");

        // < 10m -> 2m.
        Check(AdaptiveRefreshPolicy.ComputeInterval(now, now, normal) == TimeSpan.FromMinutes(2),
            "0s interaction age must return 2m");
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddMinutes(-9).AddSeconds(-59), now, normal) == TimeSpan.FromMinutes(2),
            "9m59s interaction age must return 2m");

        // >= 10m and < 30m -> 5m.
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddMinutes(-10), now, normal) == TimeSpan.FromMinutes(5),
            "10m interaction age must return 5m");
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddMinutes(-29).AddSeconds(-59), now, normal) == TimeSpan.FromMinutes(5),
            "29m59s interaction age must return 5m");

        // >= 30m and < 2h -> 15m.
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddMinutes(-30), now, normal) == TimeSpan.FromMinutes(15),
            "30m interaction age must return 15m");
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddHours(-2).AddSeconds(1), now, normal) == TimeSpan.FromMinutes(15),
            "1h59m59s interaction age must return 15m");

        // >= 2h -> 30m.
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddHours(-2), now, normal) == TimeSpan.FromMinutes(30),
            "2h interaction age must return 30m");
        Check(AdaptiveRefreshPolicy.ComputeInterval(now.AddHours(-6), now, normal) == TimeSpan.FromMinutes(30),
            "6h interaction age must return 30m");
    }

    private static void RunPowerCapChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");

        // Battery saver caps even fresh interaction to 30m.
        var batterySaver = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: true, IsLowBattery: false);
        Check(AdaptiveRefreshPolicy.ComputeInterval(now, now, batterySaver) == TimeSpan.FromMinutes(30),
            "Battery saver must cap active interaction to 30m");

        // Low battery caps even fresh interaction to 30m.
        var lowBattery = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: false, IsLowBattery: true);
        Check(AdaptiveRefreshPolicy.ComputeInterval(now, now, lowBattery) == TimeSpan.FromMinutes(30),
            "Low battery must cap active interaction to 30m");

        // Raw SYSTEM_POWER_STATUS decoding checks.
        var acNormal = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 1, batteryFlag: 1, batteryLifePercent: 85, systemStatusFlag: 0);
        Check(!acNormal.IsConstrained, "AC power with 85% battery must not be constrained");

        var acBatterySaver = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 1, batteryFlag: 1, batteryLifePercent: 85, systemStatusFlag: 1);
        Check(acBatterySaver.IsBatterySaver && acBatterySaver.IsConstrained, "Battery saver flag must constrain power state");

        var dcLowPercent = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 0, batteryFlag: 1, batteryLifePercent: 20, systemStatusFlag: 0);
        Check(dcLowPercent.IsLowBattery && dcLowPercent.IsConstrained, "On battery at 20% must constrain power state");

        var dcLowFlag = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 0, batteryFlag: 2, batteryLifePercent: 255, systemStatusFlag: 0);
        Check(dcLowFlag.IsLowBattery && dcLowFlag.IsConstrained, "On battery with Low flag must constrain power state");

        var dcHealthy = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 0, batteryFlag: 1, batteryLifePercent: 60, systemStatusFlag: 0);
        Check(!dcHealthy.IsConstrained, "On battery at 60% without battery saver must not be constrained");

        var desktopNoBattery = AdaptiveRefreshPolicy.EvaluatePowerStatus(acLineStatus: 0, batteryFlag: 128, batteryLifePercent: 255, systemStatusFlag: 0);
        Check(!desktopNoBattery.IsConstrained, "Desktop without battery must not be flagged as low battery");
    }

    private static void RunTrackerChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var power = AdaptiveRefreshPolicy.PowerState.Normal;
        var tracker = new AdaptiveRefreshTracker(() => now, () => power);

        Check(tracker.EffectiveInterval(RefreshInterval.Manual) is null, "Manual mode must return null effective interval");
        Check(tracker.EffectiveInterval(RefreshInterval.FiveMinutes) == TimeSpan.FromMinutes(5), "Fixed 5m must bypass adaptive scaling");
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(30), "Adaptive without interaction must return 30m");

        tracker.RecordInteraction();
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(2), "Adaptive right after interaction must return 2m");

        now = now.AddMinutes(10);
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(5), "Adaptive at +10m must step to 5m");

        now = now.AddMinutes(20);
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(15), "Adaptive at +30m must step to 15m");

        now = now.AddMinutes(90);
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(30), "Adaptive at +2h must step to 30m");

        tracker.RecordInteraction();
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(2), "New interaction must tighten back to 2m");

        power = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: true, IsLowBattery: false);
        Check(tracker.EffectiveInterval(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(30), "Power saver must immediately cap to 30m");
        Check(tracker.EffectiveInterval(RefreshInterval.OneMinute) == TimeSpan.FromMinutes(1), "Fixed interval must remain honored under battery saver");
    }

    private static void RunStalenessAndDownstreamTtlChecks()
    {
        var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var adaptiveDisplay = new DisplayPreferences { RefreshInterval = RefreshInterval.Adaptive };

        // Healthy idle-backed-off snapshot (25m old under 30m adaptive interval) must NOT be flagged stale.
        Check(!adaptiveDisplay.IsStale(now.AddMinutes(-25), now), "Adaptive default staleness must not flag 25m snapshot stale");
        Check(adaptiveDisplay.IsStale(now.AddMinutes(-31), now), "Adaptive default staleness must flag 31m snapshot stale");
        Check(adaptiveDisplay.IsStale(now.AddMinutes(-3), now, TimeSpan.FromMinutes(2)), "Adaptive active 2m interval must flag 3m snapshot stale");
        Check(!adaptiveDisplay.IsStale(now.AddMinutes(-1), now, TimeSpan.FromMinutes(2)), "Adaptive active 2m interval must not flag 1m snapshot stale");

        // CompanionBridge adaptive TTL: active 2m -> 20m floor; idle 30m -> 35m (2100s).
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.Adaptive, TimeSpan.FromMinutes(2)) == TimeSpan.FromMinutes(20),
            "Companion adaptive active TTL must use 20m floor");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.Adaptive, TimeSpan.FromMinutes(30)) == TimeSpan.FromMinutes(35),
            "Companion adaptive idle TTL must be 35m");
        Check(CompanionSnapshotProjector.CompanionStaleAge(RefreshInterval.Adaptive) == TimeSpan.FromMinutes(35),
            "Companion adaptive default TTL must be 35m");

        // LimitsCacheWriter uses effective adaptive interval for expiresAt and stale flag.
        var account = new Account(Guid.Parse("1a2b3c4d-0000-0000-0000-000000000001"), ProviderKind.Codex, "Codex", new Credential("tok"));
        var fetchedAt = DateTimeOffset.Parse("2026-12-28T11:35:00Z");
        var statuses = new Dictionary<Guid, AccountStatus>
        {
            [account.Id] = new AccountStatus
            {
                FetchedAt = fetchedAt,
                Snapshot = new UsageSnapshot("Pro", [new Metric("Session", 20)])
            }
        };
        var writer = new LimitsCacheWriter();
        var idleBytes = writer.Serialize([account], statuses, adaptiveDisplay, now, effectiveRefreshInterval: TimeSpan.FromMinutes(30));
        var idleNode = JsonNode.Parse(Encoding.UTF8.GetString(idleBytes))!["providers"]!["codex@1a2b3c4d"]!.AsObject();
        Check(idleNode["stale"]?.GetValue<bool>() == false, "LimitsCache must not flag 25m snapshot stale during 30m idle backoff");
        Check(idleNode["expiresAt"]?.GetValue<string>() == "2026-12-28T12:05:00.000Z", "LimitsCache idle expiresAt must be fetchedAt + 30m");

        var activeBytes = writer.Serialize([account], statuses, adaptiveDisplay, now, effectiveRefreshInterval: TimeSpan.FromMinutes(2));
        var activeNode = JsonNode.Parse(Encoding.UTF8.GetString(activeBytes))!["providers"]!["codex@1a2b3c4d"]!.AsObject();
        Check(activeNode["stale"]?.GetValue<bool>() == true, "LimitsCache must flag 25m snapshot stale under 2m active interval");
        Check(activeNode["expiresAt"]?.GetValue<string>() == "2026-12-28T11:37:00.000Z", "LimitsCache active expiresAt must be fetchedAt + 2m");
    }

    private static async Task RunCoordinatorAdaptiveAndBackoffChecks(string dir)
    {
        Directory.CreateDirectory(dir);
        var store = new AccountStore(dir);
        var account = new Account(Guid.NewGuid(), ProviderKind.Codex, "Adaptive Codex", new Credential("tok-adaptive"));
        store.Add(account);
        Check(store.State.Display.RefreshInterval == RefreshInterval.Adaptive, "Fresh store must default to Adaptive");

        var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
        var power = AdaptiveRefreshPolicy.PowerState.Normal;
        var tracker = new AdaptiveRefreshTracker(() => now, () => power);
        var fetchCount = 0;
        var return429 = false;
        const string codexJson = """{"plan_type":"pro","rate_limit":{"primary_window":{"used_percent":10,"reset_at":1900000000}}}""";

        using var api = new Api(new AdaptiveStubHandler(() =>
        {
            Interlocked.Increment(ref fetchCount);
            if (return429)
            {
                var limited = new HttpResponseMessage((HttpStatusCode)429);
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(15));
                return limited;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(codexJson, Encoding.UTF8, "application/json") };
        }));

        var statuses = new ConcurrentDictionary<Guid, AccountStatus>();
        var coordinator = new AccountRefreshCoordinator(
            store, new UsageService(api, () => now), new ProviderLogin(api), statuses, CancellationToken.None,
            (_, _) => { }, () => { }, clock: () => now,
            effectiveRefreshInterval: () => tracker.EffectiveInterval(store.State.Display.RefreshInterval));

        // Initial fetch runs regardless of interaction age.
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 1, $"Initial adaptive pass must fetch once (saw {fetchCount})");

        // Without interaction, effective interval is 30m -> +10m skips.
        now = now.AddMinutes(10);
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 1, $"Idle adaptive pass at +10m must skip (saw {fetchCount})");

        // User opens panel -> interaction recorded -> effective interval tightens to 2m -> 10m-old snapshot refreshes immediately!
        tracker.RecordInteraction();
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 2, $"Opening panel with 10m-old snapshot must refresh immediately (saw {fetchCount})");

        // +1m after refresh -> skips (under 2m).
        now = now.AddMinutes(1);
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 2, $"Active adaptive pass at +1m must skip (saw {fetchCount})");

        // +2m1s after refresh -> refreshes (over 2m).
        now = now.AddMinutes(1).AddSeconds(1);
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 3, $"Active adaptive pass at +2m1s must refresh (saw {fetchCount})");

        // Provider 429 RetryAfter must NOT be overridden by adaptive acceleration.
        return429 = true;
        await coordinator.RefreshAsync(force: true);
        Check(fetchCount == 4 && statuses[account.Id].RetryAfter == now.AddMinutes(15), "429 must set 15m RetryAfter");
        return429 = false;

        now = now.AddMinutes(3);
        tracker.RecordInteraction();
        await coordinator.RefreshAsync(force: false);
        Check(fetchCount == 4, $"Adaptive acceleration must respect provider RetryAfter backoff (saw {fetchCount})");
    }

    private static void RunPowerNotificationAndMarshalingChecks(string dir)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunPowerNotificationAndMarshalingChecksSta(dir); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new Exception("AdaptiveRefresh power notification checks failed", failure);
    }

    private static void RunPowerNotificationAndMarshalingChecksSta(string dir)
    {
        var originalPowerRegister = WindowsIntegration.RegisterPowerSettingNotificationHandler;
        var originalPowerUnregister = WindowsIntegration.UnregisterPowerSettingNotificationHandler;
        var originalHotKeyRegister = WindowsIntegration.RegisterHotKeyHandler;
        var originalHotKeyUnregister = WindowsIntegration.UnregisterHotKeyHandler;

        try
        {
            WindowsIntegration.RegisterHotKeyHandler = (_, _, _, _) => true;
            WindowsIntegration.UnregisterHotKeyHandler = (_, _) => true;

            var registeredCalls = new List<(IntPtr Hwnd, Guid SettingGuid, uint Flags)>();
            var unregisteredCalls = new List<IntPtr>();
            nint nextHandle = 0x1000;
            var returnZeroHandle = false;

            WindowsIntegration.RegisterPowerSettingNotificationHandler = (hwnd, guid, flags) =>
            {
                registeredCalls.Add((hwnd, guid, flags));
                if (returnZeroHandle) return IntPtr.Zero;
                nextHandle++;
                return nextHandle;
            };
            WindowsIntegration.UnregisterPowerSettingNotificationHandler = handle =>
            {
                unregisteredCalls.Add(handle);
                return true;
            };

            var now = DateTimeOffset.Parse("2026-12-28T12:00:00Z");
            var power = AdaptiveRefreshPolicy.PowerState.Normal;
            using var api = new Api(new AdaptiveStubHandler(() => new HttpResponseMessage(HttpStatusCode.OK)));

            // 1. Handle lifecycle: register once on OnHandleCreated, unregister+re-register on recreate, unregister once on Dispose.
            {
                var lifecycleDir = Path.Combine(dir, "lifecycle");
                Directory.CreateDirectory(lifecycleDir);
                var store = new AccountStore(lifecycleDir);
                using var form = new MainForm(store, api, background: false, clock: () => now, powerStateProvider: () => power);
                Check(!form.IsHandleCreated && !form.IsPowerSettingNotificationRegistered && registeredCalls.Count == 0,
                    "Constructing MainForm without a handle must not register power setting notifications yet");

                var firstHwnd = form.Handle;
                Check(form.IsHandleCreated && form.IsPowerSettingNotificationRegistered,
                    "Creating MainForm handle must register power setting notification");
                Check(registeredCalls.Count == 1
                    && registeredCalls[0] == (firstHwnd, WindowsIntegration.GuidPowerSavingStatus, WindowsIntegration.DeviceNotifyWindowHandle)
                    && unregisteredCalls.Count == 0,
                    "OnHandleCreated must register GUID_POWER_SAVING_STATUS with DEVICE_NOTIFY_WINDOW_HANDLE once");

                var recreateHandle = typeof(Control).GetMethod("RecreateHandle", BindingFlags.Instance | BindingFlags.NonPublic)!;
                recreateHandle.Invoke(form, null);
                Check(unregisteredCalls.Count == 1 && unregisteredCalls[0] == (IntPtr)0x1001,
                    "Recreating handle must unregister the prior power notification handle once");
                Check(registeredCalls.Count == 2
                    && registeredCalls[1].SettingGuid == WindowsIntegration.GuidPowerSavingStatus
                    && registeredCalls[1].Flags == WindowsIntegration.DeviceNotifyWindowHandle
                    && form.IsPowerSettingNotificationRegistered,
                    "Recreating handle must register GUID_POWER_SAVING_STATUS on the new handle");

                form.Dispose();
                Check(!form.IsPowerSettingNotificationRegistered,
                    "Disposing MainForm must clear the stored power notification handle");
                Check(unregisteredCalls.Count == 2 && unregisteredCalls[1] == (IntPtr)0x1002,
                    "Disposing MainForm must unregister the active power notification handle exactly once");
            }

            // 2. Failed registration returning IntPtr.Zero must not attempt to unregister IntPtr.Zero.
            {
                returnZeroHandle = true;
                var unregisteredBefore = unregisteredCalls.Count;
                var zeroDir = Path.Combine(dir, "zero-handle");
                Directory.CreateDirectory(zeroDir);
                var store = new AccountStore(zeroDir);
                using var form = new MainForm(store, api, background: false, clock: () => now, powerStateProvider: () => power);
                _ = form.Handle;
                Check(!form.IsPowerSettingNotificationRegistered,
                    "IntPtr.Zero registration result must leave power notification unregistered");
                form.Dispose();
                Check(unregisteredCalls.Count == unregisteredBefore,
                    "Disposing after IntPtr.Zero registration must not call UnregisterPowerSettingNotification");
                returnZeroHandle = false;
            }

            // 3. Pre-handle deferred refresh, PBT_POWERSETTINGCHANGE (0x8013), 0x000A deduplication, Resume marshaling, and disposal guards.
            {
                power = AdaptiveRefreshPolicy.PowerState.Normal;
                var marshalingDir = Path.Combine(dir, "marshaling");
                Directory.CreateDirectory(marshalingDir);
                var store = new AccountStore(marshalingDir);
                using var form = new MainForm(store, api, background: false, clock: () => now, powerStateProvider: () => power);

                var initialInterval = form.PrimaryTimerInterval;
                var initialEnabled = form.PrimaryTimerEnabled;
                var initialTrayRebuilds = form.TrayMenuRebuildCount;
                Check(!form.IsHandleCreated && form.PowerStateEvaluationCount == 0,
                    "Fresh MainForm must start without handle or power state evaluations");

                // Pre-handle event must defer without touching timers or calling Render().
                power = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: true, IsLowBattery: false);
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.StatusChange));
                Check(form.PowerStateEvaluationCount == 0,
                    "OnPowerModeChanged before handle creation must not evaluate power state off the UI thread");
                Check(form.PrimaryTimerInterval == initialInterval && form.PrimaryTimerEnabled == initialEnabled,
                    "OnPowerModeChanged before handle creation must not mutate WinForms timers");
                Check(form.TrayMenuRebuildCount == initialTrayRebuilds,
                    "OnPowerModeChanged before handle creation must not call Render()");

                // Creating handle flushes pendingPowerStateRefresh once and applies 30m throttling.
                var hwnd = form.Handle;
                Check(form.PowerStateEvaluationCount == 1,
                    $"OnHandleCreated must flush deferred power refresh once (saw {form.PowerStateEvaluationCount})");
                Check(form.PrimaryTimerInterval == (int)TimeSpan.FromMinutes(30).TotalMilliseconds
                    && form.SecondaryTimerInterval == (int)TimeSpan.FromMinutes(15).TotalMilliseconds,
                    "Deferred Battery Saver refresh on OnHandleCreated must update adaptive timers to 30m/15m");

                // WM_POWERBROADCAST (0x0218) with PBT_POWERSETTINGCHANGE (0x8013) restores 2m when Battery Saver turns off,
                // then immediately switches back to 30m when Battery Saver turns on.
                power = AdaptiveRefreshPolicy.PowerState.Normal;
                _ = WindowsIntegration.SendMessage(hwnd, 0x0218, (IntPtr)0x8013, IntPtr.Zero);
                Check(form.PrimaryTimerInterval == (int)TimeSpan.FromMinutes(2).TotalMilliseconds
                    && form.SecondaryTimerInterval == (int)TimeSpan.FromMinutes(1).TotalMilliseconds,
                    "PBT_POWERSETTINGCHANGE (0x8013) with Battery Saver off must restore 2m/1m adaptive timers");

                power = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: true, IsLowBattery: false);
                _ = WindowsIntegration.SendMessage(hwnd, 0x0218, (IntPtr)0x8013, IntPtr.Zero);
                Check(form.PrimaryTimerInterval == (int)TimeSpan.FromMinutes(30).TotalMilliseconds
                    && form.SecondaryTimerInterval == (int)TimeSpan.FromMinutes(15).TotalMilliseconds,
                    "PBT_POWERSETTINGCHANGE (0x8013) with Battery Saver on must throttle adaptive timers to 30m/15m");

                // Deduplicate PBT_APMPOWERSTATUSCHANGE (0x000A): WndProc handles 0x000A, OnPowerModeChanged skips StatusChange when handle exists.
                var evalsBeforeStatusChange = form.PowerStateEvaluationCount;
                power = AdaptiveRefreshPolicy.PowerState.Normal;
                _ = WindowsIntegration.SendMessage(hwnd, 0x0218, (IntPtr)0x000A, IntPtr.Zero);
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.StatusChange));
                System.Windows.Forms.Application.DoEvents();
                Check(form.PowerStateEvaluationCount == evalsBeforeStatusChange + 1,
                    $"Power status change with handle created must evaluate once rather than twice (delta={form.PowerStateEvaluationCount - evalsBeforeStatusChange})");
                Check(form.PrimaryTimerInterval == (int)TimeSpan.FromMinutes(2).TotalMilliseconds,
                    "0x000A status change must update adaptive timers to 2m");

                // Resume event while handle exists must still marshal asynchronously via BeginInvoke.
                var evalsBeforeResume = form.PowerStateEvaluationCount;
                power = new AdaptiveRefreshPolicy.PowerState(IsBatterySaver: true, IsLowBattery: false);
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.Resume));
                System.Windows.Forms.Application.DoEvents();
                Check(form.PowerStateEvaluationCount == evalsBeforeResume + 1,
                    $"PowerModes.Resume must still marshal HandlePowerStateChanged once (delta={form.PowerStateEvaluationCount - evalsBeforeResume})");
                Check(form.PrimaryTimerInterval == (int)TimeSpan.FromMinutes(30).TotalMilliseconds,
                    "PowerModes.Resume must apply updated power state timers");

                // Disposal-safe marshaling: catch ObjectDisposedException and InvalidOperationException from BeginInvoke.
                form.PowerModeMarshalInvoker = _ => throw new ObjectDisposedException(nameof(MainForm));
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.Resume));
                form.PowerModeMarshalInvoker = _ => throw new InvalidOperationException("Window handle destroyed");
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.Resume));
                form.PowerModeMarshalInvoker = null;

                // Handle destruction and form disposal must not throw on subsequent OnPowerModeChanged calls.
                var destroyHandle = typeof(Control).GetMethod("DestroyHandle", BindingFlags.Instance | BindingFlags.NonPublic)!;
                destroyHandle.Invoke(form, null);
                Check(!form.IsHandleCreated, "DestroyHandle must clear IsHandleCreated");
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.Resume));

                form.Dispose();
                form.OnPowerModeChanged(null, new PowerModeChangedEventArgs(PowerModes.Resume));
            }
        }
        finally
        {
            WindowsIntegration.RegisterPowerSettingNotificationHandler = originalPowerRegister;
            WindowsIntegration.UnregisterPowerSettingNotificationHandler = originalPowerUnregister;
            WindowsIntegration.RegisterHotKeyHandler = originalHotKeyRegister;
            WindowsIntegration.UnregisterHotKeyHandler = originalHotKeyUnregister;
        }
    }

    private sealed class AdaptiveStubHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond());
    }
}
