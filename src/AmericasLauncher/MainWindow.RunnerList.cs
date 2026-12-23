// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
#if !AVALONIA
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
#endif
using AmericasLauncher.Models;
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Shared runner view and the Launch library, including favourites and custom runners.
public partial class MainWindow
{
    private enum RunnerPanel { Profile, Cnf, Lmb, FoxHound }

    /// <summary>Suppress the selection handler while RebuildLaunchList replaces the list.</summary>
    private bool _rebuildingLaunchList;

    // Navigation and silent list rebuilds must select the same card for actions, input and export.
    private void UpdateRunnerView()
    {
        var isLarpPage = CnfNavButton.IsChecked == true;
        if (!isLarpPage && LaunchNavButton.IsChecked != true)
        {
            RunnerView.Visibility = Visibility.Collapsed;
            return;
        }

        LaunchLibrary.Visibility = isLarpPage ? Visibility.Collapsed : Visibility.Visible;
        LarpLibrary.Visibility = isLarpPage ? Visibility.Visible : Visibility.Collapsed;

        var panel = GetRunnerPanel(isLarpPage);
        ShowRunnerActions(panel);
        BindRunnerConsole(panel);
        RunnerView.Visibility = Visibility.Visible;
    }

    private RunnerPanel GetRunnerPanel(bool isLarpPage)
    {
        // Vodka, Vodka-RDNA and Bogdy use the Launch actions even on Larp Based.
        if (isLarpPage && !_vodkaOnCnf)
            return _lmbPanel == null ? RunnerPanel.Cnf : RunnerPanel.Lmb;

        if (!isLarpPage && IsCnfCard(Selected)) return RunnerPanel.Cnf;
        return IsFoxHound(Selected) ? RunnerPanel.FoxHound : RunnerPanel.Profile;
    }

    private void ShowRunnerActions(RunnerPanel panel)
    {
        var showProfileActions = panel is RunnerPanel.Profile or RunnerPanel.FoxHound;
        LaunchSummary.Visibility = showProfileActions ? Visibility.Visible : Visibility.Collapsed;
        Progress.Visibility = LaunchSummary.Visibility;
        CnfSummary.Visibility = panel == RunnerPanel.Cnf ? Visibility.Visible : Visibility.Collapsed;
        CnfLmbHost.Visibility = panel == RunnerPanel.Lmb ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RunnerDetails_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the input and at least two log lines visible, even on Larp Based with the first-launch notice.
        var maxHeight = Math.Max(0, e.NewSize.Height - 116);
        LaunchSummary.MaxHeight = maxHeight;
        CnfSummary.MaxHeight = maxHeight;
        CnfLmbHost.MaxHeight = maxHeight;
    }

    /// <summary>Custom runner id -> the name from Data\runners.json, restored when a Custom Runner is removed.</summary>
    private readonly Dictionary<string, string> _defaultCustomNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The last entry of the list. It is not a runner and is never selected.</summary>
    private readonly RunnerProfile _addCustomItem = new() { Id = RunnerProfile.AddCustomItemId, Name = "Add Custom Runner" };

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Existing users keep their Custom Runners: a slot with a URL or a name counts as added.</summary>
    private void MigrateAddedCustomRunners()
    {
        var before = string.Join(",", _config.AddedCustomRunners);
        var added = _config.AddedCustomRunners.Where(IsCustomId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var migrateNames = added.Count == 0;
        foreach (var id in CustomIds)
        {
            if (added.Any(slot => SameId(slot, id))) continue;
            var named = migrateNames && _config.CustomRunnerNames.TryGetValue(id, out var n) && !string.IsNullOrWhiteSpace(n);
            if (!string.IsNullOrWhiteSpace(CustomUrl(id)) || named) added.Add(id);
        }
        _config.AddedCustomRunners = added;
        if (before != string.Join(",", added)) _configService.Save(_config);
    }

    /// <summary>The runners of the Launch list before favourites are applied: the built-in ones, the page runners, then the added Custom Runners.</summary>
    private IEnumerable<RunnerProfile> LaunchRunnerCandidates()
    {
        foreach (var p in _profiles.Where(p => !p.IsCustom && !p.IsPageRunner && ((!IsVodka(p) || _vodkaOnCnf) && (!IsBogdy(p) || (_vodkaOnCnf && _vodkaFamilyId == "victory-bogdy")))))
            yield return p;
        foreach (var p in PageRunners())
            yield return p;
        foreach (var id in _config.AddedCustomRunners)
            if (_profiles.FirstOrDefault(p => SameId(p.Id, id)) is { } custom)
                yield return custom;
    }

    /// <summary>
    /// Builds what the Launch list shows: favourites first, then the other runners (each group in its original order), then
    /// the "Add Custom Runner" card while fewer than 3 are added. Rebind the view without saving the selection.
    /// Callers that change the saved selection run <see cref="OnRunnerSelectionChangedAsync"/> themselves.
    /// </summary>
    private void RebuildLaunchList(string? select = null, bool selectFirst = false)
    {
        var wanted = selectFirst ? null : select ?? Selected?.Id ?? _config.SelectedRunnerId;
        _rebuildingLaunchList = true;
        try
        {
            var runners = LaunchRunnerCandidates().ToList();
            foreach (var r in runners) r.IsFavorite = _config.FavoriteRunnerIds.Contains(r.Id, StringComparer.OrdinalIgnoreCase);
            var ordered = runners.Where(r => r.IsFavorite).Concat(runners.Where(r => !r.IsFavorite)).ToList();

            _launchProfiles.Clear();
            _launchProfiles.AddRange(ordered);
            var items = new List<RunnerProfile>(ordered);
            if (_config.AddedCustomRunners.Count < CustomIds.Length) items.Add(_addCustomItem);

            ForgetSeenRunnerTags(items.OfType<RunnerProfile>());
            RunnerBox.ItemsSource = items;
            RunnerBox.SelectedItem = ordered.FirstOrDefault(p => SameId(p.Id, wanted)) ?? ordered.FirstOrDefault();
            UpdateRunnerView();
            UpdateCustomRunnerBlocks();
            SyncPageRunnerStates();
        }
        finally { _rebuildingLaunchList = false; }
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Localizer.Apply(RunnerBox));   // the new cards' tooltips and label
    }

