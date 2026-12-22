// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
#if !AVALONIA
using System.Windows;
#endif
using AmericasLauncher.Controls;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

public partial class MainWindow
{
    /// <summary>Checks the installed runners in the section whose Actions button was pressed.</summary>
    private async void CheckRunnerUpdates_Click(object sender, RoutedEventArgs e)
    {
        var panel = (RunnerUpdates)sender;
        var checks = panel == CnfUpdates ? CnfUpdateChecks() : ProfileUpdateChecks(_launchProfiles);

        // Switching pages rebuilds _launchProfiles, so capture the list before starting any requests.
        await panel.CheckAsync(checks.ToList());
    }

    /// <summary>Collects the checks for Launch Game, including the CNF variants, Vodka, Vodka-RDNA, Bogdy and LMB.</summary>
    private IEnumerable<RunnerUpdateCheck> CnfUpdateChecks()
    {
        foreach (var runner in Enum.GetValues<CnfRunner>())
        {
            if (!CnfFilesPresentIn(CnfFolderFor(runner))) continue;
            yield return new(CnfDisplayName(runner), () => CheckCnfCardAsync(runner));
        }

        var profiles = _profiles.Where(p => p.Id is "vodka" or "vodka-rdna" or "victory-bogdy");
        foreach (var check in ProfileUpdateChecks(profiles))
            yield return check;

        if (LmbService.IsInstalled)
            yield return new("LMB", CheckLmbCardAsync);
    }

    /// <summary>Pairs each installed profile with the check for its release source. Requests start when the batch runs.</summary>
    private IEnumerable<RunnerUpdateCheck> ProfileUpdateChecks(IEnumerable<RunnerProfile> profiles)
    {
        foreach (var profile in profiles.Where(RunnerInstalled))
        {
            if (profile.IsPageRunner)
                yield return new(profile.Name, () => CheckPageCardAsync(profile));
            else if (IsBogdy(profile))
                yield return new(profile.Name, CheckBogdyCardAsync);
            else
                yield return new(profile.Name, () => CheckRunnerCardAsync(profile));
        }
    }

    /// <summary>
    /// Checks one CNF installation and caches the release for its card.
    /// Discards the result if the folder, installed tag or platform changed during the request.
    /// Only the active, idle runner receives new download links in the detail panel.
    /// </summary>
    private async Task<UpdateStatus> CheckCnfCardAsync(CnfRunner runner)
    {
        var installedTag = CnfInstalledTag(runner);
        if (string.IsNullOrEmpty(installedTag)) return UpdateStatus.NotChecked;

        var folder = CnfFolderFor(runner);
        var platform = CnfPlatformFor(runner);
        var release = await ReadCnfReleaseAsync(runner, platform);

        if (folder != CnfFolderFor(runner) || !CnfFilesPresentIn(folder)) return UpdateStatus.NotChecked;
        if (platform != CnfPlatformFor(runner) || installedTag != CnfInstalledTag(runner)) return UpdateStatus.NotChecked;

        _cnfReleases[runner] = (platform, release.Tag);
        UpdateCnfCard(runner);
        if (_cnfExpanded && CnfActive == runner && !_cnfBusy && !_cnfRunning)
        {
            (_cnfLatestTag, _cnfLatestUrl, _cnfLatestUpdateUrl) = release;
            _cnfUnreachable = false;
            _cnfNote = null;
            UpdateCnfDetails();
        }

        return CnfIsNewerTag(release.Tag, installedTag) ? UpdateStatus.UpdateAvailable : UpdateStatus.UpToDate;
    }

    /// <summary>Refreshes the LMB badge and compares the installed version with the first release in the list.</summary>
    private async Task<UpdateStatus> CheckLmbCardAsync()
    {
        var releases = await LmbService.ListAsync(ApiHttp);
        RefreshLmbCard();
        return RunnerUpdateCheck.CompareTags(LmbService.InstalledVersion(), releases.FirstOrDefault()?.Version);
    }

    /// <summary>Checks Bogdy against the latest release that has a downloadable package.</summary>
    private async Task<UpdateStatus> CheckBogdyCardAsync()
    {
        var releases = await BogdyPackage.ListAsync();
        return UpdateBogdyCard(releases.FirstOrDefault()?.Tag);
    }

    /// <summary>Compares Bogdy's installed tag with the supplied tag. Keeps the current badge if either tag is unavailable.</summary>
    private UpdateStatus UpdateBogdyCard(string? latestTag)
    {
        var status = RunnerUpdateCheck.CompareTags(BogdyPackage.InstalledTag, latestTag);
        if (status is not (UpdateStatus.UpToDate or UpdateStatus.UpdateAvailable)) return status;
        if (RuntimeBogdyProfile() is not { } profile) return status;

        SyncCardInstallState(profile, RunnerInstalled(profile), status == UpdateStatus.UpdateAvailable, checkedUpstream: true);
        UpdateProfileCard(profile.Id);
        return status;
    }

