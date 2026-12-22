// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
#if !AVALONIA
using System.Windows;
#endif
using AmericasLauncher.Services;

namespace AmericasLauncher;

/// <summary>
/// The PandaMart card on the Mods page, for Vodka only. The first install takes the full zip (the DLL and the catalog);
/// later installs and updates take just the DLL. The launcher keeps the tag it installed, so the card can tell when a
/// newer release is out.
/// </summary>
public partial class MainWindow
{
    private bool _pandaBusy;
    private string? _pandaLatestTag;
    private string? _pandaCheckError;

    /// <summary>The folder that holds vodka.exe (the mods folder is inside it), or null when Vodka is not set up.</summary>
    private string? PandaMartVodkaFolder()
    {
        var profile = RuntimeVodkaProfile();
        var folder = profile == null ? null : VodkaOutputDir(profile);
        return folder != null && File.Exists(Path.Combine(folder, "vodka.exe")) ? folder : null;
    }

    private void RefreshPandaMartPanel()
    {
        if (PandaMartStatusText == null) return;
        var folder = PandaMartVodkaFolder();
        var installedDll = folder == null ? null : PandaMartService.InstalledDll(Path.Combine(folder, "mods"));
        bool installed = installedDll != null;
        var installedTag = _config.PandaMartInstalledTag;
        string text;
        if (folder == null) text = "Install Vodka first: PandaMart goes into its mods folder.";
        else if (installed)
        {
            text = string.IsNullOrEmpty(installedTag) ? $"Installed: {installedDll}." : $"Installed: {installedTag}.";
            if (_pandaLatestTag != null)
                text += string.Equals(installedTag, _pandaLatestTag, StringComparison.OrdinalIgnoreCase)
                    ? " Up to date."
                    : $" Newer version {_pandaLatestTag} is out: press Install.";
        }
        else
        {
            text = "Not installed.";
            if (_pandaLatestTag != null) text += $" Latest version: {_pandaLatestTag}.";
        }
        if (_pandaCheckError != null) text = _pandaCheckError;
        PandaMartStatusText.Text = text;
        PandaMartRunnersText.Text = installed ? "Installed for: Vodka" : "Not installed for any runner.";
        PandaMartInstallButton.IsEnabled = !_pandaBusy && folder != null;
        PandaMartCheckButton.IsEnabled = !_pandaBusy;
        PandaMartDeleteButton.IsEnabled = !_pandaBusy && installed;
    }

    private void PandaMartGitHub_Click(object sender, RoutedEventArgs e) =>
        AmericasLauncher.Services.ExternalLink.Open(PandaMartService.RepoUrl);

    private async void PandaMartCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_pandaBusy) return;
        _pandaBusy = true;
        _pandaCheckError = null;
        RefreshPandaMartPanel();
        try
        {
            var release = await PandaMartService.FetchLatestAsync();
            _pandaLatestTag = release.Tag;
        }
        catch (Exception ex)
        {
            _runnerLogs.Get("vodka").Write($"PandaMart check: {ex.Message}");
            _pandaCheckError = "Could not check for updates: " + ex.Message;
        }
        finally
        {
            _pandaBusy = false;
            RefreshPandaMartPanel();
        }
    }

    private async void PandaMartInstall_Click(object sender, RoutedEventArgs e) => await PandaMartInstallAsync();

    private async Task PandaMartInstallAsync()
    {
        if (_pandaBusy) return;
        var folder = PandaMartVodkaFolder();
        if (folder == null)
        {
            LocBox.Show("Install Vodka first. PandaMart goes into the mods folder beside vodka.exe.", "PandaMart",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_launchCts != null)
        {
            LocBox.Show("Close the game first, then install PandaMart.", "PandaMart",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _pandaBusy = true;
        _pandaCheckError = null;
        RefreshPandaMartPanel();
        try
        {
            var mods = Path.Combine(folder, "mods");
            // The first install (or a folder missing its catalog) takes the full zip. After that only the DLL is downloaded.
            bool full = PandaMartService.InstalledDll(mods) == null || !PandaMartService.CatalogPresent(mods);
            var release = await PandaMartService.FetchLatestAsync();
            _pandaLatestTag = release.Tag;

            try
            {
                await PandaMartRunInstallAsync(release, folder, full, allowUnverified: false);
            }
            catch (PandaMartService.UnverifiedReleaseException)
            {
                if (LocBox.Show(
                        "GitHub gave no SHA-256 digest for this PandaMart download, so it cannot be checked. Install it anyway?",
                        "PandaMart", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
                await PandaMartRunInstallAsync(release, folder, full, allowUnverified: true);
            }
        }
        catch (Exception ex)
        {
            _runnerLogs.Get("vodka").Write($"PandaMart install: {ex.Message}");
            _pandaCheckError = "Install failed: " + ex.Message;
            LocBox.Show(ex.Message, "PandaMart", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _pandaBusy = false;
            RefreshPandaMartPanel();
        }
    }

    private async Task PandaMartRunInstallAsync(PandaMartService.Release release, string folder, bool full, bool allowUnverified)
    {
        void Show(string line) => _runnerLogs.Get("vodka").Write("PandaMart: " + line);
        if (full) await PandaMartService.InstallFullAsync(release, folder, allowUnverified, Show);
        else await PandaMartService.InstallDllAsync(release, folder, allowUnverified, Show);
        _config.PandaMartInstalledTag = release.Tag;
        _configService.Save(_config);
        _pandaCheckError = null;
        LocBox.Show(full
                ? $"PandaMart {release.Tag} is installed with its catalog. Enable only one PandaMart DLL in VODKA's Mods tab."
                : $"PandaMart {release.Tag}: the DLL is updated. The catalog and your settings are kept.",
            "PandaMart", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void PandaMartDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_pandaBusy) return;
        var folder = PandaMartVodkaFolder();
        if (folder == null) return;
        if (_launchCts != null)
        {
            LocBox.Show("Close the game first, then remove PandaMart.", "PandaMart",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (LocBox.Show(
                "Remove PandaMart from VODKA's mods folder? Its DLL and catalog are deleted. pandamart.ini (your settings) and your saves are kept.",
                "PandaMart", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            PandaMartService.Delete(folder);
            _config.PandaMartInstalledTag = "";
            _configService.Save(_config);
            _runnerLogs.Get("vodka").Write("PandaMart removed.");
        }
        catch (Exception ex)
        {
            _runnerLogs.Get("vodka").Write($"PandaMart remove: {ex.Message}");
            LocBox.Show(ex.Message, "PandaMart", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshPandaMartPanel();
    }
}