    private async Task OnRunnerSelectionChangedAsync()
    {
        if (_rebuildingLaunchList) return;
        if (RunnerBox.SelectedItem is RunnerProfile { IsAddItem: true })
        {
            // Not a runner: put the selection back (the card's own button adds a Custom Runner).
            _rebuildingLaunchList = true;
            try { RunnerBox.SelectedItem = _launchProfiles.FirstOrDefault(p => SameId(p.Id, _config.SelectedRunnerId)) ?? _launchProfiles.FirstOrDefault(); }
            finally { _rebuildingLaunchList = false; }
            UpdateRunnerView();
            return;
        }
        if (Selected is { } profile)
        {
            _config.SelectedRunnerId = profile.Id;
            _configService.Save(_config);
        }
        // Original CNF and Gimzzy keep their own panel under Other Runners: picking the card shows it, as on the Larp page.
        if (Selected is { } card && IsCnfCard(card) && LaunchNavButton.IsChecked == true && CnfNavButton.IsChecked != true)
            CnfSelectRunner(CnfCardRunner(card));
        UpdateRunnerView();
        UpdateRunnerLegendAndButtons(Selected);
        await RefreshVersionAsync();
    }

    // ---- Add / remove Custom Runners ------------------------------------------------------------------------------

    private StackPanel CustomBlock(string id) => id.ToLowerInvariant() switch
    {
        "custom2" => CustomRunnerBlock2,
        "custom3" => CustomRunnerBlock3,
        _ => CustomRunnerBlock1
    };

    /// <summary>Settings > Custom Runners shows a URL block only for added slots (or only <paramref name="only"/>, in the pop-up).</summary>
    private string? _customPopupSlot;   // set while a custom runner's settings pop-up shows its URL block

    private void UpdateCustomRunnerBlocks(string? only = null)
    {
        only ??= _customPopupSlot;
        var first = true;
        foreach (var id in CustomIds)
        {
            var show = only != null ? SameId(id, only) : _config.AddedCustomRunners.Contains(id, StringComparer.OrdinalIgnoreCase);
            var block = CustomBlock(id);
            block.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) continue;
            block.Margin = new Thickness(0, first ? 0 : 16, 0, 0);
            first = false;
        }
        if (only == null) CustomRunnerCard.Visibility = _config.AddedCustomRunners.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddCustomRunner_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var free = CustomIds.FirstOrDefault(id => !_config.AddedCustomRunners.Contains(id, StringComparer.OrdinalIgnoreCase));
        if (free == null || _profiles.FirstOrDefault(p => SameId(p.Id, free)) is not { } profile) return;

        var previousId = Selected?.Id ?? _config.SelectedRunnerId;
        _config.AddedCustomRunners.Add(free);
        _configService.Save(_config);
        RebuildLaunchList(free);
        _ = OnRunnerSelectionChangedAsync();   // the rebuild is silent; the new runner is now the selected one
        var kept = ShowRunnerSettingsPopup(profile, finishSetup: false, isNew: true);   // name and GitHub URL
        if (kept || !string.IsNullOrWhiteSpace(profile.GitUrl)) return;