    /// <summary>
    /// Checks a source or release installation and updates its card.
    /// The badge also shows a pending local build. The returned status counts only upstream updates.
    /// </summary>
    private async Task<UpdateStatus> CheckRunnerCardAsync(RunnerProfile profile)
    {
        var url = profile.GitUrl;
        var exe = RunnerService.ExePath(profile);
        var lastWrite = File.GetLastWriteTimeUtc(exe);

        // Vodka can run a published release even when an older source checkout is still present.
        var usesRelease = RunnerService.UsesRelease(profile);
        var status = usesRelease
            ? await RunnerService.CheckReleaseAsync(profile)
            : await _runners.CheckForUpdateAsync(profile);
        if (status is not (UpdateStatus.UpToDate or UpdateStatus.UpdateAvailable)) return status;
        var needsBuild = !usesRelease && await NeedsRunnerBuildAsync(profile);

        // Discard a result for a repository or executable replaced during the check.
        if (profile.GitUrl != url || RunnerService.ExePath(profile) != exe) return UpdateStatus.NotChecked;
        if (!RunnerInstalled(profile) || File.GetLastWriteTimeUtc(exe) != lastWrite) return UpdateStatus.NotChecked;

        var hasUpdate = status == UpdateStatus.UpdateAvailable;
        SyncCardInstallState(profile, installed: true, updateAvailable: hasUpdate || needsBuild, checkedUpstream: true);
        if (IsVodka(profile)) UpdateProfileCard(profile.Id);
        if (Selected == profile && _launchCts == null && !Progress.IsIndeterminate)
            ShowRunnerUpdateStatus(hasUpdate, needsBuild);

        return status;
    }

    /// <summary>Checks whether the downloaded source revision differs from the one used for the installed build.</summary>
    private async Task<bool> NeedsRunnerBuildAsync(RunnerProfile profile)
    {
        if (RunnerService.IsChannelRunner(profile)) return VodkaBuildPending(profile);
        var built = BuiltVersion(profile);
        if (built == null) return false;

        var source = await _runners.GetSourceVersionAsync(profile);
        return source != "" && !string.Equals(source, built, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Shows the selected runner's status, giving an upstream update priority over a pending local build.</summary>
    private void ShowRunnerUpdateStatus(bool hasUpdate, bool needsBuild)
    {
        if (hasUpdate) SetStatus("New update available", "Status.WarningVivid");
        else if (needsBuild) SetStatus("Source newer than build", "Status.WarningVivid");
        else SetStatus("Up to date", "Status.SuccessVivid");
    }

    /// <summary>Applies a release check only if the installed executable path and tag still match the original request.</summary>
    private async Task<UpdateStatus> CheckPageCardAsync(RunnerProfile profile)
    {
        var files = PageRunnerFiles(profile);
        if (!RunnerUpdateCheck.HasKnownTag(files.Tag)) return UpdateStatus.NotChecked;

        var status = await ReadPageUpdateAsync(profile, files.Tag);
        if (!PageRunnerInstalled(profile) || files != PageRunnerFiles(profile)) return UpdateStatus.NotChecked;

        if (status is UpdateStatus.UpToDate or UpdateStatus.UpdateAvailable)
            SetPageUpdate(profile, status == UpdateStatus.UpdateAvailable);

        return status;
    }

    /// <summary>Uses the runner's own release feed and delegates MiniXS to its channel-specific version comparison.</summary>
    private static async Task<UpdateStatus> ReadPageUpdateAsync(RunnerProfile profile, string installedTag)
    {
        if (IsMiniXs(profile)) return await CheckMiniXsChannelAsync(installedTag);

        string latestTag;
        if (IsDarnerProfile(profile)) latestTag = (await GetLatestDarnerAsync()).Tag;
        else if (IsFoxHound(profile)) latestTag = (await GetLatestFoxHoundAsync()).Tag;
        else if (IsReVIctory(profile)) latestTag = (await GetLatestReVIctoryAsync()).Tag;
        else return UpdateStatus.NotChecked;

        return RunnerUpdateCheck.CompareTags(installedTag, latestTag);
    }

    /// <summary>
    /// Looks for a newer MiniXS release on the installed channel.
    /// Returns <see cref="UpdateStatus.Unknown"/> if the channel changes or the feed has no eligible release.
    /// </summary>
    private static async Task<UpdateStatus> CheckMiniXsChannelAsync(string installedTag)
    {
        var channel = MiniXsService.LoadState().Channel;
        var releases = await MiniXsService.GetReleasesAsync().WaitAsync(TimeSpan.FromSeconds(25));
        if (channel != MiniXsService.LoadState().Channel) return UpdateStatus.Unknown;
        if (releases.Count == 0) return UpdateStatus.Unknown;
        if (channel == "stable" && releases.All(r => r.PreRelease)) return UpdateStatus.Unknown;

        var update = MiniXsService.FindUpdate(releases, installedTag, channel);
        return update == null ? UpdateStatus.UpToDate : UpdateStatus.UpdateAvailable;
    }
}
