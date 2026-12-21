using System.Collections.ObjectModel;
using System.Windows;

namespace AcHost;

/// <summary>The share card: the join code up front, the addresses folded under "Other ways to join".</summary>
public partial class MainWindow
{
    private readonly ObservableCollection<object> _otherShare = new();

    private void OtherWays_Click(object sender, RoutedEventArgs e) =>
        ShowOtherWays(OtherWays.Visibility != Visibility.Visible);

    private void ShowOtherWays(bool show)
    {
        OtherWays.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        OtherWaysIcon.Text = show ? "" : ""; // expand_less / expand_more
    }
}
