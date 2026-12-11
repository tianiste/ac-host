using System.Collections.ObjectModel;
using System.Windows;

namespace AcHost;

/// <summary>The share card: the join code up front, the addresses folded under "Other ways to join".</summary>
public partial class MainWindow
{
    /// <summary>Height kept free under the share card for the driver list or the log.</summary>
    private const double BelowShareCard = 180;

    private readonly ObservableCollection<object> _otherShare = new();

    private void OtherWays_Click(object sender, RoutedEventArgs e) =>
        ShowOtherWays(OtherWays.Visibility != Visibility.Visible);

    private void ShowOtherWays(bool show)
    {
        OtherWays.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        OtherWaysIcon.Text = show ? "" : ""; // expand_less / expand_more
    }

    /// <summary>Scrolls the share list instead of letting it push the cards below out of a small window.</summary>
    private void ShareSpace_Changed(object sender, SizeChangedEventArgs e)
    {
        if (ShareRunning.Visibility != Visibility.Visible) return;
        var top = ShareScroll.TranslatePoint(new Point(), RightColumn).Y;
        // 29 = the share card's bottom padding and border, plus the gap under it.
        ShareScroll.MaxHeight = Math.Max(100, RightColumn.ActualHeight - top - 29 - BelowShareCard);
    }
}
