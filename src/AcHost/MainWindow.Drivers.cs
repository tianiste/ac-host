using System.Windows;
using AcHost.Server;

namespace AcHost;

/// <summary>Who is on the server while hosting.</summary>
public partial class MainWindow
{
    private sealed record DriverRow(string Name, string Car);

    private CancellationTokenSource? _driverPoll;
    private List<DriverRow> _driverRows = new();

    /// <summary>Polls while the server is running; any other state stops it and hides the list.</summary>
    private void UpdateDrivers(HostState state)
    {
        if (state != HostState.Running)
        {
            _driverPoll?.Cancel();
            _driverPoll = null;
            ShowDriversCard();
            return;
        }
        if (_driverPoll is not null) return;
        _driverPoll = new CancellationTokenSource();
        ShowDriversMessage("Checking who's on the server...");
        // A log opened by an earlier failure makes way again once a server runs.
        if (_logOpenedByFailure) SetLogOpen(false);
        _logOpenedByFailure = false;
        ShowDriversCard();
        _ = PollDriversAsync(_saved.Host.HttpPort, _driverPoll.Token);
    }

    private void ShowDriversCard() =>
        DriversCard.Visibility = _driverPoll is not null && !_logOpen ? Visibility.Visible : Visibility.Collapsed;

    private async Task PollDriversAsync(int httpPort, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var list = await Task.Run(() => DriverQuery.GetAsync(httpPort, ct), ct);
                ct.ThrowIfCancellationRequested();
                ShowDrivers(list);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ShowDrivers(DriverList? list)
    {
        if (list is null)
        {
            ShowDriversMessage("The driver list is unavailable: the server didn't answer.");
            return;
        }
        DriverCountText.Text = $"{list.Drivers.Count} / {list.Slots}";
        DriverCountTag.Visibility = Visibility.Visible;
        var rows = list.Drivers.Select(d => new DriverRow(d.Name ?? "Name unknown", CarName(d.CarId))).ToList();
        // Rebinding on every poll would jump the scroll position back to the top.
        if (!rows.SequenceEqual(_driverRows)) DriverList.ItemsSource = _driverRows = rows;
        DriverScroll.Visibility = rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DriversMessage.Text = "No one has joined yet";
        DriversMessage.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowDriversMessage(string message)
    {
        DriverCountTag.Visibility = Visibility.Collapsed;
        DriverScroll.Visibility = Visibility.Collapsed;
        DriversMessage.Text = message;
        DriversMessage.Visibility = Visibility.Visible;
    }

    private string CarName(string? id) =>
        id is null ? "Car unknown"
            : _cars.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? id;
}
