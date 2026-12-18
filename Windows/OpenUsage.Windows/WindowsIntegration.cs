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
    internal static Action<string> ClipboardTextWriter { get; set; } = System.Windows.Clipboard.SetText;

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
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
    public static void OpenDataFolder()
    {
        Directory.CreateDirectory(AccountStore.DataDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", AccountStore.DataDirectory) { UseShellExecute = true });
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
}
