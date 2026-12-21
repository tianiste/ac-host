using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AcHost;

/// <summary>One row of the car grid. The list shows rows, so only the ones in view are built, also with hundreds of mods.</summary>
public sealed record CarRow(IReadOnlyList<CarItem> Cars, int Columns);

/// <summary>The car grid, and closing the side panels with Esc.</summary>
public partial class MainWindow
{
    private const double MinTileWidth = 176;
    private int _carColumns = 4;

    /// <summary>Applies the filter and lays the cars out in rows.</summary>
    private void RefreshCars()
    {
        var shown = _cars.Where(FilterCar).ToList();
        CarList.ItemsSource = shown.Chunk(_carColumns).Select(row => new CarRow(row, _carColumns)).ToList();
        CarsEmpty.Visibility = shown.Count == 0 && _contentShown ? Visibility.Visible : Visibility.Collapsed;
        CarsEmpty.Text = _cars.Count == 0 ? "No cars found in this Assetto Corsa folder."
            : CarSearchBox.Text.Trim().Length > 0 ? "No car matches the filter."
            : "No cars picked yet. Untick Selected only to see them all.";
    }

    private void CarList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var columns = Math.Max(2, (int)(e.NewSize.Width / MinTileWidth));
        if (columns == _carColumns) return;
        _carColumns = columns;
        RefreshCars();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (FriendsOverlay.Visibility == Visibility.Visible) CloseFriends_Click(sender, e);
        else if (ModShareOverlay.Visibility == Visibility.Visible) CloseModShare_Click(sender, e);
        else if (PresetsOverlay.Visibility == Visibility.Visible) ClosePresets_Click(sender, e);
        else return;
        e.Handled = true;
    }
}
