using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace OpenUsage.Windows;

internal static partial class WindowsIntegration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Settings → Apps → Startup and Task Manager record their on/off switch here, separately from Run.
    private const string StartupApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string RunValue = "OpenUsage.Windows";
    internal const string InnoUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C3F2B6E-4E0B-4C59-9A0B-6F1D2E7A5B31}_is1";

    public static bool IsInstalledViaInnoSetup()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InnoUninstallKey);
            if (key is null) return false;
            var installLocation = key.GetValue("InstallLocation") as string;
            return IsInstalledViaInnoSetup(uninstallKeyExists: true, installLocation, Environment.ProcessPath);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    internal static bool IsInstalledViaInnoSetup(bool uninstallKeyExists, string? installLocation, string? processPath)
    {
        if (!uninstallKeyExists) return false;
        if (string.IsNullOrWhiteSpace(installLocation) || string.IsNullOrWhiteSpace(processPath)) return true;
        var processDir = Path.GetDirectoryName(processPath);
        if (string.IsNullOrWhiteSpace(processDir)) return false;
        return string.Equals(NormalizeDirectoryPath(processDir), NormalizeDirectoryPath(installLocation), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDirectoryPath(string path)
        => path.Trim().Replace('/', '\\').TrimEnd('\\');
    public static bool LaunchAtLogin
    {
        get
        {
            using var run = Registry.CurrentUser.OpenSubKey(RunKey);
            if (run?.GetValue(RunValue) is not string) return false;
            using var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey);
            return IsStartupApproved(approved?.GetValue(RunValue) as byte[]);
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --background");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
            // Turning it on in the app must also undo a "Disabled" set in Startup Apps, or Windows skips it.
            using var approved = Registry.CurrentUser.OpenSubKey(StartupApprovedKey, writable: true);
            approved?.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }
    /// <summary>No entry means enabled; otherwise an odd first byte (03, 07) means the user disabled it.</summary>
    public static bool IsStartupApproved(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;
    internal static readonly Guid GuidPowerSavingStatus = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");
    internal const uint DeviceNotifyWindowHandle = 0x00000000;
    internal static Action<string> ClipboardTextWriter { get; set; } = System.Windows.Clipboard.SetText;
    internal static Func<IntPtr, int, uint, uint, bool> RegisterHotKeyHandler { get; set; } = RegisterHotKey;
    internal static Func<IntPtr, int, bool> UnregisterHotKeyHandler { get; set; } = UnregisterHotKey;
    internal static Func<IntPtr, Guid, uint, IntPtr> RegisterPowerSettingNotificationHandler { get; set; } = RegisterPowerSettingNotificationSafe;
    internal static Func<IntPtr, bool> UnregisterPowerSettingNotificationHandler { get; set; } = UnregisterPowerSettingNotificationSafe;

    private static IntPtr RegisterPowerSettingNotificationSafe(IntPtr recipient, Guid powerSettingGuid, uint flags)
    {
        if (!OperatingSystem.IsWindows() || recipient == IntPtr.Zero)
            return IntPtr.Zero;
        try
        {
            return RegisterPowerSettingNotification(recipient, in powerSettingGuid, flags);
        }
        catch (DllNotFoundException)
        {
            return IntPtr.Zero;
        }
        catch (EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    private static bool UnregisterPowerSettingNotificationSafe(IntPtr handle)
    {
        if (!OperatingSystem.IsWindows() || handle == IntPtr.Zero)
            return false;
        try
        {
            return UnregisterPowerSettingNotification(handle);
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    internal static bool TryCopyToClipboard(string text, string operation, out Exception? error)
    {
        error = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                ClipboardTextWriter(text);
                error = null;
                return true;
            }
            catch (COMException ex) when (attempt < 2)
            {
                error = ex;
                Thread.Sleep(25);
            }
            catch (Exception ex)
            {
                AppLog.Error(operation, ex);
                error = ex;
                return false;
            }
        }
        if (error is not null) AppLog.Error(operation, error);
        return false;
    }

    public static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https")
            throw new InvalidOperationException("Only HTTPS Links Can Be Opened.");
        using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
    public static void OpenDataFolder()
    {
        Directory.CreateDirectory(AccountStore.DataDirectory);
        using var process = Process.Start(new ProcessStartInfo("explorer.exe", AccountStore.DataDirectory) { UseShellExecute = true });
    }
    public static Icon CreateAppIcon()
    {
        using var stream = typeof(WindowsIntegration).Assembly.GetManifestResourceStream("OpenUsage.AppIcon.ico")
            ?? throw new InvalidOperationException("Missing Application Icon.");
        return new Icon(stream, SystemInformation.IconSize);
    }
    public static void RoundWindow(IntPtr handle)
    {
        // Windows 10 ignores the Windows 11 rounded-corner preference.
        var rounded = 2;
        _ = DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));
    }
    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ReleaseCapture();
    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    internal static partial IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterHotKey(IntPtr window, int id);
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool DestroyIcon(IntPtr handle);
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial IntPtr SetFocus(IntPtr window);
    [LibraryImport("user32.dll", SetLastError = true)]
    internal static partial IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, in Guid powerSettingGuid, uint flags);
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool UnregisterPowerSettingNotification(IntPtr handle);
}
