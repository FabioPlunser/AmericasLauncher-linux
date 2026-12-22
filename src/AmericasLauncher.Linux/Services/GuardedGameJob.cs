// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;

namespace AmericasLauncher.Services;

/// <summary>
/// Linux stand-in for the Windows job object: tracks the started command and every process of the runner's exe, so a
/// relaunch from inside the game still counts as running and its saves stay locked.
/// </summary>
internal sealed class GuardedGameJob : IDisposable
{
    private Process? _process;
    private string? _exe;
    private volatile bool _running;

    internal StreamWriter? Input { get; private set; }
    internal bool CanRelease => !_running;

    internal Process Start(ProcessStartInfo start)
    {
        start.Environment.TryGetValue("AL_EXE", out _exe);
        var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidOperationException("Failed to start the process.");
        }
        catch
        {
            process.Dispose();
            throw;
        }
        _process = process;
        if (start.RedirectStandardInput) Input = process.StandardInput;
        _running = true;
        return process;
    }

    private bool AnyRunning()
    {
        if (_process is { HasExited: false }) return true;
        if (_exe == null) return false;
        var found = Proton.FindExeProcesses(_exe);
        foreach (var p in found) p.Dispose();
        return found.Count > 0;
    }

    internal async Task WaitForExitAsync()
    {
        if (_process != null) await _process.WaitForExitAsync().ConfigureAwait(false);
        // A relaunch shows up a moment after the first process ends: look twice before calling it over.
        for (var quiet = 0; quiet < 2;)
        {
            await Task.Delay(500).ConfigureAwait(false);
            quiet = AnyRunning() ? 0 : quiet + 1;
        }
        _running = false;
    }

    internal void Stop()
    {
        try { _process?.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* it has exited */ }
        if (_exe == null) return;
        foreach (var p in Proton.FindExeProcesses(_exe))
            using (p)
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { /* it has exited */ }
    }

    public void Dispose()
    {
        try { Input?.Dispose(); }
        catch (IOException) { /* the game closed its end */ }
    }
}
