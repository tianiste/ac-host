using AcHost.Tunnel;

namespace AcHost;

/// <summary>AcHost.exe is both the app and, with <see cref="TunnelWorker.Argument"/>, its tunnel process.</summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [TunnelWorker.Argument])
        {
            TunnelWorker.Run();
            return;
        }
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
