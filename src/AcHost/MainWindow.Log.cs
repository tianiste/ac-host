using System.Windows;
using System.Windows.Threading;

namespace AcHost;

/// <summary>The log is folded away until asked for, or until something fails.</summary>
public partial class MainWindow
{
    private bool _logOpen, _logOpenedByFailure;

    private void LogToggle_Click(object sender, RoutedEventArgs e)
    {
        _logOpenedByFailure = false;
        SetLogOpen(!_logOpen);
    }

    private void OpenLogOnFailure()
    {
        if (_logOpen) return;
        _logOpenedByFailure = true;
        SetLogOpen(true);
    }

    private void SetLogOpen(bool open)
    {
        _logOpen = open;
        LogToggle.Content = open ? "Hide log" : "Show log";
        LogBody.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        LogPeek.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        // Lines that arrived while it was closed never scrolled it.
        if (open && _log.Count > 0)
            Dispatcher.BeginInvoke(() => LogList.ScrollIntoView(_log[^1]), DispatcherPriority.Loaded);
    }
}
