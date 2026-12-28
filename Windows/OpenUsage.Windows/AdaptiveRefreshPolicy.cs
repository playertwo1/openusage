using System.Runtime.InteropServices;

namespace OpenUsage.Windows;

/// <summary>
/// Pure, deterministic interaction- and power-adaptive refresh policy mirroring CodexBar's
/// 2m / 5m / 15m / 30m tier model.
/// </summary>
public static partial class AdaptiveRefreshPolicy
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RecentInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan IdleInterval = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxInterval = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RecentWindow = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan IdleWindow = TimeSpan.FromHours(2);

    private const byte AcLineOffline = 0;
    private const byte BatteryFlagLow = 0x02;
    private const byte BatteryFlagCritical = 0x04;
    private const byte BatteryFlagNoSystemBattery = 0x80;
    private const byte BatteryLifePercentUnknown = 255;
    private const byte LowBatteryThresholdPercent = 20;
    private const byte SystemStatusFlagBatterySaver = 0x01;

    public readonly record struct PowerState(bool IsBatterySaver, bool IsLowBattery)
    {
        public static PowerState Normal => new(false, false);
        public bool IsConstrained => IsBatterySaver || IsLowBattery;
    }

    public static TimeSpan ComputeInterval(DateTimeOffset? lastInteractionAt, DateTimeOffset now, PowerState powerState)
    {
        if (powerState.IsConstrained)
            return MaxInterval;

        if (lastInteractionAt is not { } interactionAt)
            return MaxInterval;

        var age = now - interactionAt;
        if (age < ActiveWindow)
            return ActiveInterval;
        if (age < RecentWindow)
            return RecentInterval;
        if (age < IdleWindow)
            return IdleInterval;

        return MaxInterval;
    }

    public static PowerState ReadSystemPowerState()
    {
        if (!OperatingSystem.IsWindows())
            return PowerState.Normal;

        try
        {
            if (!GetSystemPowerStatus(out var status))
                return PowerState.Normal;
            return EvaluatePowerStatus(status.ACLineStatus, status.BatteryFlag, status.BatteryLifePercent, status.SystemStatusFlag);
        }
        catch (DllNotFoundException)
        {
            return PowerState.Normal;
        }
        catch (EntryPointNotFoundException)
        {
            return PowerState.Normal;
        }
    }

    internal static PowerState EvaluatePowerStatus(byte acLineStatus, byte batteryFlag, byte batteryLifePercent, byte systemStatusFlag)
    {
        var batterySaver = (systemStatusFlag & SystemStatusFlagBatterySaver) != 0;
        var hasBattery = (batteryFlag & BatteryFlagNoSystemBattery) == 0;
        var onBattery = acLineStatus == AcLineOffline && hasBattery;
        var lowBatteryFlag = (batteryFlag & (BatteryFlagLow | BatteryFlagCritical)) != 0;
        var lowBatteryPercent = batteryLifePercent != BatteryLifePercentUnknown && batteryLifePercent <= LowBatteryThresholdPercent;
        var isLowBattery = onBattery && (lowBatteryFlag || lowBatteryPercent);
        return new PowerState(batterySaver, isLowBattery);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);
}

internal sealed class AdaptiveRefreshTracker
{
    private readonly Lock gate = new();
    private readonly Func<DateTimeOffset> clock;
    private readonly Func<AdaptiveRefreshPolicy.PowerState> powerStateProvider;
    private DateTimeOffset? lastInteractionAt;

    public AdaptiveRefreshTracker(
        Func<DateTimeOffset>? clock = null,
        Func<AdaptiveRefreshPolicy.PowerState>? powerStateProvider = null,
        DateTimeOffset? initialInteractionAt = null)
    {
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        this.powerStateProvider = powerStateProvider ?? AdaptiveRefreshPolicy.ReadSystemPowerState;
        lastInteractionAt = initialInteractionAt;
    }

    public DateTimeOffset? LastInteractionAt
    {
        get { lock (gate) return lastInteractionAt; }
    }

    public DateTimeOffset RecordInteraction()
    {
        var now = clock();
        lock (gate) lastInteractionAt = now;
        return now;
    }

    public AdaptiveRefreshPolicy.PowerState CurrentPowerState() => powerStateProvider();

    public TimeSpan? EffectiveInterval(RefreshInterval mode)
    {
        if (mode == RefreshInterval.Manual)
            return null;
        if (mode != RefreshInterval.Adaptive)
            return DisplayPreferences.PrimaryRefreshInterval(mode);

        DateTimeOffset? interaction;
        lock (gate) interaction = lastInteractionAt;
        return AdaptiveRefreshPolicy.ComputeInterval(interaction, clock(), powerStateProvider());
    }
}
