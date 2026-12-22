using System.IO;
#if !AVALONIA
using System.Windows;
#endif
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Settings > Steam. "Add your runner to steam" writes a non-Steam shortcut that starts this launcher. Whichever runner
// the launcher starts (vodka.exe, larp.exe, ...) is then a child of that shortcut, so the Steam overlay applies to it.
//
// "Play in Steam starts" picks what that shortcut does:
//   - Americas Launcher only: the launcher opens as usual (no launch options). Its name is the game name when "Show game
//     name in Steam" is on; otherwise it is "Americas Launcher".
//   - a runner: launch options --play <id> [--console s|x] [--close-on-start | --exit-on-close] [--tray]
//     (MainWindow.CommandLine.cs; switches on the page: tray and exit-on-close on by default, close-on-start off and,
//     when on, exit-on-close greyed out), so Play in
//     Steam starts the game. Its name is "<game name> - (<runner>)", as the Desktop shortcut's; its icon and library art (cover, wide capsule,
//     hero) are made from the game's own xbs_logo / xbs_splash images. Each runner gets its own shortcut, and the
//     launcher-only one is kept.
public partial class MainWindow
{
    private const string SteamLauncherName = "Americas Launcher";

    /// <summary>One choice in "Play in Steam starts": the launcher alone (Id ""), a CNF version or a runner.</summary>
    private sealed record SteamRunnerChoice(string Id, string Name, bool HasConsole, bool CloseOnStart)
    {
        public override string ToString() => Name;
    }

    private bool _steamFilling;

    /// <summary>The name Steam shows for the shortcut.</summary>
    private string SteamShortcutName()
    {
        var game = (_config.SteamGameName ?? "").Trim();
        return _config.SteamShowGameName && game.Length > 0 ? game : SteamLauncherName;
    }

