// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// ViceX (DracoZs/ViceX) on the Mods page. Only releases tagged vX.Y.Z are used (not launcher-vX.Y.Z tags). The release
/// zip ViceX-X.Y.Z.zip has a mods folder; its files are copied into the mods folder of the runner the user picks. The
/// launcher remembers which files it copied, so Remove deletes only those and nothing else in the runner's mods folder.
/// </summary>
public static class ViceXService
{
    public const string Repo = "DracoZs/ViceX";
    private static readonly Regex TagPattern = new(@"^v\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    public sealed record Release(string Tag, string Version, string Url, string AssetName);

    /// <summary>The releases with a vX.Y.Z tag that have their ViceX-X.Y.Z.zip, newest first as GitHub lists them.</summary>
    public static async Task<List<Release>> ListAsync(HttpClient http, CancellationToken ct = default)
    {
        using var resp = await http.GetAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var releases = new List<Release>();
        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.GetProperty("draft").GetBoolean()) continue;
            var tag = rel.GetProperty("tag_name").GetString() ?? "";
            if (!TagPattern.IsMatch(tag)) continue;
            var version = tag[1..];
            var asset = $"ViceX-{version}.zip";
            foreach (var a in rel.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != asset) continue;
                releases.Add(new Release(tag, version, a.GetProperty("browser_download_url").GetString()!, asset));
                break;
            }
        }
        return releases;
    }

    /// <summary>Downloads the release zip, unpacks it and returns its mods folder.</summary>
    public static async Task<string> DownloadModsAsync(HttpClient http, Release release, Action<string> log, CancellationToken ct)
    {
        var work = Path.Combine(RunnerService.EffectiveRunnersRoot, "downloads", "vicex", release.Tag);
        if (Directory.Exists(work)) Directory.Delete(work, true);
        Directory.CreateDirectory(work);
        var zip = Path.Combine(work, release.AssetName);
        log($"[..] Downloading {release.AssetName}...");
        using (var resp = await http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            await using var source = await resp.Content.ReadAsStreamAsync(ct);
            await using var target = File.Create(zip);
            await source.CopyToAsync(target, ct);
        }
        var extract = Path.Combine(work, "unpacked");
        ZipFile.ExtractToDirectory(zip, extract);
        var mods = FindMods(extract) ?? throw new InvalidOperationException("The ViceX zip has no mods folder.");
        log($"[ok] ViceX {release.Version}: found the mods folder.");
        return mods;
    }

    /// <summary>The mods folder at the top of the unpacked zip, or one folder down (when the zip wraps everything).</summary>
    private static string? FindMods(string root)
    {
        var direct = Path.Combine(root, "mods");
        if (Directory.Exists(direct)) return direct;
        foreach (var folder in Directory.GetDirectories(root))
        {
            var nested = Path.Combine(folder, "mods");
            if (Directory.Exists(nested)) return nested;
        }
        return null;
    }

    /// <summary>Copies the files of the ViceX mods folder into a runner's mods folder. Same-name files are replaced; others stay.
    /// Returns the copied files, relative to the mods folder.</summary>
    public static List<string> CopyInto(string modsSource, string modsTarget, Action<string> log)
    {
        var copied = new List<string>();
        foreach (var file in Directory.EnumerateFiles(modsSource, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(modsSource, file);
            var destination = Path.Combine(modsTarget, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
            log($"[ok] {relative}");
            copied.Add(relative);
        }
        return copied;
    }

    /// <summary>Deletes exactly the files ViceX copied into this runner's mods folder (and the folders that become empty because of them).</summary>
    public static int RemoveFrom(string key, string modsFolder, Action<string> log)
    {
        var removed = 0;
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relative in FilesOf(key))
        {
            var path = Path.Combine(modsFolder, relative);
            if (File.Exists(path))
            {
                File.Delete(path);
                log($"[ok] removed {relative}");
                removed++;
            }
            if (Path.GetDirectoryName(path) is { } folder) folders.Add(folder);
        }
        // Deepest folders first; only folders inside the mods folder, and only when they are empty now.
        foreach (var folder in folders.OrderByDescending(f => f.Length))
        {
            if (folder.Length <= modsFolder.TrimEnd('\\').Length || !Directory.Exists(folder)) continue;
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }
        Forget(key);
        return removed;
    }

    private static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher", "vicex-installs.txt");

    private static string FilesStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher", "vicex-files.txt");

    /// <summary>Which runner got which ViceX tag: key (vodka, vodka-rdna, larpcity, darner) to tag.</summary>
    public static Dictionary<string, string> Installed()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!File.Exists(StatePath)) return map;
            foreach (var line in File.ReadAllLines(StatePath))
            {
                var parts = line.Split('\t');
                if (parts.Length == 2 && parts[0].Length > 0) map[parts[0]] = parts[1];
            }
        }
        catch (IOException) { }
        return map;
    }

    /// <summary>The files ViceX copied for a runner (relative to its mods folder).</summary>
    private static List<string> FilesOf(string key)
    {
        var list = new List<string>();
        try
        {
            if (!File.Exists(FilesStatePath)) return list;
            foreach (var line in File.ReadAllLines(FilesStatePath))
            {
                var parts = line.Split('\t');
                if (parts.Length == 2 && string.Equals(parts[0], key, StringComparison.OrdinalIgnoreCase)) list.Add(parts[1]);
            }
        }
        catch (IOException) { }
        return list;
    }

    /// <summary>Records a runner's install: its tag, and the files copied (replacing an earlier record for that runner).</summary>
    public static void SetInstalled(string key, string tag, IEnumerable<string> copiedFiles)
    {
        var map = Installed();
        map[key] = tag;
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllLines(StatePath, map.Select(kv => kv.Key + "\t" + kv.Value));

        var lines = ReadFileLines().Where(l => !l.StartsWith(key + "\t", StringComparison.OrdinalIgnoreCase)).ToList();
        lines.AddRange(copiedFiles.Select(f => key + "\t" + f));
        File.WriteAllLines(FilesStatePath, lines);
    }

    private static void Forget(string key)
    {
        var map = Installed();
        map.Remove(key);
        File.WriteAllLines(StatePath, map.Select(kv => kv.Key + "\t" + kv.Value));
        File.WriteAllLines(FilesStatePath, ReadFileLines().Where(l => !l.StartsWith(key + "\t", StringComparison.OrdinalIgnoreCase)));
    }

    private static List<string> ReadFileLines()
    {
        try { return File.Exists(FilesStatePath) ? File.ReadAllLines(FilesStatePath).ToList() : new List<string>(); }
        catch (IOException) { return new List<string>(); }
    }
}
