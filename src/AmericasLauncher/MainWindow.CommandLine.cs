// SPDX-License-Identifier: GPL-3.0-only
#if !AVALONIA
using System.Windows;
using System.Windows.Threading;
#endif
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Start a runner from a shortcut (issue #600), for example a non-Steam game in Steam for Remote Play:
//
//   AmericasLauncher.exe --play cnf-community --console x --exit-on-close
//
//   --play <runner>    cnf-original, cnf-community (larpcity), cnf-amd (larp-amd), cnf-gimzzy (gimzzy), lmb (Larp More Better), quickplay (the
//                      runner set up in Home's Quick Play), or the id of a runner on the Launch list: vodka, sandbar,
//                      victory-bogdy, custom, custom2, custom3, darner (legacy alias: nvidia), foxhound, revictory.
//   --console s|x      Series S or Series X, for CNF and Vodka. Only this start: the saved choice stays as it is.
//   --exit-on-close    Close the launcher when the game has exited, so Steam sees the session end (CNF and the
//                      runners on the Launch list; Darner, FoxHound and ReVIctory are started and the launcher stays).
//   --update           Vodka and Vodka-RDNA: download the newest source on the installed channel (Stable or
//                      Experimental) and build it when it changed, then start the game. A pinned version (Select
//                      Version) and a linked exe are started as they are.
//   --minimized        Start the launcher minimized. Only how it starts: nothing brings it back up by itself.
//   --tray             Start the launcher hidden, with an icon in the notification area (MainWindow.Tray.cs).
//                      Both also work without --play.
//   --close-on-start   Close the launcher once the game process has started (the runners on the Launch list and the
//                      Vodka family; CNF and the page runners keep the launcher open). Wins over --exit-on-close.
//
// It does what the Play button does (S/X in menu_style.ini, HDR, monitor placement, Before you launch ...), so a
// shortcut keeps working after Move CNF folder.
public partial class MainWindow
{
    private string? _argPlay;
    private string? _argConsole;
    private bool _argExitOnClose;
    private bool _argUpdate;
    private bool _argCloseOnStart;
    private bool _argGameStarted;

    /// <summary>Reads --play, --console, --exit-on-close, --update, --minimized, --tray and --close-on-start. Unknown arguments (the updater's own) are left alone.</summary>
    private void ReadCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i].Trim().ToLowerInvariant();
            string? Next() => i + 1 < args.Length ? args[++i].Trim() : null;
            if (arg is "--play" or "-play" or "/play") _argPlay = Next()?.ToLowerInvariant();
            else if (arg is "--console" or "-console" or "/console") _argConsole = Next()?.ToLowerInvariant() switch
            {
                "x" or "series-x" or "seriesx" => "x",
                "s" or "series-s" or "seriess" => "s",
                "ps5p" or "ps5-pro" => "ps5p",
                "hepc" or "high-end-pc" => "hepc",
                "low8" or "low-spec" => "low8",
                _ => null
            };
            else if (arg is "--exit-on-close" or "-exit-on-close" or "/exit-on-close") _argExitOnClose = true;
            else if (arg is "--update" or "-update" or "/update") _argUpdate = true;
            else if (arg is "--minimized" or "-minimized" or "/minimized") _argMinimized = true;   // MainWindow.Tray.cs
            else if (arg is "--tray" or "-tray" or "/tray") _argTray = true;
            else if (arg is "--close-on-start" or "-close-on-start" or "/close-on-start") _argCloseOnStart = true;
        }
        if (_argPlay != null)
            Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, PlayFromCommandLine);
    }

    /// <summary>A start from a shortcut: the self-update waits for the next normal start, so the game starts now.</summary>
    private bool StartedToPlay => _argPlay != null;

    private static CnfRunner? CommandLineCnf(string id) => id switch
    {
        "cnf-original" or "cnf:original" or "original-cnf" => CnfRunner.Original,
        "cnf-community" or "cnf:community" or "larpcity" or "community" => CnfRunner.Community,
        "cnf-amd" or "cnf:amd" or "larp-amd" => CnfRunner.Amd,
        "cnf-gimzzy" or "cnf:gimzzy" or "gimzzy" => CnfRunner.Gimzzy,
        _ => null
    };

    private Action<string>? _commandLineLog;

    private async void PlayFromCommandLine()
    {
        var id = _argPlay!;
        var startMessage = $"Started with --play {id}" + (_argConsole != null ? $" --console {_argConsole}" : "") + (_argExitOnClose ? " --exit-on-close" : "")
            + (_argUpdate ? " --update" : "") + (_argCloseOnStart ? " --close-on-start" : "") + ".";

        if (id == "quickplay")
        {
            if (OneClickCnf is { } quick) id = QuickCnfId(quick);
            else if (OneClickProfile is { } qp) id = qp.Id;
            else { CommandLineProblem("Quick Play is not set up yet. Set it up on Home first."); return; }
        }
        id = DarnerMigration.NormalizeId(id);
        _commandLineLog = _runnerLogs.WriterFor(RunnerLogKey(id));
        _commandLineLog(startMessage);
        if (id == "lmb") { await PlayLmbFromCommandLineAsync(); return; }

        if (CommandLineCnf(id) is { } cnf)
        {
            OpenCnfSection(cnf);
            if (!CnfInstalled) { CommandLineProblem($"{CnfDisplayName(cnf)} is not installed. Install it on the Larp Based page first."); return; }
            _argGameStarted = true;
            if (cnf == CnfRunner.Gimzzy || _argConsole == null) CnfPlay_Click(this, new RoutedEventArgs());
            else if (_argConsole == "x") CnfPlayX_Click(this, new RoutedEventArgs());
            else CnfPlayS_Click(this, new RoutedEventArgs());
            if (!_cnfRunning) _argGameStarted = false;   // Play did not start (busy, a missing .cmd ...): stay open
            return;
        }

        var profile = PageRunners().FirstOrDefault(p => SameId(p.Id, id))
                      ?? _launchProfiles.FirstOrDefault(p => SameId(p.Id, id))
                      ?? _profiles.FirstOrDefault(p => SameId(p.Id, id));
        if (profile == null || profile.IsAddItem)
        {
            CommandLineProblem($"There is no runner called '{id}'. Use cnf-original, cnf-community, cnf-amd, cnf-gimzzy, quickplay or a runner's id (vodka, sandbar, ...).");
            return;
        }
        if (!RunnerInstalled(profile)) { CommandLineProblem($"{profile.Name} is not installed. Install it in the launcher first."); return; }

        if (profile.IsPageRunner)
        {
            PageRunnerPrimary(profile);   // Darner, FoxHound and ReVIctory start from their own page
            return;
        }
        if (!ShowLaunchRunner(profile))
        {
            CommandLineProblem($"Could not select {profile.Name}. Open its card in the launcher and try again.");
            return;
        }
        if (_argUpdate && RunnerService.IsChannelRunner(profile) && !await UpdateFromCommandLineAsync(profile))
        {
            CommandLineProblem($"{profile.Name} could not be updated. Check the messages in the launcher.");
            return;
        }
        if (Selected != profile && !ShowLaunchRunner(profile))
        {
            CommandLineProblem($"Could not select {profile.Name}. Open its card in the launcher and try again.");
            return;
        }
        _argGameStarted = true;
        Launch_Click(this, new RoutedEventArgs());
        if (_launchCts == null) _argGameStarted = false;   // Launch did not start (Cancel in Before you launch ...): stay open
    }

    /// <summary>
    /// --update: the newest source on the installed channel, built when it changed (the same download and build as
    /// Install / Update). Returns false when the download or the build did not finish.
    /// </summary>
    private async Task<bool> UpdateFromCommandLineAsync(RunnerProfile profile)
    {
        var log = _runnerLogs.WriterFor(profile.Id);
        if (RunnerService.LinkedExe(profile) != null)
        {
            log("--update: Skipped. Using a linked executable.");
            return true;
        }
        var channel = VodkaSource.ReadState(RunnerService.SourceDir(profile)).Channel;
        if (channel == "") channel = VodkaSource.Stable;   // a source from before the channel was saved
        if (channel == VodkaSource.Version)
        {
            log("--update: Skipped. Launching the pinned version.");
            return true;
        }
        SetBusy(true);
        bool ok;
        try
        {
            ok = await _runners.UpdateVodkaSourceAsync(profile, channel, log);
            await RefreshVersionAsync();
        }
        catch (Exception ex)
        {
            log("ERROR: " + ex.Message);
            ok = false;
        }
        finally
        {
            SetBusy(false);
        }
        if (!ok) return false;
        if (!VodkaBuildPending(profile) && _runners.IsInstalled(profile))
        {
            log("--update: Up to date.");
            return true;
        }
        return RequireGamePaths() && await BuildRunnerAsync(profile);
    }

    /// <summary>The console for this start: --console wins over the saved choice, without changing it.</summary>
    private string? CommandLineConsoleFor(RunnerProfile profile) =>
        _argGameStarted && _argConsole != null && IsVodka(profile) ? _argConsole : null;

    private void CommandLineProblem(string message)
    {
        _commandLineLog?.Invoke("[!!] " + message);
        LocBox.Show(message, "Americas Launcher", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>With --close-on-start, the launcher closes once the game it started from the shortcut is running.</summary>
    private void CommandLineGameRunning()
    {
        if (!_argGameStarted || !_argCloseOnStart) return;
        _argGameStarted = false;   // nothing waits for the game's end any more
        _commandLineLog?.Invoke("--close-on-start: the game is running, so the launcher closes.");
        Dispatcher.BeginInvoke(DispatcherPriority.Background, Close);
    }

    /// <summary>With --exit-on-close, the launcher closes once the game it started from the shortcut has exited.</summary>
    private void CommandLineGameEnded()
    {
        if (!_argGameStarted) return;
        _argGameStarted = false;
        if (_argExitOnClose) Dispatcher.BeginInvoke(DispatcherPriority.Background, Close);
    }
}
