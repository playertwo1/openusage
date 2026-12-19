namespace OpenUsage.Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var instance = new Mutex(true, @"Local\OpenUsage.Windows", out var first);
        if (!first)
        {
            MessageBox.Show("OpenUsage Is Already Running. Open It From The Icon Near The Clock.", "OpenUsage");
            return;
        }
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Report(e.Exception);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
        {
            AppLog.Error("WpfDispatcher", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception error) AppLog.Error("Unhandled", error);
            AppLog.Event($"Crash terminating={e.IsTerminating}");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => AppLog.Event($"ProcessExit pid={Environment.ProcessId}");
        TaskScheduler.UnobservedTaskException += (_, e) => { AppLog.Error("UnobservedTask", e.Exception); e.SetObserved(); };
        Microsoft.Win32.SystemEvents.SessionEnding += (_, e) => AppLog.Event($"SessionEnding reason={e.Reason}");
        AppLog.Event($"Start pid={Environment.ProcessId} version={Application.ProductVersion} background={args.Contains("--background")}");
        try
        {
            using var api = new Api();
            using var store = new AccountStore();
            Application.Run(new MainForm(store, api, args.Contains("--background")));
            store.Flush();
        }
        catch (Exception error) { Report(error); }
    }
    private static void Report(Exception error)
    {
        AppLog.Error("Application", error);
        MessageBox.Show(AppLog.Friendly(error) + "\n\nYour Saved Account File Has Been Preserved.", "OpenUsage", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
