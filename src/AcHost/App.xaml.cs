using System.Threading;
using System.Windows;

namespace AcHost;

public partial class App : Application
{
    // One AC Host per Windows user: the tunnel identity (join code) can only be used by one process.
    private const string MutexName = @"Local\AcHost.SingleInstance";
    private const string ShowEventName = @"Local\AcHost.Show";
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;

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

        if (MainWindow is null)
        {
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        var waiter = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.ShowFromTray());
        }) { IsBackground = true, Name = "single-instance" };
        waiter.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
