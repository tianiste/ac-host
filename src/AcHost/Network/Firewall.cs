using System.ComponentModel;
using System.Diagnostics;

namespace AcHost.Network;

/// <summary>Allows the server through Windows Firewall. Adding the rule needs one UAC prompt.</summary>
public static class Firewall
{
    private const string RuleName = "AC Host - AssettoServer";

    public static bool RuleExists()
    {
        var psi = new ProcessStartInfo("netsh", $"advfirewall firewall show rule name=\"{RuleName}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    /// <returns>true if the rule now exists; false if the user declined the UAC prompt or it failed.</returns>
    public static bool AddRule(string exePath)
    {
        // Delete first so a moved exe never leaves a stale rule behind.
        var args = $"/c netsh advfirewall firewall delete rule name=\"{RuleName}\" >nul 2>&1 & " +
                   $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow " +
                   $"program=\"{exePath}\" enable=yes profile=any";
        var psi = new ProcessStartInfo("cmd.exe", args)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var p = Process.Start(psi);
            p?.WaitForExit();
        }
        catch (Win32Exception)
        {
            return false; // UAC prompt declined
        }
        return RuleExists();
    }
}
