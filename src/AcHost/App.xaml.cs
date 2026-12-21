using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using AcHost.Server;

namespace AcHost;

public partial class App : Application
{
    // One AC Host per Windows user: the tunnel identity (join code) can only be used by one process.
    private const string MutexName = @"Local\AcHost.SingleInstance";
    private const string ShowEventName = @"Local\AcHost.Show";
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    // Kept here because Application.MainWindow may only be read on the UI thread,
    // and a crash can come from any thread.
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _mutex = new Mutex(true, MutexName, out var first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!first)
        {
            // Already running (maybe in the tray): bring that window up instead.
            _showEvent.Set();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Crash(args.ExceptionObject as Exception, showMessage: false);
        // A forgotten fire-and-forget task must not take the app down; just keep a record.
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog(args.Exception, fatal: false);
            args.SetObserved();
        };

        if (MainWindow is null)
        {
            var window = new MainWindow();
            MainWindow = window;
            _window = window;
            window.Show();
        }

        var waiter = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowFromTray());
        }) { IsBackground = true, Name = "single-instance" };
        waiter.Start();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        Crash(e.Exception, showMessage: true);
    }

    private static int _crashing;

    /// <summary>
    /// An unhandled error: save it, stop the server and release the router ports, then exit.
    /// The app state is unknown at this point, so continuing could leave things half-open.
    /// </summary>
    private void Crash(Exception? ex, bool showMessage)
    {
        if (Interlocked.Exchange(ref _crashing, 1) != 0) return;
        var logPath = WriteCrashLog(ex, fatal: true);
        _window?.EmergencyCleanup();
        if (showMessage)
        {
            var where = logPath is null ? "" : $"\n\nDetails were saved to:\n{logPath}";
            MessageBox.Show(
                $"AC Host ran into an error and has to close. The server was stopped and the router ports released.\n\n{ex?.Message}{where}",
                "AC Host", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        Environment.Exit(1);
    }

    /// <returns>The log file, or null if it could not be written.</returns>
    private static string? WriteCrashLog(Exception? ex, bool fatal)
    {
        try
        {
            var dir = Path.Combine(ServerInstall.DataDir, "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            var version = typeof(App).Assembly.GetName().Version;
            File.AppendAllText(path,
                $"{DateTime.Now:O} AC Host {version} ({(fatal ? "fatal" : "unobserved task")}){Environment.NewLine}" +
                $"{ex}{Environment.NewLine}{Environment.NewLine}");
            return path;
        }
        catch (Exception) { return null; }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        var restart = _window?.InstallUpdate() == true;
        _mutex?.Dispose(); // before the restart, or the new one would think AC Host is still running
        if (restart && Environment.ProcessPath is { } exe)
        {
            try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose(); }
            catch (Exception ex) { WriteCrashLog(ex, fatal: false); }
        }
        base.OnExit(e);
    }
}