        // Cancelled (or closed) without a URL: undo the add and go back to the runner that was selected before.
        var (box, status) = CustomUi(free);
        if (box != null) box.Text = "";
        if (status != null) status.Text = "";
        _config.AddedCustomRunners.RemoveAll(x => SameId(x, free));
        _runnerLogs.Remove(free);
        _configService.Save(_config);
        RebuildLaunchList(previousId);
        _ = OnRunnerSelectionChangedAsync();
    }

    /// <summary>Takes a Custom Runner off the list: clears its URL and name. Nothing on disk is deleted.</summary>
    private void RemoveCustomRunner(RunnerProfile profile)
    {
        var id = profile.Id;
        _runnerLogs.Remove(id);
        SetCustomUrl(id, "");
        _config.InstalledVersions.Remove(id);
        profile.GitUrl = "";
        var (box, status) = CustomUi(id);
        if (box != null) box.Text = "";
        if (status != null) status.Text = "";

        _config.CustomRunnerNames.Remove(id);
        if (_defaultCustomNames.TryGetValue(id, out var defaultName)) profile.Name = defaultName;
        _config.AddedCustomRunners.RemoveAll(x => SameId(x, id));
        _config.FavoriteRunnerIds.RemoveAll(x => SameId(x, id));
        profile.IsFavorite = false;
        profile.HealthState = RunnerHealthState.NotInstalled;
        if (SameId(_config.OneClickRunnerId, id))
        {
            _config.OneClickRunnerId = "";
            _oneClickUpdateReady = false;
        }
        _configService.Save(_config);

        RebuildLaunchList(selectFirst: true);
        UpdateOneClickState();
        _ = OnRunnerSelectionChangedAsync();
    }

    // ---- Page runners: Darner, FoxHound, ReVIctory -----------------------------------------------------------------
    // These runners install from releases. Their cards share the Launch console, except for
    // FoxHound, which runs in its own window. CNF stays on the Larp Based page.

    private readonly RunnerProfile _foxHoundItem = new()
    {
        Id = "foxhound", Name = "FoxHound", Author = "  by readmet3xt-lab",
        Notes = "Runs standalone. Install downloads the FoxHound zip and unpacks it; Launch Game starts Foxhound.exe, which has its own settings window (press F1 in the game for its settings)."
    };
    private readonly RunnerProfile _reVIctoryItem = new()
    {
        Id = "revictory", Name = "ReVIctory", Author = "  by ReTerryDavis",
        Notes = "Install downloads victory.exe into your Game Folder (set in Settings). Launch Game starts it; Stop Game ends it."
    };

    private readonly RunnerProfile _miniXsItem = new()
    {
        Id = "minixs", Name = "MiniXS", Author = "  by Androtim", IsNew = true,
        Notes = "Runs MiniXS.exe from " + (OperatingSystem.IsLinux() ? "~/.local/share/minixs" : "%LocalAppData%\\minixs") + ". Install downloads a MiniXS release; Play starts the Game Executable from Settings in Series S or Series X mode. Runtime downloads the files it needs."
    };

    // Original CNF and Gimzzy: their cards are here. Their buttons open the same CNF page, where install, launch,
    // settings and checks are done.
    private readonly RunnerProfile _cnfOriginalItem = new()
    {
        Id = "cnf-original", Name = "Original CNF",
        Notes = "The original Larp CNF build. Install, Launch Game and Game Settings are on the Larp Based page, which opens from this card."
    };
    private readonly RunnerProfile _cnfGimzzyItem = new()
    {
        Id = "cnf-gimzzy", Name = "Gimzzy",
        Notes = "Gimzzy - Based Larp-CNF runner. Install, Launch Game and Game Settings are on the Larp Based page, which opens from this card."
    };

    private static bool IsCnfCard(RunnerProfile? p) => SameId(p?.Id, "cnf-original") || SameId(p?.Id, "cnf-gimzzy");
    private static CnfRunner CnfCardRunner(RunnerProfile p) => SameId(p.Id, "cnf-gimzzy") ? CnfRunner.Gimzzy : CnfRunner.Original;

    /// <summary>Opens the Larp Based page on this CNF runner.</summary>
    private void OpenCnfRunner(RunnerProfile p)
    {
        CnfNavButton.IsChecked = true;
        CnfSelectRunner(CnfCardRunner(p));
    }

    private static bool IsMiniXs(RunnerProfile? p) => SameId(p?.Id, "minixs");
    private static bool IsFoxHound(RunnerProfile? p) => SameId(p?.Id, "foxhound");
    private static bool IsReVIctory(RunnerProfile? p) => SameId(p?.Id, "revictory");

    /// <summary>Darner (its entry in Data\runners.json), FoxHound and ReVIctory.</summary>
    private IEnumerable<RunnerProfile> PageRunners()
    {
        if (_profiles?.FirstOrDefault(IsDarnerProfile) is { } darner)
        {
            darner.Author = "  by TrustNo1-Coder";   // as on its page
            yield return darner;
        }
        yield return _foxHoundItem;
        yield return _reVIctoryItem;
        yield return _miniXsItem;
        yield return _cnfOriginalItem;
        yield return _cnfGimzzyItem;
    }

    /// <summary>Installed: Darner / FoxHound / ReVIctory by their own check (the file is there), every other runner by the git check.</summary>
    private bool RunnerInstalled(RunnerProfile p) =>
        p.IsPageRunner ? PageRunnerInstalled(p) : _runners.IsInstalled(p);

    /// <summary>Uses each page runner's own installation check to decide whether to include it in the batch.</summary>
    private bool PageRunnerInstalled(RunnerProfile profile)
    {
        if (IsDarnerProfile(profile)) return DarnerInstalled;
        if (IsFoxHound(profile)) return FoxHoundInstalled;
        if (IsMiniXs(profile)) return MiniXsService.IsInstalled;
        if (IsCnfCard(profile)) return CnfFilesPresentIn(CnfFolderFor(CnfCardRunner(profile)));
        return ReVIctoryInstalled;
    }

    /// <summary>Downloading, checking or unpacking.</summary>
    private bool PageRunnerBusy(RunnerProfile p) =>
        IsCnfCard(p) ? false : IsDarnerProfile(p) ? _darnerBusy : IsFoxHound(p) ? _foxBusy : IsMiniXs(p) ? (_mxBusy || _mxRunning) : _reviBusy;

    /// <summary>Darner and ReVIctory run inside the launcher (with a log and an input line); FoxHound runs in its own window.</summary>
    private bool PageRunnerRunning(RunnerProfile p) =>
        IsCnfCard(p) ? false : IsDarnerProfile(p) ? _darnerRunning : IsMiniXs(p) ? false : !IsFoxHound(p) && _reviRunning;   // MiniXS has no Stop

    /// <summary>Returns the executable path and installed tag used to detect a changed installation during a check.</summary>
    private (string Exe, string Tag) PageRunnerFiles(RunnerProfile profile)
    {
        if (IsDarnerProfile(profile)) return (DarnerExe, _config.DarnerTag);
        if (IsFoxHound(profile)) return (FoxHoundExe, _config.FoxHoundTag);
        if (IsMiniXs(profile)) return (MiniXsService.Exe, MiniXsService.LoadState().Tag ?? "");
        if (IsCnfCard(profile)) return ("", "");
        return (ReVIctoryExe, _config.ReVIctoryTag);
    }

    // Keep an update badge only while the same executable and version are installed.
    private readonly Dictionary<RunnerProfile, (string Exe, string Tag)> _pageUpdates = new();

    /// <summary>Reflects a single runner's release check on its card using the same tag comparison as the batch.</summary>
    private void UpdatePageRelease(RunnerProfile profile, string latestTag)
    {
        var status = RunnerUpdateCheck.CompareTags(PageRunnerFiles(profile).Tag, latestTag);
        SetPageUpdate(profile, status == UpdateStatus.UpdateAvailable);
    }

    /// <summary>Records or clears the pending update for this installation and refreshes the badge immediately.</summary>
    private void SetPageUpdate(RunnerProfile profile, bool available)
    {
        if (available) _pageUpdates[profile] = PageRunnerFiles(profile);
        else _pageUpdates.Remove(profile);
        RefreshPageCardState(profile);
    }

    /// <summary>Keeps the update badge across redraws until the installation disappears or its path or tag changes.</summary>
    private void RefreshPageCardState(RunnerProfile profile)
    {
        if (!PageRunnerInstalled(profile))
        {
            _pageUpdates.Remove(profile);
            profile.HealthState = RunnerHealthState.NotInstalled;
            return;
        }

        if (_pageUpdates.TryGetValue(profile, out var files) && files == PageRunnerFiles(profile))
        {
            profile.HealthState = RunnerHealthState.UpdateAvailable;
            return;
        }

        _pageUpdates.Remove(profile);
        profile.HealthState = RunnerHealthState.UpToDate;
    }

    /// <summary>
    /// Refreshes page runner badges after navigation or a change to an installation.
    /// A pending update stays visible when the list is rebuilt or the selected card changes.
    /// </summary>
    private void SyncPageRunnerStates()
    {
        if (_config == null || _profiles == null) return;   // a page updated its state before the list exists
        _ = RefreshMiniXsPageAsync();   // MiniXS: its runtime check (the card's Play and yellow dot) is read again
        foreach (var profile in PageRunners())
            RefreshPageCardState(profile);
        if (Selected is { IsPageRunner: true }) UpdatePageRunnerUi();
    }

    /// <summary>
    /// Sets the panel's actions for the selected runner. A page runner gets Launch Game (or Install when it is not
    /// installed), Install and Check for updates; Update Source, Build and GitHub belong to the git runners and are
    /// hidden. Called after every other button update, so it has the last word.
    /// </summary>
    private void UpdatePageRunnerUi()
    {
        ApplyPageRunnerUi();
        // Even after navigation or a list rebuild selects another card, the primary button stops the running game.
        if (_launchCts != null && LaunchButton != null)
        {
            LaunchButton.Content = "■  Stop Game";
            LaunchButton.IsEnabled = !_stopRequested;   // clickable until it was clicked once (LaunchButtonEnabled)
        }
    }

    private void ApplyPageRunnerUi()
    {
        if (PageRunnerOpenButton == null || UninstallButton == null) return;
        UninstallButton.Visibility = Visibility.Collapsed;
        // Vodka and other source runners return early, so clear MiniXS controls before choosing the new layout.
        if (!IsMiniXs(Selected))
        {
            MiniXsInstallMenu.IsOpen = false;
            MiniXsCardRows.Visibility = Visibility.Collapsed;
            MiniXsNotesCard.Visibility = Visibility.Collapsed;
            MiniXsConsoleSwitch.Visibility = Visibility.Collapsed;
        }

        var review = _config.ReviewBeforeBuild;
        var fox = IsFoxHound(Selected);
        CustomReleaseButton.Visibility = Visibility.Collapsed;   // Custom Runners with releases only (set below)
        // The gear on the banner is the gear on the card: the runner's settings or options.
        RunnerGearButton.Visibility = Selected != null ? Visibility.Visible : Visibility.Collapsed;
        RunnerGearButton.ToolTip = fox ? "Settings"
            : IsReVIctory(Selected) ? "More options"
            : Selected is { IsPageRunner: true } ? "Open its page: settings, updates and the log."
            : "Launch options for this runner";
        LaunchButton.ToolTip = fox && FoxHoundInstalled
            ? "Starts Foxhound.exe. Its settings (resolution, DLSS, folders ...) are in its own window." : null;
        // Vodka and VIctory-Bogdy turn the primary button grey until they are built: every other runner gets it back.
        LaunchButton.Style = (Style)FindResource("PlayButton");
        if (Selected is not { IsPageRunner: true } page)
        {
            // A page runner that is not installed hides Install and the version line and makes the primary button
            // "Install": the next card must not inherit that.
            InstallButton.Visibility = Visibility.Visible;
            VersionText.Visibility = Visibility.Visible;
            if (_launchCts == null) LaunchButton.Content = "▶  Launch Game";
            // Vodka and VIctory-Bogdy: ApplyActionButtons already set their Install / Build / Runtime buttons.
            // The generic lines below would overwrite them, so they stop here.
            if (RunnerService.IsChannelRunner(Selected) || IsBogdy(Selected))
            {
                PageRunnerOpenButton.Visibility = Visibility.Collapsed;
                PageRunnerCheckButton.Visibility = Visibility.Collapsed;
                PageRunnerReleasesButton.Visibility = Visibility.Collapsed;
                PageRunnerNoteText.Visibility = Visibility.Collapsed;
                RunnerGithubButton.Visibility = Visibility.Visible;
                VodkaCheckButton.Visibility = Visibility.Visible;
                SyncGitCheckButton();
                // Launch needs a built vodka.exe; until then it is the dark dock style, like Update Source.
                var built = Selected is { } current && _runners.IsInstalled(current);
                LaunchButton.IsEnabled = LaunchButtonEnabled(Selected);   // Stop Game stays clickable while the game runs
                LaunchButton.Style = (Style)FindResource(built ? "PlayButton" : "DockButton");
                ApplySourceUninstallButton();
                SyncActionDock(LaunchActionDock);
                return;
            }
            VodkaCheckButton.Visibility = Visibility.Collapsed;
            UpdateSourceButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            InstallButton.Content = review ? "⚙  Build" : "Install / Update";
            InstallButton.Tag = review ? "\uE90F" : "\uE896";   // wrench for Build, download for Install / Update
            InstallButton.ToolTip = review ? "Build the source that is already downloaded. The source is not updated." : null;
            RunnerGithubButton.Visibility = Visibility.Visible;
            PageRunnerOpenButton.Visibility = Visibility.Collapsed;
            PageRunnerCheckButton.Visibility = Visibility.Visible;   // every card has it; here it runs the git check again
            PageRunnerCheckButton.IsEnabled = !Progress.IsIndeterminate && _launchCts == null;
            PageRunnerReleasesButton.Visibility = Visibility.Collapsed;
            PageRunnerNoteText.Visibility = Visibility.Collapsed;
#if AVALONIA
            _legendBinding?.Dispose();
            _legendBinding = null;
            _miniXsLegend?.Dispose();
            _miniXsLegend = null;
#else
            BindingOperations.ClearBinding(RunnerColorLegendText, TextBlock.TextProperty);
#endif
            ApplyCustomReleaseButton();
            ApplySourceUninstallButton();
            SyncActionDock(LaunchActionDock);
            return;
        }

        var installed = PageRunnerInstalled(page);
        var busy = PageRunnerBusy(page);
        var running = PageRunnerRunning(page);
        var (exe, tag) = PageRunnerFiles(page);
        var idle = !busy && !running && _launchCts == null;
        var darner = IsDarnerProfile(page);

        UpdateSourceButton.Visibility = Visibility.Collapsed;
        RunnerGithubButton.Visibility = Visibility.Collapsed;
        PageRunnerOpenButton.Visibility = IsMiniXs(page) ? Visibility.Visible : Visibility.Collapsed;   // MiniXS has a page; Darner's buttons are on its card
        DarnerActionDock.Visibility = darner ? Visibility.Visible : Visibility.Collapsed;
        if (darner) UpdateDarnerButtons();
        PageRunnerCheckButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        PageRunnerCheckButton.IsEnabled = idle;
        PageRunnerReleasesButton.Visibility = Visibility.Visible;
        PageRunnerNoteText.Visibility = Visibility.Collapsed;
        // Darner and ReVIctory run inside the launcher: while one runs, the primary button stops it.
        VodkaCheckButton.Visibility = Visibility.Collapsed;
        var stoppable = running && !IsFoxHound(page);
        LaunchButton.Content = stoppable ? "■  Stop Game" : installed ? "▶  Launch Game" : "Install";
        LaunchButton.IsEnabled = idle || stoppable;
        // Darner's Install goes to its page; FoxHound's and ReVIctory's opens their menu here (Install last / Install old).
        InstallButton.Content = darner ? "Install / Update" : "Install ▾";
        InstallButton.Tag = "\uE896";
        InstallButton.ToolTip = darner ? null
            : IsFoxHound(page) ? "Install last downloads the newest stable FoxHound. Install old lets you pick any release, experimental ones included."
            : "Install last downloads the newest victory.exe. Install old lets you pick any release.";
        InstallButton.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;   // not installed: the primary button installs
        InstallButton.IsEnabled = idle;
        var removable = darner ? OwnsRunnerExecutable(DarnerExe, _config.LauncherInstalledDarnerExe)
            : fox ? !IsPlayerRunnerPath(FoxHoundRoot)
            : IsReVIctory(page) && OwnsRunnerExecutable(ReVIctoryExe, _config.LauncherInstalledReVIctoryExe);
        UninstallButton.Visibility = installed && removable && RunnerService.LinkedExe(page) == null
            ? Visibility.Visible : Visibility.Collapsed;
        UninstallButton.IsEnabled = idle;

        // One status line (installed path and release, update checks, downloads), shown live.
        if (darner)
        {
            // Its page fills that line in once the page has been shown; until then a short line of our own stands in.
#if AVALONIA
            _legendBinding?.Dispose();
            _legendBinding = RunnerColorLegendText.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(TextBlock.Text))
            {
                Source = DarnerStatusText,
                Converter = new FallbackText(Localizer.T(installed ? "Installed" : "Not installed yet. Click Install."))
            });
