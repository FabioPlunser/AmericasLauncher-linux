// SPDX-License-Identifier: GPL-3.0-only
// Vodka's runtime files on Linux. On Windows the launcher runs the repository's scripts/get-runtimes.ps1; Linux has
// no PowerShell, so the same table of downloads and SHA-256 pins is read from that script and followed here. The
// script's Authenticode signature check has no Linux equivalent: the pinned hashes are what is checked.
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AmericasLauncher.Services;

internal static class VodkaRuntimeDownload
{
    internal sealed record RuntimeFile(string Name, string Sha256, string Source);
    internal sealed record Component(string Key, string Label, string Folder, string? Archive, string? ArchiveSha256,
        string? Base, IReadOnlyList<RuntimeFile> Files);

    private static readonly HttpClient Http = Create();

    /// <summary>Fetches a URL into a file. Replaced by the checks, which use no network.</summary>
    internal static Func<string, string, CancellationToken, Task> Fetch { get; set; } = Save;

    private static HttpClient Create()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AmericasLauncher");
        return http;
    }

    /// <summary>The components the script offers. Throws when the script is not laid out as expected, so nothing
    /// is downloaded on a guess. With <paramref name="only"/>, the other components are not looked at: a new one with
    /// another layout does not stop the rest.</summary>
    internal static Dictionary<string, Component> Parse(string script, IReadOnlyCollection<string>? only = null)
    {
        script = script.Replace("\r", "");
        var variables = Regex.Matches(script, @"^\$(\w+) = '([^']*)'$", RegexOptions.Multiline)
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.OrdinalIgnoreCase);
        var table = Regex.Match(script, @"^\$runtimes = @\{\n(.*?)^\}$", RegexOptions.Multiline | RegexOptions.Singleline);
        if (!table.Success) throw Unreadable("the list of runtimes is missing");

        var components = new Dictionary<string, Component>(StringComparer.OrdinalIgnoreCase);
        foreach (Match block in Regex.Matches(table.Groups[1].Value, @"^    (\w+) = @\{\n(.*?)^    \}$",
                     RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var key = block.Groups[1].Value;
            var body = block.Groups[2].Value;
            if (only != null && !only.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
            if (IsLatestShaders(body)) continue;   // no pinned files: LatestShadersAsync
            string? Field(string name)
            {
                var m = Regex.Match(body, @"^\s+" + name + @" = (?:'([^']*)'|""([^""]*)""|\$(\w+))\s*$", RegexOptions.Multiline);
                if (!m.Success) return null;
                if (m.Groups[1].Success) return m.Groups[1].Value;
                string Value(string variable) => variables.TryGetValue(variable, out var v) ? v
                    : throw Unreadable($"${variable} is not defined");
                return m.Groups[3].Success ? Value(m.Groups[3].Value)
                    : Regex.Replace(m.Groups[2].Value, @"\$(\w+)", v => Value(v.Groups[1].Value));
            }

            var files = Regex.Matches(body, @"\(New-RuntimeFile '([^']+)' '([0-9A-Fa-f]{64})'(?: '([^']+)')?\)")
                .Select(m => new RuntimeFile(m.Groups[1].Value, m.Groups[2].Value,
                    m.Groups[3].Success ? m.Groups[3].Value : m.Groups[1].Value)).ToList();
            var named = Regex.Matches(body, @"New-RuntimeFile\b").Count;
            if (files.Count == 0 || files.Count != named) throw Unreadable($"a file of {key} has no readable SHA-256");

            var folder = Field("Folder") ?? "";
            var archive = Field("Archive");
            var archiveHash = Field("ArchiveSha256");
            var from = Field("Base");
            if (files.Any(f => !IsRelative(f.Name)) || (folder != "" && !IsRelative(folder)))
                throw Unreadable($"{key} writes outside its folder");
            if (archive != null ? !IsHttps(archive) || archiveHash is not { Length: 64 } : from == null || !IsHttps(from))
                throw Unreadable($"{key} has no https download with a hash");
            components[key] = new Component(key, Field("Label") ?? key, folder, archive, archiveHash, from, files);
        }
        if (components.Count == 0) throw Unreadable("no runtime is listed");
        return components;
    }

    private static bool IsHttps(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    private static bool IsRelative(string path) =>
        !Path.IsPathRooted(path) && !path.Contains(':') && path.Split('/', '\\').All(part => part is not ("" or "." or ".."));

    private static InvalidDataException Unreadable(string why) =>
        new($"Vodka's get-runtimes.ps1 could not be read ({why}). Update Americas Launcher.");

    private static async Task<bool> Matches(string path, string sha256, CancellationToken ct)
    {
        if (!File.Exists(path)) return false;
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Save(string url, string path, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        await response.Content.CopyToAsync(output, ct);
    }

    /// <summary>Downloads the chosen components into <paramref name="destination"/>. A file is put there only after
    /// its hash matches; files that already match are left alone.</summary>
    internal static async Task DownloadAsync(string scriptPath, IEnumerable<string> keys, string destination,
        Action<string> log, CancellationToken ct = default)
    {
        var script = await File.ReadAllTextAsync(scriptPath, ct);
        var wanted = keys.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var shaders = wanted.FirstOrDefault(k => k.Equals("Shaders", StringComparison.OrdinalIgnoreCase));
        if (shaders != null && Regex.Match(script.Replace("\r", ""), @"^    Shaders = @\{\n(.*?)^    \}$",
                RegexOptions.Multiline | RegexOptions.Singleline) is { Success: true } block && IsLatestShaders(block.Groups[1].Value))
        {
            await LatestShadersAsync(destination, log, ct);
            wanted.Remove(shaders);
        }
        if (wanted.Count == 0) return;
        var all = Parse(script, wanted);
        foreach (var key in wanted)
        {
            if (!all.TryGetValue(key, out var component)) throw Unreadable($"it has no component {key}");
            var folder = Path.Combine(destination, component.Folder);
            var missing = new List<RuntimeFile>();
            foreach (var file in component.Files)
                if (!await Matches(Path.Combine(folder, file.Name), file.Sha256, ct)) missing.Add(file);
            if (missing.Count == 0) { log($"{component.Label} is already verified in '{folder}'."); continue; }

            var stage = Directory.CreateTempSubdirectory("larp-runtimes-").FullName;
            try
            {
                log($"Downloading {component.Label}...");
                ZipArchive? zip = null;
                try
                {
                    if (component.Archive != null)
                    {
                        var archive = Path.Combine(stage, "archive.part");
                        await Fetch(component.Archive, archive, ct);
                        if (!await Matches(archive, component.ArchiveSha256!, ct))
                            throw new InvalidDataException($"{component.Label} archive failed verification.");
                        zip = ZipFile.OpenRead(archive);
                    }
                    foreach (var file in missing)
                    {
                        var staged = Path.Combine(stage, "files", file.Name);
                        Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                        if (zip != null)
                            (zip.GetEntry(file.Source) ?? throw new InvalidDataException($"The archive does not contain '{file.Source}'."))
                                .ExtractToFile(staged);
                        else await Fetch($"{component.Base}/{file.Source}", staged, ct);
                        if (!await Matches(staged, file.Sha256, ct))
                            throw new InvalidDataException(file.Name + " failed verification.");
                    }
                }
                finally { zip?.Dispose(); }

                foreach (var file in missing)
                {
                    var target = Path.Combine(folder, file.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var part = target + "." + Guid.NewGuid().ToString("N") + ".part";
                    try
                    {
                        File.Copy(Path.Combine(stage, "files", file.Name), part);
                        File.Move(part, target, overwrite: true);
                    }
                    finally { File.Delete(part); }
                }
                log($"Verified runtime files are in '{folder}'.");
            }
            finally
            {
                try { Directory.Delete(stage, recursive: true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left in the temp folder */ }
            }
        }
    }

    private static bool IsLatestShaders(string body) =>
        Regex.IsMatch(body, @"^\s+LatestOgVodka = \$true\s*$", RegexOptions.Multiline);

    private const string LatestVodka = "https://github.com/skuza-oss/vodka/releases/latest/download/";

    /// <summary>
    /// Vodka-RDNA's Shaders: the shader-replace folder of Vodka's newest release, checked against the SHA256SUMS.txt of
    /// that release. Files of the previous pack (shader-pack-manifest.json) that the new one lacks are removed.
    /// </summary>
    private static async Task LatestShadersAsync(string destination, Action<string> log, CancellationToken ct)
    {
        var folder = Path.Combine(destination, "shader-replace");
        var manifest = Path.Combine(destination, "shader-pack-manifest.json");
        var stage = Directory.CreateTempSubdirectory("larp-runtimes-").FullName;
        try
        {
            var sums = Path.Combine(stage, "SHA256SUMS.txt");
            await Fetch(LatestVodka + "SHA256SUMS.txt", sums, ct);
            var hash = File.ReadLines(sums).Select(l => Regex.Match(l, @"^([0-9A-Fa-f]{64})\s+\*?vodka-win64\.zip\s*$"))
                .FirstOrDefault(m => m.Success)?.Groups[1].Value.ToLowerInvariant()
                ?? throw new InvalidDataException("Vodka's SHA256SUMS.txt does not list vodka-win64.zip.");

            var previous = ReadManifest(manifest);
            if (previous.Hash == hash && previous.Files.Count > 0)
            {
                var same = true;
                foreach (var (name, sha) in previous.Files) same = same && await Matches(Path.Combine(folder, name), sha, ct);
                if (same) { log($"Vodka's replacement shaders are already verified in '{folder}'."); return; }
            }

            log("Downloading Vodka's newest replacement shaders...");
            var archive = Path.Combine(stage, "archive.part");
            await Fetch(LatestVodka + "vodka-win64.zip", archive, ct);
            if (!await Matches(archive, hash, ct)) throw new InvalidDataException("Vodka's release archive failed verification.");

            var staged = Directory.CreateDirectory(Path.Combine(stage, "files")).FullName;
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            using (var zip = ZipFile.OpenRead(archive))
                foreach (var entry in zip.Entries)
                {
                    var m = Regex.Match(entry.FullName.Replace('\\', '/'), @"^shader-replace/([0-9A-Za-z_-][0-9A-Za-z._-]*)$");
                    if (!m.Success || m.Groups[1].Value.Contains("..")) continue;
                    var file = Path.Combine(staged, m.Groups[1].Value);
                    entry.ExtractToFile(file, overwrite: true);
                    await using var stream = File.OpenRead(file);
                    files[m.Groups[1].Value] = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
                }
            if (!files.Keys.Any(n => n.EndsWith(".dxil", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Vodka's release has no replacement shaders.");

            Directory.CreateDirectory(folder);
            foreach (var name in files.Keys)
            {
                var part = Path.Combine(folder, name + ".part");
                try
                {
                    File.Copy(Path.Combine(staged, name), part, overwrite: true);
                    File.Move(part, Path.Combine(folder, name), overwrite: true);
                }
                finally { File.Delete(part); }
            }
            foreach (var old in previous.Files.Keys.Where(n => !files.ContainsKey(n))) File.Delete(Path.Combine(folder, old));
            await File.WriteAllTextAsync(manifest, System.Text.Json.JsonSerializer.Serialize(
                new { tag = "latest", archiveSha256 = hash, files }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }), ct);
            log($"Installed {files.Count} replacement shader files into '{folder}'.");
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* left in the temp folder */ }
        }
    }

    private static (string Hash, Dictionary<string, string> Files) ReadManifest(string path)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return ("", files);
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            foreach (var f in json.RootElement.GetProperty("files").EnumerateObject())
                if (Path.GetFileName(f.Name) == f.Name && f.Name is not ("" or "." or "..")) files[f.Name] = f.Value.GetString() ?? "";
            return (json.RootElement.GetProperty("archiveSha256").GetString()?.ToLowerInvariant() ?? "", files);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return ("", new Dictionary<string, string>(StringComparer.Ordinal));
        }
    }
}
