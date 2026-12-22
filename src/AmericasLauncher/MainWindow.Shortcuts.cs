// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
#if !AVALONIA
using System.Windows;
using System.Windows.Controls;
#endif
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// The Shortcut button beside Launch (and beside Play on a CNF page) writes a Desktop and/or Start menu shortcut that
// starts this launcher with --play for the runner shown (MainWindow.CommandLine.cs):
//
//   "...\AmericasLauncher.exe" --play vodka --console x --exit-on-close [--tray | --close-on-start]
//
// "Keep the launcher minimized" sets the shortcut's own Run: Minimized; "Start the launcher in the tray" adds --tray
// (and greys out the first). "Close the launcher once the game has started" adds --close-on-start and greys out
// "Close the launcher when the game exits" (MainWindow.CommandLine.cs, MainWindow.Tray.cs).
// Its icon is the game's own Xbox logo (xbs_logo_*.png next to the game exe), turned into an .ico once per shortcut.
public partial class MainWindow
{
    private const string ShortcutCaption = "Create shortcut";

    /// <summary>Beside Launch: the runner the panel shows (Launch list or a Vodka family card).</summary>
    private void LaunchShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsAddItem: false } p) return;
        var console = IsVodka(p) ? ConsoleModeFor(p) : null;   // --console only reaches the Vodka family
        CreatePlayShortcut(p.Id, p.Name, console, closeApplies: !p.IsPageRunner, closeOnStartApplies: !p.IsPageRunner);
    }

    /// <summary>Beside Play on a CNF page: the CNF version shown, with the console its switch shows.</summary>
    private void CnfShortcut_Click(object sender, RoutedEventArgs e)
    {
        var runner = CnfActive;
        var console = runner == CnfRunner.Gimzzy ? null : CnfSelectedIsX() ? "x" : "s";   // Gimzzy keeps its own choice
        // CNF runs through its script window, so there is no point at which the game has started: no --close-on-start.
        CreatePlayShortcut(CnfPlayId(runner), CnfDisplayName(runner), console, closeApplies: true, closeOnStartApplies: false);
    }

    private static string CnfPlayId(CnfRunner runner) => runner switch
    {
        CnfRunner.Community => "cnf-community",
        CnfRunner.Amd => "cnf-amd",
        CnfRunner.Gimzzy => "cnf-gimzzy",
        _ => "cnf-original"
    };

    /// <summary>The game name for shortcut names: the one set for Steam, else the default.</summary>
    private string ShortcutGameName() =>
        (_config.SteamGameName ?? "").Trim() is { Length: > 0 } game ? game : "Grand Theft Auto 6";

    private void CreatePlayShortcut(string id, string runnerName, string? console, bool closeApplies, bool closeOnStartApplies)
    {
        var exe = SteamExe();   // the AppImage file, not its temporary mount
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            LocBox.Show("Could not determine the launcher executable path.", ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var game = ShortcutGameName();
        string NameFor(bool withRunner) => withRunner ? $"{game} - ({runnerName})" : game;

        // 1) Where, and how the launcher behaves.
        CheckBox Box(string text, bool on) => new()
        {
            Content = text, IsChecked = on, Margin = new Thickness(0, 0, 0, 8), FontSize = 13, Foreground = ThemeBrushes.Get("Text.Primary")
        };
        var desktopBox = Box("Desktop", true);
        var startBox = Box(OperatingSystem.IsLinux() ? "Applications menu" : "Start menu", true);
        var runnerNameBox = Box("Put the runner's name in the shortcut's name", _config.ShortcutRunnerInName);
        runnerNameBox.ToolTip = "Off: the shortcut is named after the game only. A shortcut for another runner then gets the same name and replaces it.";
        var minimizedBox = Box("Keep the launcher minimized", true);
        var trayBox = Box("Start the launcher in the tray", false);
        var closeOnStartBox = Box("Close the launcher once the game has started", false);
        closeOnStartBox.Visibility = closeOnStartApplies ? Visibility.Visible : Visibility.Collapsed;
        var closeBox = Box("Close the launcher when the game exits", true);
        closeBox.Visibility = closeApplies ? Visibility.Visible : Visibility.Collapsed;
        // The tray already keeps the launcher out of sight; closing once the game has started leaves nothing to close at its end.
        void Grey()
        {
            minimizedBox.IsEnabled = trayBox.IsChecked != true;
            closeBox.IsEnabled = closeOnStartBox.IsChecked != true;
        }
        trayBox.Click += (_, _) => Grey();
        closeOnStartBox.Click += (_, _) => Grey();

        var ok = new Button { Content = "Create", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(18, 8, 18, 8), IsDefault = true };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var win = NewDialog(ShortcutCaption, 480, 400);
        win.SizeToContent = SizeToContent.Height;
        var picked = false;
        ok.Click += (_, _) =>
        {
            if (desktopBox.IsChecked != true && startBox.IsChecked != true)
            {
                LocBox.Show(win, "Choose the Desktop, the Start menu or both.", ShortcutCaption, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            picked = true;
            win.Close();
        };
        var title = Txt($"\"{NameFor(runnerNameBox.IsChecked == true)}\"", 14, "Text.Heading");
        runnerNameBox.Click += (_, _) => title.Text = $"\"{NameFor(runnerNameBox.IsChecked == true)}\"";
        win.Content = DialogLayout(new UIElement[]
        {
            title,
            Txt("Starts the game with this runner, the same as pressing Launch or Play here. Put it on:"),
            desktopBox,
            startBox,
            runnerNameBox,
            Txt("While the game runs:", 13, "Text.Heading"),
            minimizedBox,
            trayBox,
            closeOnStartBox,
            closeBox
        }, ok, cancel);
        win.ShowDialog();
        if (!picked) return;

        // 2) The shortcut(s).
        var withRunner = runnerNameBox.IsChecked == true;
        if (_config.ShortcutRunnerInName != withRunner)
        {
            _config.ShortcutRunnerInName = withRunner;
            _configService.Save(_config);
        }
        var name = NameFor(withRunner);
        var tray = trayBox.IsChecked == true;
        var minimized = !tray && minimizedBox.IsChecked == true;
        var closeOnStart = closeOnStartApplies && closeOnStartBox.IsChecked == true;
        var args = $"--play {id}"
                   + (console != null ? $" --console {console}" : "")
                   + (closeOnStart ? " --close-on-start" : closeApplies && closeBox.IsChecked == true ? " --exit-on-close" : "")
                   + (tray ? " --tray" : "");
        var log = _runnerLogs.WriterFor(RunnerLogKey(id));
        var icon = ShortcutIcon(log);
        var fileName = SafeFileName(name) + (OperatingSystem.IsLinux() ? ".desktop" : ".lnk");

        var folders = new List<string>();
        if (desktopBox.IsChecked == true) folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        if (startBox.IsChecked == true) 
#if AVALONIA
            folders.Add(ShortcutService.MenuFolder);
#else
            folders.Add(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
#endif

        var made = new List<string>();
        var errors = new List<string>();
        foreach (var folder in folders.Where(f => f.Length > 0))
        {
            var path = Path.Combine(folder, fileName);
            try
            {
                ShortcutService.CreateLink(path, exe, args, Path.GetDirectoryName(exe) ?? "", icon,
                    $"Starts {game} with {runnerName} through Americas Launcher.", minimized);
                made.Add(path);
                log($"Shortcut: {path} -> \"{exe}\" {args}");
            }
            catch (Exception ex)
            {
                errors.Add($"{path}: {ex.Message}");
                log($"[!!] Shortcut not written: {path}: {ex.Message}");
            }
        }

        var lines = new List<string>();
        if (made.Count > 0) lines.Add("Shortcut created:\n" + string.Join("\n", made));
        if (errors.Count > 0) lines.Add("Could not create:\n" + string.Join("\n", errors));
        LocBox.Show(string.Join("\n\n", lines), ShortcutCaption, MessageBoxButton.OK,
            errors.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
    }

    /// <summary>
    /// The game's Xbox logo as an .ico in the launcher's data folder (made again each time, so a game update's logo is
    /// used). Null when the logo is not found or cannot be read: the shortcut then shows the launcher's own icon.
    /// </summary>
    private string? ShortcutIcon(Action<string> log)
    {
        var logo = ShortcutService.FindGameLogo(GameImageFolders());
        if (logo == null)
        {
            log("Shortcut: the game's xbs_logo_*.png was not found; the launcher's icon is used.");
            return null;
        }
        var ico = Path.Combine(Paths.Root, "shortcuts", OperatingSystem.IsLinux() ? "game.png" : "game.ico");
        try
        {
            ShortcutService.WriteIcon(logo, ico);
            return ico;
        }
        catch (Exception ex)
        {
            log($"[!!] Shortcut icon not made from {logo}: {ex.Message}");
            return File.Exists(ico) ? ico : null;
        }
    }

    /// <summary>Where the game keeps its xbs_*.png images: beside the game exe, else in the game folder (or its "game").</summary>
    private string?[] GameImageFolders()
    {
        var exeDir = string.IsNullOrWhiteSpace(_config.GameExe) ? null : Path.GetDirectoryName(_config.GameExe);
        var folder = string.IsNullOrWhiteSpace(_config.GameFolder) ? null : _config.GameFolder;
        return [exeDir, folder, folder == null ? null : Path.Combine(folder, "game")];
    }

    private static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => bad.Contains(c) ? '-' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length > 0 ? safe : "Americas Launcher";
    }
}
