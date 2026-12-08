using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AcHost.Server;

/// <summary>Runs AssettoServer.exe hidden and forwards its console output.</summary>
public sealed partial class ServerProcess : IDisposable
{
    private Process? _process;

    public event Action<string>? Output;
    public event Action<int>? Exited;

    public bool IsRunning => _process is { HasExited: false };

    public void Start()
    {
        if (IsRunning) return;
        KillLeftovers();

        var psi = new ProcessStartInfo(ServerInstall.ExePath)
        {
            WorkingDirectory = ServerInstall.ServerDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data is { } line) Output?.Invoke(StripAnsi(line)); };
        p.ErrorDataReceived += (_, e) => { if (e.Data is { } line) Output?.Invoke(StripAnsi(line)); };
        p.Exited += (_, _) => Exited?.Invoke(SafeExitCode(p));
        p.Start();
        // Tie the server's life to ours, so a crash of AC Host can't leave it running.
        if (!KillOnExitJob.Add(p))
            Output?.Invoke("Note: the server could not be tied to AC Host; if AC Host crashes, it may keep running.");
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _process = p;
    }

    public void Stop()
    {
        var p = _process;
        _process = null;
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(5000);
            }
        }
        catch (InvalidOperationException) { }
        p.Dispose();
    }

    /// <summary>A server left over from a crashed session would keep the ports busy.
    /// Rare since servers run in <see cref="KillOnExitJob"/>, but kept as a fallback.</summary>
    private static void KillLeftovers()
    {
        foreach (var p in Process.GetProcessesByName("AssettoServer"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(ServerInstall.ExePath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(5000);
                }
            }
            catch (Exception) { /* not ours or no access */ }
            finally { p.Dispose(); }
        }
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    private static string StripAnsi(string s) => Ansi().Replace(s, "");

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Ansi();

    public void Dispose() => Stop();
}
