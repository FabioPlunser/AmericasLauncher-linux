// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.Text.Json;
using AmericasLauncher.Models;

namespace AmericasLauncher.Services;

public static class Paths
{
    // Create: on Unix an absent folder would otherwise come back as "".
    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create);

    // Resolve once. Adding or removing the marker while the launcher is open must
    // never split a session's settings or save exports across two locations.
    public const string PortableMarker = "portable.txt";
    public const string PortableFolder = "LauncherData";
    public static readonly bool IsPortable = File.Exists(Path.Combine(LauncherUpdateService.PortableDir, PortableMarker));
    public static readonly string DataHome = IsPortable
        ? Path.Combine(LauncherUpdateService.PortableDir, PortableFolder)
        : LocalAppData;
    public static readonly string Root = Path.Combine(DataHome, "AmericasLauncher");

    /// <summary>The Wine (Proton) prefix the runners run in on Linux.</summary>
    public static string Prefix => Path.Combine(Root, "prefix");

    /// <summary>%LOCALAPPDATA% as the runners see it: inside the prefix on Linux.</summary>
    public static string GameLocalAppData => OperatingSystem.IsWindows()
        ? DataHome
        : Path.Combine(Prefix, "drive_c", "users", "steamuser", "AppData", "Local");

    public static string ConfigFile => Path.Combine(Root, "config.json");
}