#else
            RunnerColorLegendText.SetBinding(TextBlock.TextProperty, new Binding(nameof(TextBlock.Text))
            {
                Source = DarnerStatusText,
                Converter = new FallbackText(Localizer.T(installed ? "Installed: {0}" : "Not installed yet. Click Install.").Replace("{0}", exe))
            });
#endif
        }
        else
        {
            RunnerColorLegendText.Text = IsFoxHound(page) ? FoxHoundStatus : ReVIctoryStatus;   // replaces Darner's binding
        }
        // Only a real version is worth a line; "not installed" is already said above and "unknown" says nothing.
        var hasVersion = installed && !string.IsNullOrWhiteSpace(tag);
        VersionText.Text = hasVersion ? "Emulator version: " + tag : "";
        VersionText.Visibility = hasVersion ? Visibility.Visible : Visibility.Collapsed;
        PageRunnerEmptyText.Text = Localizer.T("Tip: once you are inside the game, press F1 to open the game's own settings menu (DLSS, frame generation, frame rate cap and more).");
        SyncActionDock(LaunchActionDock);
        if (IsMiniXs(page)) MiniXsApplyLaunchUi(installed, idle);
        else RuntimeButton.Visibility = Visibility.Collapsed;
        if (running) SetStatus("Running...", "Accent.Light");
        else if (busy) SetStatus("Working...", "Accent.Light");
        else if (installed) SetStatus("Installed", "Status.SuccessVivid");
        else SetStatus("Not installed", "Text.StatusIdle");
    }

    private void ApplySourceUninstallButton()
    {
        if (LostSavesButton != null) LostSavesButton.Visibility = Selected is { Id: "vodka" } ? Visibility.Visible : Visibility.Collapsed;
        UninstallButton.Visibility = Selected is { } profile && _runners.IsInstalled(profile) && HasRemovableBuild(profile)
            ? Visibility.Visible : Visibility.Collapsed;
        UninstallButton.IsEnabled = !Progress.IsIndeterminate && _launchCts == null;
    }

    /// <summary>
    /// Primary button of a page runner: Install when it is not installed, else start it. FoxHound opens its own
    /// window; Darner and ReVIctory start here, with their console in the log area, and the same button stops them.
    /// </summary>
    private void PageRunnerPrimary(RunnerProfile p)
    {
        if (IsCnfCard(p)) { OpenCnfRunner(p); return; }
        if (!PageRunnerInstalled(p)) { PageRunnerInstall(p); return; }
        if (IsFoxHound(p)) { FoxHoundOpen_Click(this, new RoutedEventArgs()); return; }
        if (PageRunnerRunning(p))
        {
            if (IsDarnerProfile(p)) DarnerStop_Click(this, new RoutedEventArgs());
            else ReVIctoryStop_Click(this, new RoutedEventArgs());
            return;
        }
        if (IsDarnerProfile(p)) DarnerFramegen_Click(this, new RoutedEventArgs());
        else if (IsMiniXs(p)) MiniXsPlay_Click(this, new RoutedEventArgs());
        else ReVIctoryPlay_Click(this, new RoutedEventArgs());
    }

    /// <summary>
    /// Install of a page runner: the menu with Install last and Install old. Darner's is on its page, which opens
    /// first. FoxHound's and ReVIctory's opens on Launch, under the button that was clicked: the primary button while
    /// nothing is installed, else Install in the dock.
    /// </summary>
    private void PageRunnerInstall(RunnerProfile p)
    {
        if (IsCnfCard(p)) { OpenCnfRunner(p); return; }
        if (!RequireGamePaths()) return;
        // The menu opens under a button: wait until the page it is on is laid out.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsDarnerProfile(p)) { DarnerInstall_Click(this, new RoutedEventArgs()); return; }
            if (!ReferenceEquals(Selected, p)) return;   // another card was picked meanwhile: its buttons are not this runner's
            var menu = IsFoxHound(p) ? FoxHoundInstallMenu : IsMiniXs(p) ? MiniXsInstallMenu : ReVIctoryInstallMenu;
            menu.PlacementTarget = IsMiniXs(p) ? MiniXsInstallButton : InstallButton.IsVisible ? InstallButton : LaunchButton;
            menu.IsOpen = true;
        });
    }

    /// <summary>
    /// The gear on a page runner's card. Darner: its page, where its settings are. FoxHound: its settings pop-up.
    /// ReVIctory has no settings: its card is selected and its options menu (the gear on the banner) opens.
    /// </summary>
    private void OpenPageRunnerSettings(RunnerProfile p)
    {
        if (IsCnfCard(p)) { OpenCnfRunner(p); return; }
        if (IsDarnerProfile(p)) { DarnerGameSettings_Click(this, new RoutedEventArgs()); return; }   // Darner has no page: its gear opens Game Settings
        if (IsFoxHound(p)) { FoxHoundSettings_Click(this, new RoutedEventArgs()); return; }
        // MiniXS has no settings of its own: the game it plays is the Game Executable in Settings.
        if (IsMiniXs(p)) { ShowGameSettings(); return; }
        RunnerBox.SelectedItem = p;   // shows its banner, and the gear the menu opens beside
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsReVIctory(Selected) && RunnerGearButton.IsVisible) ReVIctoryGearMenu.IsOpen = true;
        });
    }

    /// <summary>Shows the bound text, or the fallback while that text is still empty.</summary>
    private sealed class FallbackText(string fallback) : IValueConverter
    {
        public object Convert(object value, Type t, object p, System.Globalization.CultureInfo c) =>
            value is string s && s.Trim().Length > 0 ? s : fallback;
        public object ConvertBack(object value, Type t, object p, System.Globalization.CultureInfo c) =>
#if AVALONIA
            Avalonia.Data.BindingOperations.DoNothing;
#else
            Binding.DoNothing;
#endif
    }

    private void DarnerGameSettings_Click(object sender, RoutedEventArgs e)
    {
        LoadDarnerSettings();
        ShowSettingsDialog(NvSettingsExpander, "Darner", "Game Settings");
    }

    private void FoxHoundSettings_Click(object sender, RoutedEventArgs e)
    {
        LoadFoxSettings();
        ShowSettingsDialog(FoxSettingsExpander, "FoxHound", "Settings");
    }

    /// <summary>Opens a page's settings in a pop-up, as CNF's Game Settings does: the expander's controls move into the
    /// window while it is open and go back when it closes, so their handlers and saving stay the same.</summary>
    private void ShowSettingsDialog(Expander host, string runner, string title)
    {
        if (host.Content is not UIElement content) return;
        host.Content = null;
        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 8, 0), Content = content
        };
        var heading = new TextBlock
        {
            Text = title, FontFamily = (FontFamily)FindResource("Font.Display"),
            FontSize = (double)FindResource("Type.Subtitle"), FontWeight = FontWeights.SemiBold, Foreground = Themed("Text.Heading")
        };
        var subtitle = new TextBlock
        {
            Text = runner, FontSize = (double)FindResource("Type.Small"), Foreground = Themed("Text.Muted"), Margin = new Thickness(0, 2, 0, 16)
        };
        var close = new Button { Content = "Close", Style = (Style)FindResource("PatriotBlueButton"), Padding = new Thickness(22, 8, 22, 8), IsCancel = true };
        var win = NewDialog($"{runner}: {Localizer.T(title)}", 980, 800);
        win.MinWidth = 700;
        win.MinHeight = 460;
        var grid = new Grid { Margin = new Thickness(24, 20, 20, 20) };
        for (var i = 0; i < 4; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = i == 2 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        grid.Children.Add(heading);
        Grid.SetRow(subtitle, 1); grid.Children.Add(subtitle);
        Grid.SetRow(scroller, 2); grid.Children.Add(scroller);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        bar.Children.Add(close);
        Grid.SetRow(bar, 3); grid.Children.Add(bar);
        win.Content = grid;
        close.Click += (_, _) => win.Close();
        win.Closed += (_, _) => { scroller.Content = null; host.Content = content; };
        win.ShowDialog();
    }

    /// <summary>The state pill on a runner page's banner (as on Launch and CNF): a short state, its colour in the dot.</summary>
    private static void SetPagePill(TextBlock pill, Ellipse dot, Ellipse lineDot,
                                    bool running, bool busy, bool installed)
    {
        var (text, key) = running ? ("Running...", "Accent.Light")
            : busy ? ("Working...", "Accent.Light")
            : installed ? ("Installed", "Status.SuccessVivid")
            : ("Not installed", "Text.StatusIdle");
        pill.Text = text;
        dot.SetResourceReference(Avalonia.Controls.Shapes.Shape.FillProperty, key);
        lineDot.SetResourceReference(Avalonia.Controls.Shapes.Shape.FillProperty, key);
    }

    private bool _checkingChannel;

    /// <summary>A failed check must not clear a pending update or restore the old card's buttons.</summary>
    private async void VodkaCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { } bogdy && IsBogdy(bogdy)) { await BogdyCheckAsync(); return; }
        if (Selected is { } vodka && IsVodkaPlain(vodka))
        {
            if (Progress.IsIndeterminate || _launchCts != null) return;
            await CheckVodkaReleaseAsync(vodka);
            return;
        }
        if (Selected is not { } profile || !RunnerService.IsChannelRunner(profile)
            || _checkingChannel || Progress.IsIndeterminate || _launchCts != null) return;
        var log = _runnerLogs.WriterFor(profile.Id);
        _checkingChannel = true;
        SyncGitCheckButton();
        try
        {
            var dir = RunnerService.SourceDir(profile);
            if (!RunnerService.HasSource(profile))
            {
                log("Install the source before checking for updates.");
                return;
            }
            var state = VodkaSource.ReadState(dir);
            if (state.Channel != VodkaSource.Stable)
            {
                log("Only Stable releases are checked for updates. The installed source is not Stable.");
                return;
            }
            var request = ++_refreshCounter;
            var status = await _runners.CheckForUpdateAsync(profile);
            if (request != _refreshCounter || Selected != profile || Progress.IsIndeterminate || _launchCts != null
                || dir != RunnerService.SourceDir(profile) || state != VodkaSource.ReadState(dir)) return;
            if (status is not (UpdateStatus.UpToDate or UpdateStatus.UpdateAvailable))
            {
                if (RunnerInstalled(profile)) SyncCardInstallState(profile, installed: true);
                SetStatus("Could not check for updates", "Text.StatusIdle");
                log("Could not check for updates.");
                return;
            }
            var newer = status == UpdateStatus.UpdateAvailable;
            profile.HealthState = newer || VodkaBuildPending(profile) ? RunnerHealthState.UpdateAvailable
                : RunnerInstalled(profile) ? RunnerHealthState.UpToDate : RunnerHealthState.NotInstalled;
            if (newer) SetStatus("New update available", "Status.WarningVivid");
            else if (VodkaBuildPending(profile)) SetStatus("Source newer than build", "Status.WarningVivid");
            else SetStatus("Up to date", "Status.SuccessVivid");
            log(newer ? "A newer version is available. Use Update Source to update."
                : "Up to date.");
            UpdateRunnerLegendAndButtons(profile);
            UpdateCnfCards();
        }
        catch (Exception ex) { log("ERROR: " + ex.Message); }
        finally
        {
            _checkingChannel = false;
            SyncGitCheckButton();
        }
    }

    private static void SyncActionDock(Border dock)
    {
        var any = dock.Child is Panel panel && panel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible);
        dock.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Check for updates on Launch: the runner's own check (the answer shows in the status line under the name).</summary>
    private void PageRunnerCheck_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is { IsPageRunner: false })
        {
            // A git runner: the same check as when its card is selected; the answer shows in the pill.
            // A Custom Runner also reads its GitHub releases again and compares the installed one with the latest.
            if (!Progress.IsIndeterminate && _launchCts == null)
                _ = Selected is { IsCustom: true } custom ? CheckCustomRunnerAsync(custom) : RefreshVersionAsync();
            return;
        }
        if (Selected is not { IsPageRunner: true } p) return;
        // Check for updates runs when the card is picked: the Larp Based page must not open for that.
        if (IsCnfCard(p)) return;
        if (IsDarnerProfile(p)) DarnerCheck_Click(sender, e);
        else if (IsFoxHound(p)) FoxHoundCheck_Click(sender, e);
        else if (IsMiniXs(p)) MiniXsCheck_Click(sender, e);
        else ReVIctoryCheck_Click(sender, e);
    }

    /// <summary>Releases page on Launch: where the runner's releases are published.</summary>
    private void PageRunnerReleases_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { IsPageRunner: true } p) return;
        if (IsFoxHound(p)) { FoxHoundReleases_Click(sender, e); return; }
        // Original CNF and Gimzzy have their own releases on the community forge, not ReVIctory's.
        if (IsCnfCard(p))
        {
            var page = CnfCardRunner(p) == CnfRunner.Gimzzy ? GimzzyPage : CnfPage;
            AmericasLauncher.Services.ExternalLink.Open(page.TrimEnd('/') + "/releases");
            return;
        }
        if (!IsDarnerProfile(p)) { ReVIctoryReleases_Click(sender, e); return; }
        DarnerReleases_Click(sender, e);
    }

    /// <summary>Darner's releases page.</summary>
    private void DarnerReleases_Click(object sender, RoutedEventArgs e)
    {
        try { AmericasLauncher.Services.ExternalLink.Open($"{DarnerSite}/{DarnerRepo}/releases"); } catch { }
    }

    /// <summary>Open page on Launch: Darner's own page.</summary>
    private void PageRunnerOpen_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } p) return;   // Darner has no page of its own: its buttons are on its card
    }

    // ---- Favourites ----------------------------------------------------------------------------------------------

    private void ToggleFavorite_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;   // not a click on the card
        if (sender is not Button { Tag: RunnerProfile profile }) return;

        var nowFavorite = !_config.FavoriteRunnerIds.Contains(profile.Id, StringComparer.OrdinalIgnoreCase);
        _config.FavoriteRunnerIds.RemoveAll(x => SameId(x, profile.Id));
        if (nowFavorite) _config.FavoriteRunnerIds.Add(profile.Id);
        _configService.Save(_config);

        // The top runner of the list is the one Launch Game starts, so the selection follows the new order.
        RebuildLaunchList(selectFirst: true);
        _ = OnRunnerSelectionChangedAsync();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
