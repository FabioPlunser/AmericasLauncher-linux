// SPDX-License-Identifier: GPL-2.0-only
#if !AVALONIA
using System.Windows;
using System.Windows.Threading;
#endif
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    private readonly RunnerLogService _runnerLogs = new();

    private void BindRunnerConsole(RunnerPanel panel)
    {
        var runnerKey = panel switch
        {
            RunnerPanel.Profile => Selected?.Id,
            RunnerPanel.Cnf => PlayKey(CnfActive),
            RunnerPanel.Lmb => "lmb",
            RunnerPanel.FoxHound => null,
            _ => throw new ArgumentOutOfRangeException(nameof(panel))
        };

        var usesExternalConsole = panel == RunnerPanel.FoxHound;
        PageRunnerEmptyState.Visibility = usesExternalConsole ? Visibility.Visible : Visibility.Collapsed;
        RunnerConsole.Visibility = usesExternalConsole ? Visibility.Collapsed : Visibility.Visible;
        RunnerConsole.BindLog(runnerKey == null ? null : _runnerLogs.Get(runnerKey));
    }

    private void StartLogTimer()
    {
        RunnerConsole.SendRequested += SendRunnerInput;
        RunnerConsole.ExportRequested += ExportLog;

        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            // Each visible view reads independently, even when the session and card share the same log.
            var busy = RunnerConsole.RefreshLog();
            busy |= SessionLogBox.RefreshLog();
            var interval = TimeSpan.FromMilliseconds(busy ? 50 : 250);
            if (timer.Interval != interval) timer.Interval = interval;
        };
        timer.Start();
        Closed += (_, _) => timer.Stop();
    }

    private void SendRunnerInput(string key, string text)
    {
        // CNF prompts accept an empty line to select the default. LMB ignores it.
        if (key == "lmb" && string.IsNullOrWhiteSpace(text)) return;
        var log = _runnerLogs.WriterFor(key);
        log($"> {text}");
        if (!TrySendRunnerInput(key, text)) log("(Nothing is running that can receive this.)");
    }

    private bool TrySendRunnerInput(string key, string text)
    {
        if (key == "lmb") return LmbProcess.SendLine(text);
        var send = key switch
        {
            "darner" => _darnerSend,
            "revictory" => _reviSend,
            // Configure locks the CNF card. During play the user can browse other cards.
            _ when SessionCnf(key) is { } cnf => cnf == (_cnfPlaying ?? CnfActive) ? _cnfSend : null,
            _ => _launchProfile?.Id == key ? _sendLogInput : null
        };
        if (send == null) return false;
        send(text);
        return true;
    }

    // Shortcuts, the runtime manifest and mod installers use aliases for some play-time keys.
    internal static string RunnerLogKey(string id) => id switch
    {
        "original" => PlayKey(CnfRunner.Original),
        "amd" => PlayKey(CnfRunner.Amd),
        _ => CommandLineCnf(id) is { } cnf ? PlayKey(cnf) : DarnerMigration.NormalizeId(id)
    };

    private RunnerLog ModLog(string name) => _runnerLogs.Get(name switch
    {
        "Larpcity (Community)" => PlayKey(CnfRunner.Community),
        "Original CNF" => PlayKey(CnfRunner.Original),
        "Larp More Better" => "lmb",
        "Project-Kovak" => "kovak",
        "VIctory - Bogdy" => "victory-bogdy",
        _ => RunnerLogKey(name.ToLowerInvariant())
    });
}