public sealed class ConfigService
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    // Serializes concurrent config.json writes from UI and background callers so two saves never race
    // on File.Replace / config.json.bak.
    private static readonly object SaveLock = new();
    private static readonly int[] RetryDelaysMs = [25, 50, 100, 200];

    /// <summary>config.json as it was before the last save: read when config.json itself cannot be.</summary>
    private static string BackupFile => Paths.ConfigFile + ".bak";

    /// <summary>
    /// Reads config.json. A file that cannot be read (cut off by a crash or a full disk, or edited by hand) is kept as
    /// config.json.corrupt and the copy from before the last save is used; only without one do the defaults apply.
    /// </summary>
    public AppConfig Load()
    {
        if (TryRead(Paths.ConfigFile) is { } config) return config;
        try
        {
            if (File.Exists(Paths.ConfigFile))
            {
                File.Copy(Paths.ConfigFile, Paths.ConfigFile + ".corrupt", overwrite: true);
                File.Delete(Paths.ConfigFile);   // else the next save would keep the unreadable file as the .bak
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* the copy is only a help */ }
        return TryRead(BackupFile) ?? new AppConfig();
    }

    internal static AppConfig? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var config = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path));
            if (config != null) DarnerMigration.Apply(config);
            return config;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Raised when config.json cannot be written. The settings stay in memory for this session.</summary>
    public event Action<Exception>? SaveFailed;

    /// <summary>
    /// Writes config.json through a temporary file, so a crash while saving never leaves half a file, and keeps the
    /// file it replaces as config.json.bak.
    /// </summary>
    public void Save(AppConfig config)
    {
        try { SaveOrThrow(config); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            SaveFailed?.Invoke(ex);
        }
    }

    // Installation must be able to undo its file replacement if settings cannot be committed.
    internal void SaveOrThrow(AppConfig config)
    {
        var json = JsonSerializer.Serialize(config, Options);
        lock (SaveLock)
            WriteAtomically(Paths.ConfigFile, BackupFile, json);
    }

    // Windows ReplaceFileW (File.Replace) transiently fails with Win32 error 1175
    // (ERROR_UNABLE_TO_REMOVE_REPLACED) or sharing violations when Explorer, antivirus, or another
    // thread briefly touches config.json or config.json.bak. Retry with short backoff, and if the
    // 3-file ReplaceFileW swap still fails, copy the backup best-effort and overwrite via File.Move.
    internal static void WriteAtomically(string path, string backupPath, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, content);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (File.Exists(path))
                        File.Replace(temp, path, backupPath, ignoreMetadataErrors: true);
                    else
                        File.Move(temp, path);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < RetryDelaysMs.Length)
                    {
                        Thread.Sleep(RetryDelaysMs[attempt]);
                        continue;
                    }
                    // Final fallback: preserve a backup best-effort, then replace config.json with
                    // MoveFileExW(MOVEFILE_REPLACE_EXISTING), which succeeds when config.json.bak is locked
                    // or when ReplaceFileW cannot remove the replaced file (Win32 1175).
                    try { if (File.Exists(path)) File.Copy(path, backupPath, overwrite: true); }
                    catch (Exception backupEx) when (backupEx is IOException or UnauthorizedAccessException) { }
                    try { File.Move(temp, path, overwrite: true); }
                    catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                    {
                        // A running runner can hold the folder (VODKA #4700) so that renames fail while a plain
                        // write into the existing file still works. Write it in place as the last resort; the
                        // backup above was already kept, so the previous settings are not lost.
                        try { File.WriteAllText(path, content); }
                        catch (Exception writeEx) when (writeEx is IOException or UnauthorizedAccessException)
                        {
                            throw new AggregateException(moveEx, writeEx);
                        }
                    }
                    return;
                }
            }
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The runner list. It is read from Data\runners.json next to the exe; if that file is missing, unreadable or
    /// broken, the copy built into the exe is used and written back, so the launcher still starts (and repairs itself).
    /// Hand edits are kept until a build ships a different list; they are then saved as runners.json.bak.
    /// </summary>
    public static List<RunnerProfile> LoadProfiles() =>
        LoadRunnerList(Path.Combine(AppContext.BaseDirectory, "Data", "runners.json"), ReadEmbeddedRunners());

    internal static List<RunnerProfile> LoadRunnerList(string path, string embedded)
    {
        var shippedPath = path + ".shipped";   // the built-in list the file was last written from
        var onDisk = TryReadText(path);
        if (ParseRunners(embedded) is not { } bundled)
            return onDisk == null ? new() : ParseRunners(onDisk) ?? new();
        if (onDisk == null && File.Exists(path)) return bundled;  // locked, not missing
        var shipped = TryReadText(shippedPath);

        // Older versions didn't write a marker. Without a readable baseline we
        // cannot distinguish a hand edit from a previous version's defaults.
        // Record this build as the baseline and leave a valid file byte for byte.
        if (onDisk != null && (onDisk == embedded || shipped == embedded || shipped == null || ParseRunners(shipped) == null)
            && ParseRunners(onDisk) is { } kept)
        {
            if (shipped != embedded) TryWrite(shippedPath, embedded, File.Exists(shippedPath));
            return kept;
        }

        // Replace and back up in one operation. A failed backup must leave the only copy of a hand edit intact.
        string? backup = null;
        if (onDisk != null && (onDisk != shipped || ParseRunners(onDisk) == null))
            backup = File.Exists(path + ".bak") ? $"{path}.{Guid.NewGuid():N}.bak" : path + ".bak";
        if (TryWrite(path, embedded, onDisk != null, backup))
            TryWrite(shippedPath, embedded, File.Exists(shippedPath));
        return bundled;
    }

    internal static List<RunnerProfile>? ParseRunners(string json)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<RunnerProfile>>(json);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (list is not { Count: > 0 }) return null;
            foreach (var profile in list)
            {
                if (profile == null || string.IsNullOrWhiteSpace(profile.Id)) return null;
                profile.Id = DarnerMigration.NormalizeId(profile.Id);
                if (!ids.Add(profile.Id)) return null;
            }
            return list;
        }
        catch (JsonException) { return null; }
    }

    private static string? TryReadText(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool TryWrite(string path, string text, bool replace, string? backup = null)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, text);
            if (replace) File.Replace(temp, path, backup);
            else File.Move(temp, path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    private static string ReadEmbeddedRunners()
    {
        using var stream = typeof(ConfigService).Assembly.GetManifestResourceStream("Data/runners.json");
        if (stream == null) return "[]";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