#if AVALONIA
            if (RunnerBox.ContainerFromItem(profile) is not { } container) return;
#else
            if (RunnerBox.ItemContainerGenerator.ContainerFromItem(profile) is not DependencyObject container) return;
#endif
            if (FindByName<Button>(container, "StarButton") is not { } star) return;
            star.Focus();   // the card was rebuilt: keep keyboard and controller focus on its star
            if (nowFavorite) PopStar(star);
        });
    }

#if AVALONIA
    private IDisposable? _legendBinding;
#endif

#if AVALONIA
    /// <summary>As on Larp Based: a click on a runner's card also looks for updates, also on the one already shown.</summary>
    private void RunnerBox_CardClicked(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount != 1 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Dispatcher.UIThread.Post(RunnerOpened, DispatcherPriority.Background);   // also the card already selected
        for (var d = e.Source as Visual; d != null && d != RunnerBox; d = Avalonia.VisualTree.VisualExtensions.GetVisualParent(d))
        {
            if (d is Button) return;   // the star and the card's other buttons
            if (d is ListBoxItem { DataContext: RunnerProfile { IsAddItem: false } profile })
            {
                var shown = profile == Selected;
                Dispatcher.UIThread.Post(() =>
                {
                    // Selecting a runner built from source already checks it; the others are checked here.
                    if (Selected == profile && (shown || profile.IsPageRunner)) ClickCheckForUpdates();
                }, DispatcherPriority.Background);
                return;
            }
        }
    }
