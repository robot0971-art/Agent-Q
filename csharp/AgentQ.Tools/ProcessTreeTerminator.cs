using System.ComponentModel;
using System.Diagnostics;

namespace AgentQ.Tools;

/// <summary>
/// Terminates a process together with all of its descendants.
/// </summary>
/// <remarks>
/// On Windows, <see cref="Process.Kill(bool)"/> with <c>entireProcessTree: true</c> can leave a
/// grandchild running when an intermediate process disappears before its children are found
/// (for example powershell -> npm.cmd -> cmd -> node npm-cli -> cmd -> node server.js leaves
/// <c>node server.js</c> alive). <c>taskkill /T</c> collects the whole tree before terminating it,
/// so Windows uses taskkill first and falls back to <see cref="Process.Kill(bool)"/>.
/// </remarks>
public static class ProcessTreeTerminator
{
    private static readonly TimeSpan TaskKillTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan FallbackExitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Kills the process tree rooted at <paramref name="processId"/>.
    /// Returns true when the root process is no longer running.
    /// </summary>
    public static bool Kill(int processId)
    {
        if (processId <= 0)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            TryTaskKill(processId);
        }

        if (IsAlive(processId))
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                process.Kill(entireProcessTree: true);
                process.WaitForExit(FallbackExitTimeout);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // The process exited in the meantime or cannot be terminated; the final check reports it.
            }
        }

        return !IsAlive(processId);
    }

    /// <summary>
    /// Kills the process tree off the calling thread. See <see cref="Kill(int)"/>.
    /// </summary>
    public static Task<bool> KillAsync(int processId, CancellationToken ct = default) =>
        Task.Run(() => Kill(processId), ct);

    private static void TryTaskKill(int processId)
    {
        var startInfo = new ProcessStartInfo
        {
            // Full path: taskkill must not be resolved from the current directory.
            FileName = Path.Combine(Environment.SystemDirectory, "taskkill.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("/PID");
        startInfo.ArgumentList.Add(processId.ToString());
        startInfo.ArgumentList.Add("/T");
        startInfo.ArgumentList.Add("/F");

        try
        {
            using var taskkill = Process.Start(startInfo);
            if (taskkill == null)
            {
                return;
            }

            // Drain the redirected output so taskkill never blocks on a full pipe.
            _ = taskkill.StandardOutput.ReadToEndAsync();
            _ = taskkill.StandardError.ReadToEndAsync();
            if (!taskkill.WaitForExit(TaskKillTimeout))
            {
                // taskkill hung; stop it and let the caller fall back to Process.Kill.
                taskkill.Kill();
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
        }
    }

    private static bool IsAlive(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }
}
