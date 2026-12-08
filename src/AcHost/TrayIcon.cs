using System.Windows;
using Forms = System.Windows.Forms;

namespace AcHost;

/// <summary>Notification-area icon: open/quit menu and balloon notices (shown as Windows toasts).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private Action? _balloonClick;

    public TrayIcon(Action open, Action quit)
    {
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/AcHost;component/Assets/AcHost.ico"))!.Stream;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open AC Host", null, (_, _) => open());
        menu.Items.Add("Quit", null, (_, _) => quit());
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "AC Host",
            ContextMenuStrip = menu,
        };
        _icon.DoubleClick += (_, _) => open();
        _icon.BalloonTipClicked += (_, _) => { _balloonClick?.Invoke(); _balloonClick = null; };
    }

    public bool Visible
    {
        get => _icon.Visible;
        set => _icon.Visible = value;
    }

    public void Notify(string title, string text, Action? onClick = null)
    {
        _balloonClick = onClick;
        _icon.Visible = true;
        _icon.ShowBalloonTip(8000, title, text, Forms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
