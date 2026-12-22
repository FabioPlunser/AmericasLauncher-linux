// SPDX-License-Identifier: GPL-2.0-only
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

/// <summary>
/// x3GPS (Alexr03/x3GPS) on the Mods page. Only releases tagged vX.Y.Z are used. The release zip x3GPS-vX.Y.Z.zip holds
/// one file, x3GPS.dll, which is copied into the mods folder of the runner the user picks. Remove deletes only that file.
/// </summary>
public static class X3GpsService
{
    public const string Repo = "Alexr03/x3GPS";
    public const string Dll = "x3GPS.dll";
    private static readonly Regex TagPattern = new(@"^v\d+\.\d+\.\d+$", RegexOptions.CultureInvariant);

    public sealed record Release(string Tag, string Url, string AssetName);

    /// <summary>The releases with a vX.Y.Z tag that have their x3GPS-X.Y.Z.zip, newest first as GitHub lists them.</summary>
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
            var asset = $"x3GPS-{tag}.zip";
            foreach (var a in rel.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != asset) continue;
                releases.Add(new Release(tag, a.GetProperty("browser_download_url").GetString()!, asset));
                break;
            }
        }
        return releases;
    }

    /// <summary>Downloads the release zip, unpacks it and returns the path of x3GPS.dll inside it.</summary>
    public static async Task<string> DownloadDllAsync(HttpClient http, Release release, Action<string> log, CancellationToken ct)
    {
        var work = Path.Combine(RunnerService.EffectiveRunnersRoot, "downloads", "x3gps", release.Tag);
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
        var dll = Directory.EnumerateFiles(extract, Dll, SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidOperationException("The x3GPS zip has no x3GPS.dll.");
        log($"[ok] x3GPS {release.Tag}: found {Dll}.");
        return dll;
    }

    /// <summary>Deletes the x3GPS.dll this launcher copied into a runner's mods folder, and forgets that install.</summary>
    public static void RemoveFrom(string key, string modsFolder, Action<string> log)
    {
        var file = Path.Combine(modsFolder, Dll);
        if (File.Exists(file))
        {
            File.Delete(file);
            log($"[ok] removed {Dll} from {modsFolder}");
        }
        Forget(key);
    }

    private static string StatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AmericasLauncher", "x3gps-installs.txt");

    /// <summary>Which runner got which x3GPS tag: key (vodka, vodka-rdna, larpcity, darner) to tag.</summary>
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

    public static void SetInstalled(string key, string tag)
    {
        var map = Installed();
        map[key] = tag;
        Save(map);
    }

    private static void Forget(string key)
    {
        var map = Installed();
        map.Remove(key);
        Save(map);
    }

    private static void Save(Dictionary<string, string> map)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllLines(StatePath, map.Select(kv => kv.Key + "\t" + kv.Value));
    }
}
