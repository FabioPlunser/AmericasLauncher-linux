// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
#if !AVALONIA
using System.Windows;
using System.Windows.Controls;
#endif
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>VIctory - Bogdy as a ready-made package (BogdyPackage): install, check for updates and play with PLAY.cmd.</summary>
public partial class MainWindow
{
    private bool _bogdyBusy;
    private void BogdyLog(string message) => _runnerLogs.Get("victory-bogdy").Write(message);

    /// <summary>Install / Update: downloads the newest v-release and unpacks it into the VIctoryBogdy folder.</summary>
    private async void BogdyInstallLast_Click(object sender, RoutedEventArgs e)
    {
        BogdyInstallMenu.IsOpen = false;
        await BogdyInstallAsync(null);
    }

    private async void BogdyInstallSelect_Click(object sender, RoutedEventArgs e)
    {
        BogdyInstallMenu.IsOpen = false;
        if (_bogdyBusy || _launchCts != null) return;
        IReadOnlyList<BogdyPackage.Release> releases;
        try { releases = await BogdyPackage.ListAsync(); }
        catch (Exception ex)
        {
            BogdyLog("Could not load releases: " + ex.Message);
            return;
        }
        if (releases.Count == 0)
        {
            LocBox.Show("No release with a zip was found on the release page.", "VIctory - Bogdy", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var installed = BogdyPackage.InstalledTag;
        var win = NewDialog("Select Version - VIctory - Bogdy", 560, 560);
        var list = new StackPanel();
        foreach (var release in releases)
        {
            var label = release.Tag + (string.Equals(release.Tag, installed, StringComparison.OrdinalIgnoreCase) ? "  (installed)" : "");
            var button = new Button
            {
                Content = label,
                Style = (Style)FindResource("SecondaryButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 8, 14, 8),
                Margin = new Thickness(0, 0, 0, 6),
            };
            button.Click += async (_, _) =>
            {
                win.Close();
                await BogdyInstallAsync(release);
            };
            list.Children.Add(button);
        }
        var scroll = new ScrollViewer { Content = list, Height = 410, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var close = new Button { Content = "Close", Style = (Style)FindResource("SecondaryButton"), Padding = new Thickness(18, 8, 18, 8), IsCancel = true };
        win.Content = DialogLayout(new UIElement[] { Txt("Choose a VIctory - Bogdy release to install:", 14, "Text.Heading"), scroll }, close);
        win.ShowDialog();
    }

    /// <summary>Installs the chosen release, or the newest one when none is chosen.</summary>
    private async Task BogdyInstallAsync(BogdyPackage.Release? chosen)
    {
        if (_bogdyBusy || _launchCts != null) return;
        if (!RequireGamePaths()) return;
        _bogdyBusy = true;
        SetBusy(true);
        try
        {
            var release = chosen ?? (await BogdyPackage.ListAsync()).FirstOrDefault();
            if (release == null)
            {
                BogdyLog("[!!] No release with a zip was found.");
                return;
            }
            BogdyLog($"=== Installing release {release.Tag} ===");
            await BogdyPackage.InstallAsync(release, _config.GameFolder, BogdyLog);
            UpdateBogdyCard(release.Tag);
            BogdyLog($"[ok] Installed release {release.Tag} in {BogdyPackage.Root}.");
        }
        catch (Exception ex)
        {
            BogdyLog("[!!] Installation failed: " + ex.Message);
        }
        finally
        {
            _bogdyBusy = false;
            SetBusy(false);
            UpdateRunnerLegendAndButtons(Selected);
        }
    }

    /// <summary>Check for updates: compares the newest v-release with the installed tag. Nothing is downloaded.</summary>
    private async Task BogdyCheckAsync()
    {
        if (_bogdyBusy) return;
        _bogdyBusy = true;
        try
        {
            var latest = (await BogdyPackage.ListAsync()).FirstOrDefault();
            UpdateBogdyCard(latest?.Tag);
            var installed = BogdyPackage.InstalledTag;
            if (latest == null) BogdyLog("No release with a zip was found.");
            else if (installed == null) BogdyLog($"Latest release: {latest.Tag}. Click Install to download it.");
            else if (installed == latest.Tag) BogdyLog($"Up to date ({installed}).");
            else BogdyLog($"A new release is available ({installed} -> {latest.Tag}). Click Install / Update.");
        }
        catch (Exception ex)
        {
            BogdyLog("Could not check for updates: " + ex.Message);
        }
        finally
        {
            _bogdyBusy = false;
        }
    }

    /// <summary>The Install, Check for updates and console buttons of VIctory - Bogdy. Build, Update Source and Runtime are not used.</summary>
    private void ApplyBogdyButtons(RunnerProfile profile)
    {
        ApplyVodkaConsoleThumb(ConsoleModeFor(profile) != "x");
        RuntimeButton.Visibility = Visibility.Collapsed;
        VodkaNoteBorder.Visibility = Visibility.Collapsed;
        VodkaFirstLaunchCard.Visibility = Visibility.Collapsed;
        UpdateSourceButton.Visibility = Visibility.Collapsed;
        VodkaBuildDot.Visibility = Visibility.Collapsed;
        VodkaCheckButton.Visibility = Visibility.Visible;
        VodkaCheckButton.ToolTip = "Checks the newest VIctory - Bogdy release against the installed one. Nothing is downloaded.";
        BogdyGameSettingsButton.IsEnabled = true;
        var installed = BogdyPackage.InstalledTag != null && File.Exists(BogdyPackage.ExePath);
        InstallButton.Content = installed ? "↻  Update" : "⬇  Install";
        InstallButton.ToolTip = "Downloads the newest VIctory - Bogdy release and unpacks it into " + BogdyPackage.Root +
            ". Your saves, settings, data and mods are kept.";
        InstallButton.ClearValue(OpacityProperty);
        InstallButton.ClearValue(Control.BackgroundProperty);
        InstallButton.ClearValue(Control.ForegroundProperty);
    }

    /// <summary>Starts the game with the package's own PLAY.cmd. Its output goes to the launcher's log, with no console window.</summary>
    private async Task BogdyLaunchAsync(RunnerProfile profile, CancellationToken ct)
    {
#if AVALONIA
        var play = Path.Combine(BogdyPackage.Root, "linux", "play.sh");   // the package's own start for Proton
#else
        var play = Path.Combine(BogdyPackage.Root, BogdyPackage.Play);
#endif
        if (!File.Exists(play))
        {
            BogdyLog($"[!!] {Path.GetFileName(play)} is not in {BogdyPackage.Root}. Click Install / Update again.");
            return;
        }
        var mode = BogdyPackage.PictureMode(ConsoleModeFor(profile) != "x");
        BogdyPackage.SaveConsole(mode);
        BogdyLog($"=== Running {Path.GetFileName(play)} ({mode}) ===");
        var environment = new Dictionary<string, string?> { ["VICTORY_PICTURE_MODE"] = mode };
#if AVALONIA
        // The same Proton, prefix and shader compiler as the other runners; saves and settings stay in the package's folder.
        await Proton.EnsureAsync(BogdyLog, ct);
        environment["VICTORY_LINUX_DATA"] = BogdyPackage.Root;
        environment["VICTORY_LINUX_PREFIX"] = Paths.Prefix;
        environment["VICTORY_LINUX_CACHE"] = BogdyPackage.Root;
        environment["PATH"] = Path.GetDirectoryName(Proton.UmuRun) + ":" + Environment.GetEnvironmentVariable("PATH");
        // The script takes a folder only; umu's short names ("GE-Proton") would stop it.
        if (Environment.GetEnvironmentVariable("PROTONPATH") is { Length: > 0 } proton && !Directory.Exists(proton)) environment["PROTONPATH"] = null;
        // The script insists on one exact version of Microsoft's shader compiler, beside the exe.
        if (!File.Exists(Path.Combine(BogdyPackage.Root, "d3dcompiler_47.dll")))
        {
            BogdyLog("[..] Downloading Microsoft's shader compiler (Windows SDK, needs cabextract)...");
            var setup = Path.Combine(BogdyPackage.Root, "linux", "setup.sh");
            if (await ProcessRunner.RunAsync("bash", $"\"{setup}\" --install-compiler", BogdyPackage.Root, BogdyLog, ct, environment) != 0)
            {
                BogdyLog("[!!] The shader compiler was not installed. See the message above.");
                return;
            }
        }
        var code = await ProcessRunner.RunInteractiveAsync("bash", "", BogdyPackage.Root, BogdyLog, _ => { }, ct, environment, closeInput: true,
            argumentList: [play, "--console", mode, _config.GameFolder], limitMemory: true);
#else
        var code = await ProcessRunner.RunAsync("cmd.exe", $"/d /c \"\"{play}\"\"", BogdyPackage.Root, BogdyLog, ct, environment);
#endif
        BogdyLog($"{Path.GetFileName(play)} exited with code {code}.");
    }

    private void BogdyAddMod_Click(object sender, RoutedEventArgs e)
    {
#if AVALONIA
        var dialog = new OpenFileDialog
#else
        var dialog = new Microsoft.Win32.OpenFileDialog
#endif
        {
            Title = "Choose a VIctory - Bogdy mod",
            Filter = "Mods (*.zip;*.dll;*.asi)|*.zip;*.dll;*.asi",
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var written = BogdyMods.Install(dialog.FileName);
            BogdyLog($"[ok] Mod installed: {string.Join(", ", written)}");
        }
        catch (Exception ex)
        {
            BogdyLog("[!!] Mod was not installed: " + ex.Message);
        }
    }

    /// <summary>
    /// Runtime rows of VIctory - Bogdy: its package's own CHECK_DEPS_AMD.ps1 fetches the missing pinned files (D3D12 from
    /// NuGet, FSR and SDL3 from the game's release). XeSS comes with the package; a missing XeSS needs Install / Update.
    /// </summary>
    private static async Task<bool> RunBogdyRuntimeAsync(string[] keys, Action<string> log)
    {
        if (keys.Contains("XeSS") && !File.Exists(Path.Combine(BogdyPackage.Root, "xess", "libxess.dll")))
            log("[!!] XeSS is part of the package: click Install / Update to get it again.");
#if AVALONIA
        // The Linux package comes with every runtime file; the script that fetches single ones needs PowerShell.
        string[] needed = ["D3D12/D3D12Core.dll", "SDL3.dll", "fsr/amd_fidelityfx_loader_dx12.dll",
            "fsr/amd_fidelityfx_upscaler_dx12.dll", "fsr/amd_fidelityfx_framegeneration_dx12.dll"];
        var missing = needed.Where(f => !File.Exists(Path.Combine(BogdyPackage.Root, f))).ToList();
        log(missing.Count == 0 ? "Runtime: all files are in place."
            : $"[!!] Missing: {string.Join(", ", missing)}. Click Install / Update to get them again.");
        await Task.CompletedTask;
        return missing.Count == 0;
#else
        var script = Path.Combine(BogdyPackage.Root, "scripts", "CHECK_DEPS_AMD.ps1");
        if (!File.Exists(script))
        {
            log("[!!] scripts\\CHECK_DEPS_AMD.ps1 is not in the install folder. Click Install / Update again.");
            return false;
        }
        log("=== Runtime: checking the files, downloading the missing pinned ones ===");
        var code = await ProcessRunner.RunAsync("pwsh.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" -Root \"{BogdyPackage.Root}\"",
            BogdyPackage.Root, log, CancellationToken.None);
        log(code == 0 ? "Runtime: all files are in place." : $"Runtime: the check ended with code {code}. See the messages above.");
        return code == 0;
#endif
    }
}
