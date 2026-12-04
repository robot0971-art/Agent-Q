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

    /// <summary>
    /// Kills the process tree rooted at <paramref name="processId"/>.
    /// Returns true when the root process is no longer running.
    /// </summary>
    public static async Task<bool> KillAsync(int processId, CancellationToken ct = default)
    {
        if (processId <= 0)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            await TryTaskKillAsync(processId, ct);
        }

        if (IsAlive(processId))
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(ct);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // The process exited in the meantime or cannot be terminated; the final check reports it.
            }
        }

        return !IsAlive(processId);
    }

    private static async Task TryTaskKillAsync(int processId, CancellationToken ct)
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

        Process? taskkill;
        try
        {
            taskkill = Process.Start(startInfo);
        }
        catch (Win32Exception)
        {
            return;
        }

        if (taskkill == null)
        {
            return;
        }

        using (taskkill)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TaskKillTimeout);
            var stdout = taskkill.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var stderr = taskkill.StandardError.ReadToEndAsync(timeoutCts.Token);
            try
            {
                await taskkill.WaitForExitAsync(timeoutCts.Token);
                await Task.WhenAll(stdout, stderr);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // taskkill hung; stop it and let the caller fall back to Process.Kill.
                try
                {
                    taskkill.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                }
            }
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
