// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

/// <summary>Accept old runner IDs at the file and shortcut boundaries. GPU names stay unchanged.</summary>
internal static class DarnerMigration
{
    private const string OldId = "nvidia";
    private const string NewId = "darner";

    internal static string NormalizeId(string id) =>
        string.Equals(id, OldId, StringComparison.OrdinalIgnoreCase) ? NewId : id;

    internal static void Apply(AppConfig config)
    {
        config.SelectedRunnerId = NormalizeId(config.SelectedRunnerId);
        config.OneClickRunnerId = NormalizeId(config.OneClickRunnerId);
        config.SteamRunnerId = NormalizeId(config.SteamRunnerId);
        RenameIn(config.FavoriteRunnerIds);
        RenameIn(config.DismissedFirstLaunchNotices);
        RenameIn(config.SeenNewTags, "runner:");
        RenameKey(config.LinkedRunners);
        RenameKey(config.GameStarts);
        RenameKey(config.PlayTime);
        RenameKey(config.SeriesS);
        RenameKey(config.ConsoleMode);
        RenameKey(config.Resolution);
        RenameKey(config.RunnerGpu);
        RenameKey(config.InstalledVersions);
    }

    private static void RenameIn(List<string>? ids, string prefix = "")
    {
        if (ids == null) return;
        var oldKey = prefix + OldId;
        var newKey = prefix + NewId;
        var index = ids.FindIndex(id => string.Equals(id, oldKey, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return;
        if (!ids.Contains(newKey, StringComparer.OrdinalIgnoreCase)) ids[index] = newKey;
        ids.RemoveAll(id => string.Equals(id, oldKey, StringComparison.OrdinalIgnoreCase));
    }

    // A file can contain both IDs after a manual edit. Keep the explicit Darner entry.
    internal static void RenameKey<T>(Dictionary<string, T>? entries)
    {
        if (entries == null) return;
        var key = entries.Keys.FirstOrDefault(id => string.Equals(id, OldId, StringComparison.OrdinalIgnoreCase));
        if (key != null && entries.Remove(key, out var value)) entries.TryAdd(NewId, value);
    }
}
