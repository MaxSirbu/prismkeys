using System.IO;
using System.Runtime.InteropServices;
using System.Windows;

namespace PrismKeys;

public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? openRequest, exitRequest;

    /// <param name="e">
    /// --startup: started by Windows, so the lights go on by themselves.
    /// --data [folder]: keep animations and settings there instead of Documents.
    /// </param>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool byWindows = e.Args.Contains(Autostart.Argument);
        int at = Array.IndexOf(e.Args, "--data");
        string? data = at >= 0 && at + 1 < e.Args.Length ? Path.GetFullPath(e.Args[at + 1]) : null;

        // One copy per data folder; starting it again brings the running one back from the tray.
        string id = "PrismKeys" + (data == null ? "" : "-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant()))[^32..]);
        single = new Mutex(false, id, out bool first);
        openRequest = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-open");
        exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-exit"); // set by build.ps1 -Restart, to swap in a new version
        if (!first)
        {
            if (!byWindows)
            {
                AllowSetForegroundWindow(-1);
                openRequest.Set();
            }
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(Lang.T("Something went wrong:\n", "A apărut o eroare:\n") + args.Exception.Message, "PrismKeys", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        if (Environment.ProcessPath is { } exe)
            try { File.Delete(exe + ".old"); } // left by build.ps1 when it updates a running copy
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }

        if (data == null) EarlierName.TakeOver();
        var window = new MainWindow(new Store(data));
        window.Exited += Shutdown;
        SessionEnding += (_, _) => window.Finish();
        window.Begin(byWindows);
        ThreadPool.RegisterWaitForSingleObject(openRequest, (_, _) => Dispatcher.BeginInvoke(window.Open), null, Timeout.Infinite, false);
        ThreadPool.RegisterWaitForSingleObject(exitRequest, (_, _) => Dispatcher.BeginInvoke(window.Exit), null, Timeout.Infinite, true);
    }

    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int process);
}