    // An AppImage runs from a temporary mount: the shortcut has to name the AppImage file itself.
    private static string SteamExe() => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } image
        ? image : Environment.ProcessPath ?? "";

    private void SteamAddRunner_Click(object sender, RoutedEventArgs e)
    {
        var steam = SteamShortcuts.SteamDir();
        if (steam == null)
        {
            MessageBox.Show("Steam was not found on this computer. A Flatpak Steam is not supported: it cannot start programs outside its sandbox.",
                "Add to Steam", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (SteamShortcuts.IsRunning())
        {
            MessageBox.Show("Close Steam first, then try again. Steam rewrites its shortcut file while it runs, so the change would be lost.",
                "Add to Steam", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var exe = SteamExe();
        if (string.IsNullOrWhiteSpace(exe))
        {
            LocBox.Show("Could not determine the launcher executable path.",
                "Add to Steam", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dir = Path.GetDirectoryName(exe) ?? "";

        var choice = SteamRunnerBox.SelectedItem as SteamRunnerChoice;
        string name, options, icon = "";
        if (choice == null || choice.Id.Length == 0)
        {
            // The launcher alone, as before: no launch options; the runner is picked or started inside it.
            name = SteamShortcutName();
            options = "";
        }
        else
        {
            name = $"{ShortcutGameName()} - ({choice.Name})";   // as the Desktop shortcut
            // Closed after the game, so Steam sees it end (playtime, Playing); in the tray while it runs.
            options = $"--play {choice.Id}"
                      + (choice.HasConsole ? $" --console {(_config.SteamConsole == "s" ? "s" : "x")}" : "")
                      + (choice.CloseOnStart && _config.SteamCloseOnStart ? " --close-on-start" : _config.SteamExitOnClose ? " --exit-on-close" : "")
                      + (_config.SteamTray ? " --tray" : "");
            icon = ShortcutIcon(_runnerLogs.WriterFor(RunnerLogKey(choice.Id))) ?? "";
        }
        var result = SteamShortcuts.AddShortcut(steam, "\"" + exe + "\"", "\"" + dir + "\"", name, options, icon);

        var lines = new List<string>();
        if (result.Added > 0) lines.Add($"Added \"{name}\" to {result.Added} Steam account(s).");
        if (result.Updated > 0) lines.Add($"Updated \"{name}\" in {result.Updated} Steam account(s).");
        if (result.Added == 0 && result.Updated == 0 && result.Errors.Count == 0) lines.Add("No Steam account folder was found.");
        lines.AddRange(result.Errors);
        if (choice is { Id.Length: > 0 } && result.ConfigDirs.Count > 0)
        {
            var art = WriteSteamArt(result.AppId, result.ConfigDirs, _runnerLogs.WriterFor(RunnerLogKey(choice.Id)));
            if (art != null) lines.Add(art);
        }
        if (result.Added > 0 || result.Updated > 0) lines.Add("Start Steam again to see it in your library.");
        MessageBox.Show(string.Join(Environment.NewLine, lines), "Add to Steam",
            MessageBoxButton.OK, result.Errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    /// <summary>
    /// Steam's library images for the shortcut, cut from the game's splash: cover (600x900), wide capsule (920x430) and
    /// hero (1920x620), in each account's config\grid named by the shortcut's app id. A problem line, or null when done.
    /// </summary>
    private string? WriteSteamArt(uint appId, List<string> configDirs, Action<string> log)
    {
        var splash = ShortcutService.FindGameSplash(GameImageFolders());
        if (splash == null)
        {
            log("Steam: the game's xbs_splash.png was not found; no library art.");
            return "The game's splash image was not found, so Steam shows its own library art.";
        }
        var made = 0;
        foreach (var config in configDirs)
        {
            var grid = Path.Combine(config, "grid");
            try
            {
                ShortcutService.WriteCover(splash, Path.Combine(grid, $"{appId}p.png"), 600, 900);
                ShortcutService.WriteCover(splash, Path.Combine(grid, $"{appId}.png"), 920, 430);
                ShortcutService.WriteCover(splash, Path.Combine(grid, $"{appId}_hero.png"), 1920, 620);
                made++;
                log($"Steam: library art written to {grid} ({appId}).");
            }
            catch (Exception ex)
            {
                log($"[!!] Steam: library art not written to {grid}: {ex.Message}");
            }
        }
        return made == configDirs.Count ? null : "The library art could not be written for every account (see the log).";
    }

    // ---- Play in Steam starts ------------------------------------------------------------------------------------

    /// <summary>The choices: the launcher alone, then each installed CNF version and runner.</summary>
    private List<SteamRunnerChoice> SteamRunnerChoices(bool installedOnly)
    {
        var list = new List<SteamRunnerChoice> { new("", "Americas Launcher only", false, false) };
        foreach (var cnf in new[] { CnfRunner.Original, CnfRunner.Community, CnfRunner.Amd, CnfRunner.Gimzzy })
        {
            var id = CnfPlayId(cnf);
            if (installedOnly ? CnfFilesPresentIn(CnfFolderFor(cnf)) : SameId(id, _config.SteamRunnerId))
                list.Add(new(id, CnfDisplayName(cnf), cnf != CnfRunner.Gimzzy, false));   // CNF: no --close-on-start
        }
        foreach (var p in _profiles ?? [])
        {
            if (p.IsAddItem || list.Any(c => SameId(c.Id, p.Id))) continue;
            if (installedOnly ? !RunnerInstalled(p) : !SameId(p.Id, _config.SteamRunnerId)) continue;
            list.Add(new(p.Id, p.Name, IsVodka(p), !p.IsPageRunner));
        }
        return list;
    }

    /// <summary>Fills the list and selects the saved choice. At start only the saved one is listed (no install checks yet).</summary>
    private void FillSteamRunnerBox(bool installedOnly)
    {
        if (SteamRunnerBox == null || _config == null) return;
        _steamFilling = true;
        try
        {
            var choices = SteamRunnerChoices(installedOnly);
            if (choices.All(c => !SameId(c.Id, _config.SteamRunnerId)))
                choices.AddRange(SteamRunnerChoices(installedOnly: false).Where(c => SameId(c.Id, _config.SteamRunnerId)));
            SteamRunnerBox.ItemsSource = choices;
            SteamRunnerBox.SelectedItem = choices.FirstOrDefault(c => SameId(c.Id, _config.SteamRunnerId)) ?? choices[0];
            SteamConsoleBox.SelectedIndex = _config.SteamConsole == "s" ? 1 : 0;
            SteamTrayToggle.IsChecked = _config.SteamTray;
            SteamExitOnCloseToggle.IsChecked = _config.SteamExitOnClose;
            SteamCloseOnStartToggle.IsChecked = _config.SteamCloseOnStart;
        }
        finally { _steamFilling = false; }
        SteamUpdateRunnerRows();
    }

    private void SteamRunnerBox_DropDownOpened(object? sender, EventArgs e) => FillSteamRunnerBox(installedOnly: true);

    private void SteamRunner_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_steamFilling || _config is null || SteamRunnerBox.SelectedItem is not SteamRunnerChoice choice) return;
        SteamUpdateRunnerRows();
        if (_config.SteamRunnerId == choice.Id) return;
        _config.SteamRunnerId = choice.Id;
        _configService.Save(_config);
    }

    private void SteamConsole_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_steamFilling || _config is null || SteamConsoleBox == null) return;
        var console = SteamConsoleBox.SelectedIndex == 1 ? "s" : "x";
        if (_config.SteamConsole == console) return;
        _config.SteamConsole = console;
        _configService.Save(_config);
    }

    /// <summary>Start in the tray, Close once the game has started, and Close when the game exits.</summary>
    private void SteamSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (SteamTrayToggle == null || SteamExitOnCloseToggle == null || SteamCloseOnStartToggle == null) return;
        SteamUpdateLabels();
        if (_steamFilling || _config is null) return;
        var tray = SteamTrayToggle.IsChecked == true;
        var exit = SteamExitOnCloseToggle.IsChecked == true;
        var closeOnStart = SteamCloseOnStartToggle.IsChecked == true;
        if (_config.SteamTray == tray && _config.SteamExitOnClose == exit && _config.SteamCloseOnStart == closeOnStart) return;
        _config.SteamTray = tray;
        _config.SteamExitOnClose = exit;
        _config.SteamCloseOnStart = closeOnStart;
        _configService.Save(_config);
    }

    /// <summary>The console only shows for a runner that reads it; the switches for any runner (not the launcher alone).</summary>
    private void SteamUpdateRunnerRows()
    {
        if (SteamConsoleRow == null || SteamTrayRow == null || SteamExitOnCloseRow == null || SteamCloseOnStartRow == null) return;
        var choice = SteamRunnerBox?.SelectedItem as SteamRunnerChoice;
        var runner = choice is { Id.Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        SteamConsoleRow.Visibility = choice?.HasConsole == true ? Visibility.Visible : Visibility.Collapsed;
        SteamTrayRow.Visibility = runner;
        SteamCloseOnStartRow.Visibility = choice?.CloseOnStart == true ? Visibility.Visible : Visibility.Collapsed;
        SteamExitOnCloseRow.Visibility = runner;
        // Close when the game exits is greyed out only while close-on-start is shown and on.
        if (SteamExitOnCloseToggle != null)
            SteamExitOnCloseToggle.IsEnabled = choice?.CloseOnStart != true || SteamCloseOnStartToggle?.IsChecked != true;
    }

    /// <summary>The switches show ON or OFF in their text (the XAML text is only the start value).</summary>
    private void SteamUpdateLabels()
    {
        if (SteamShowGameNameToggle == null) return;
        SteamShowGameNameToggle.Content = SteamShowGameNameToggle.IsChecked == true ? "Show game name in Steam: ON" : "Show game name in Steam: OFF";
        if (SteamTrayToggle != null)
            SteamTrayToggle.Content = SteamTrayToggle.IsChecked == true ? "Start the launcher in the tray: ON" : "Start the launcher in the tray: OFF";
        if (SteamCloseOnStartToggle != null)
            SteamCloseOnStartToggle.Content = SteamCloseOnStartToggle.IsChecked == true
                ? "Close the launcher once the game has started: ON" : "Close the launcher once the game has started: OFF";
        if (SteamExitOnCloseToggle != null)
        {
            SteamExitOnCloseToggle.Content = SteamExitOnCloseToggle.IsChecked == true
                ? "Close the launcher when the game exits: ON" : "Close the launcher when the game exits: OFF";
        }
        SteamUpdateRunnerRows();   // closing once the game has started leaves nothing to close when it exits
    }

    private void SteamShowGameName_Changed(object sender, RoutedEventArgs e)
    {
        if (_config is null) return;
        var enabled = SteamShowGameNameToggle.IsChecked == true;
        SteamUpdateLabels();
        if (_config.SteamShowGameName == enabled) return;
        _config.SteamShowGameName = enabled;
        _configService.Save(_config);
    }

    private void SteamGameName_Changed(object sender, TextChangedEventArgs e)
    {
        if (_config is null || SteamGameNameBox is null) return;
        var text = (SteamGameNameBox.Text ?? "").Trim();
        if (_config.SteamGameName == text) return;
        _config.SteamGameName = text;
        _configService.Save(_config);
    }
}