#else
    /// <summary>As on Larp Based: a click on a runner's card also looks for updates, also on the one already shown.</summary>
    private void RunnerBox_CardClicked(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount != 1) return;   // the second click of a double-click is not another request
        Dispatcher.BeginInvoke(RunnerOpened, DispatcherPriority.Background);   // also the card already selected
        for (var d = e.OriginalSource as DependencyObject; d != null && d != RunnerBox;
             d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is Primitives.ButtonBase) return;   // the star and the card's other buttons
            if (d is ListBoxItem { DataContext: RunnerProfile { IsAddItem: false } profile })
            {
                var shown = profile == Selected;
                Dispatcher.BeginInvoke(() =>
                {
                    // Selecting a runner built from source already checks it; the others are checked here.
                    if (Selected == profile && (shown || profile.IsPageRunner)) ClickCheckForUpdates();
                }, DispatcherPriority.Background);
                return;
            }
        }
    }
#endif

    /// <summary>Presses the shown runner's own "Check for updates", only when the player could press it now.</summary>
    private void ClickCheckForUpdates()
    {
        if (Selected is not { } p) return;
        // Downloaded runners are looked up whether installed or not, as on Larp Based; never while one is working.
        if (p.IsPageRunner)
        {
            if (!PageRunnerBusy(p)) PageRunnerCheck_Click(this, new RoutedEventArgs());
            return;
        }
        var button = RunnerService.IsChannelRunner(p) || IsBogdy(p) ? VodkaCheckButton : PageRunnerCheckButton;
        if (button is { IsEnabled: true, Visibility: Visibility.Visible })
#if AVALONIA
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
#else
            button.RaiseEvent(new RoutedEventArgs(Primitives.ButtonBase.ClickEvent));
#endif
    }

    private string? _revealedRunnerId;

    /// <summary>The banner's words rise and fade in when another runner is shown, on Launch and on Larp Based alike
    /// (skipped when Windows animations are off).</summary>
    private static void RevealBannerText(FrameworkElement text)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        var shift = new TranslateTransform(0, 10);
        text.RenderTransform = shift;
#if AVALONIA
        Anim.Run(text, OpacityProperty, 0, 1, 220);
        Anim.Run(shift, TranslateTransform.YProperty, 10, 0, 220);
#else
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(220);
        text.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, time) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, time) { EasingFunction = ease });
#endif
    }

    /// <summary>A short scale pop on the star that was just filled (skipped when Windows animations are off).</summary>
    private static void PopStar(FrameworkElement star)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
#if AVALONIA
        var scale = new ScaleTransform(1, 1);
        star.RenderTransformOrigin = RelativePoint.Center;
        star.RenderTransform = scale;
        foreach (var axis in new[] { ScaleTransform.ScaleXProperty, ScaleTransform.ScaleYProperty })
            scale.SetValue(axis, 1.3);
        DispatcherTimer.RunOnce(() =>
        {
            scale.Transitions =
            [
                new Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleXProperty, Duration = TimeSpan.FromMilliseconds(110) },
                new Avalonia.Animation.DoubleTransition { Property = ScaleTransform.ScaleYProperty, Duration = TimeSpan.FromMilliseconds(110) }
            ];
            scale.ScaleX = scale.ScaleY = 1;
        }, TimeSpan.FromMilliseconds(90));
#else
        var scale = new ScaleTransform(1, 1);
        star.RenderTransformOrigin = new Point(0.5, 0.5);
        star.RenderTransform = scale;
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), new CubicEase { EasingMode = EasingMode.EaseOut }));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
#endif
    }

    private static T? FindByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && fe.Name == name) return fe;
            if (FindByName<T>(child, name) is { } found) return found;
        }
        return null;
    }
}
