// SPDX-License-Identifier: GPL-2.0-only
// What behaves differently on Linux. Run on Linux: dotnet run --project tests/LinuxChecks
// An argument names a downloaded get-runtimes.ps1 of Vodka, to check that today's script can still be read;
// a second one an unpacked Leonida Exchange release.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using AmericasLauncher.Models;
using AmericasLauncher.Services;

if (!OperatingSystem.IsLinux()) { Console.WriteLine("These checks are for Linux."); return; }

void Check(bool ok, string what) { if (!ok) throw new Exception("Failed: " + what); Console.WriteLine("PASS " + what); }
async Task<bool> Refused(Func<Task> action)
{
    try { await action(); return false; }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return true; }
}

var root = Directory.CreateTempSubdirectory("linux-checks-").FullName;
var oldHome = Environment.GetEnvironmentVariable("HOME");
try
{
    // ---- Vodka Runtime: the script's table is followed, and only hash-matching files are kept ----
    var dll = Encoding.UTF8.GetBytes("a runtime");
    var hash = Convert.ToHexString(SHA256.HashData(dll));
    var script = Path.Combine(root, "get-runtimes.ps1");
    File.WriteAllText(script, $$"""
        $base = 'https://example.invalid/sdk'
        $runtimes = @{
            One = @{
                Label = 'One 1.0'
                Folder = 'one'
                Base = "$base/bin"
                Files = @(
                    (New-RuntimeFile 'one.dll' '{{hash}}' 'x64/one.dll')
                )
            }
        }
        """.Replace("\r", ""));
    var asked = new List<string>();
    var served = dll;
    VodkaRuntimeDownload.Fetch = (url, path, _) => { asked.Add(url); File.WriteAllBytes(path, served); return Task.CompletedTask; };
    var out1 = Path.Combine(root, "out");
    await VodkaRuntimeDownload.DownloadAsync(script, ["one"], out1, _ => { });
    Check(asked is ["https://example.invalid/sdk/bin/x64/one.dll"] && File.ReadAllBytes(Path.Combine(out1, "one", "one.dll")).SequenceEqual(dll),
        "a matching runtime file is put in place");
    await VodkaRuntimeDownload.DownloadAsync(script, ["one"], out1, _ => { });
    Check(asked.Count == 1, "a verified file is not downloaded again");
    served = Encoding.UTF8.GetBytes("tampered");
    var out2 = Path.Combine(root, "out2");
    Check(await Refused(() => VodkaRuntimeDownload.DownloadAsync(script, ["one"], out2, _ => { }))
          && !File.Exists(Path.Combine(out2, "one", "one.dll")), "a file with another hash is refused");
    File.WriteAllText(script, File.ReadAllText(script).Replace("'one.dll'", "'../one.dll'"));
    Check(await Refused(() => VodkaRuntimeDownload.DownloadAsync(script, ["one"], out2, _ => { })), "a script writing outside its folder is refused");
    if (args.Length > 0)
    {
        var real = VodkaRuntimeDownload.Parse(File.ReadAllText(args[0]));
        Check(new[] { "D3D12", "SDL3", "DLSS", "DLSSRR", "DLSSINT8", "Streamline", "MFG", "FSR", "XeSS" }.All(real.ContainsKey),
            "today's get-runtimes.ps1 is read: " + string.Join(", ", real.Values.Select(c => $"{c.Key} {c.Files.Count}")));
    }

    // Vodka-RDNA's Shaders component has no pinned files: they come from Vodka's newest release and its SHA256SUMS.txt.
    var release = Path.Combine(root, "vodka-win64.zip");
    using (var zip = ZipFile.Open(release, ZipArchiveMode.Create))
        foreach (var name in new[] { "shader-replace/00aa.pixel.dxil", "shader-replace/../../evil.dxil", "vodka.exe" })
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(name);
        }
    File.WriteAllText(script, "$runtimes = @{\n    Shaders = @{\n        Folder = 'shader-replace'\n        LatestOgVodka = $true\n        Files = $shaderFiles\n    }\n}\n");
    var releaseHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(release)));
    asked.Clear();
    VodkaRuntimeDownload.Fetch = (url, path, _) =>
    {
        asked.Add(url);
        if (url.EndsWith(".txt")) File.WriteAllText(path, $"{releaseHash}  vodka-win64.zip\n"); else File.Copy(release, path);
        return Task.CompletedTask;
    };
    var out3 = Path.Combine(root, "out3");
    Directory.CreateDirectory(Path.Combine(out3, "shader-replace"));
    File.WriteAllText(Path.Combine(out3, "shader-replace", "old.dxil"), "old");
    File.WriteAllText(Path.Combine(out3, "shader-replace", "mine.dxil"), "mine");
    File.WriteAllText(Path.Combine(out3, "shader-pack-manifest.json"), """{"archiveSha256":"0","files":{"old.dxil":"0"}}""");
    await VodkaRuntimeDownload.DownloadAsync(script, ["Shaders"], out3, _ => { });
    Check(Directory.GetFiles(Path.Combine(out3, "shader-replace")).Select(Path.GetFileName).Order() is var packed
          && packed.SequenceEqual(["00aa.pixel.dxil", "mine.dxil"]) && !File.Exists(Path.Combine(root, "evil.dxil")),
        "Vodka-RDNA's shaders come from Vodka's release, and only the old pack's files are removed");
    await VodkaRuntimeDownload.DownloadAsync(script, ["Shaders"], out3, _ => { });
    Check(asked.Count == 3, "an unchanged shader pack is not downloaded again");

    // ---- Vodka's saves and mods move to the new folder ----
    void Seed(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    var oldVodka = Path.Combine(root, "old-larp");
    var newVodka = Path.Combine(root, "new-vodka");
    Seed($"{oldVodka}/data/save.dat", "save");
    Seed($"{oldVodka}/mods/a.asi", "old mod");
    Directory.CreateDirectory($"{newVodka}/data");
    Seed($"{newVodka}/mods/b.asi", "new mod");
    Check(VodkaFolderMigration.MoveFolders(oldVodka, newVodka, ["data", "cache", "mods"], _ => { })
          && File.ReadAllText($"{newVodka}/data/save.dat") == "save" && !Directory.Exists($"{oldVodka}/data")
          && File.Exists($"{oldVodka}/mods/a.asi") && !File.Exists($"{newVodka}/mods/a.asi"),
        "Vodka's saves move into an empty folder, and nothing is mixed into one in use");
    if (Directory.Exists("/dev/shm") && new DriveInfo("/dev/shm").Name != new DriveInfo(root).Name)
    {
        var other = Directory.CreateTempSubdirectory("linux-checks-").FullName;
        var shm = Path.Combine("/dev/shm", Path.GetFileName(other));
        try
        {
            Seed($"{shm}/data/sub/save.dat", "far");
            Check(VodkaFolderMigration.MoveFolders(shm, other, ["data"], _ => { }) && File.ReadAllText($"{other}/data/sub/save.dat") == "far"
                  && !Directory.Exists($"{shm}/data"), "saves on another disk move too");
        }
        finally { Directory.Delete(other, true); Directory.Delete(shm, true); }
    }

    // ---- Permissions survive unpacking and moving ----
    var archive = Path.Combine(root, "package.zip");
    using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
    {
        var run = zip.CreateEntry("Larp/linux/run.sh");
        run.ExternalAttributes = Convert.ToInt32("100755", 8) << 16;
        using (var w = new StreamWriter(run.Open())) w.Write("#!/bin/sh\n");
        using (var w = new StreamWriter(zip.CreateEntry("Larp/bin/larp.exe").Open())) w.Write("exe");
    }
    var target = Path.Combine(root, "cnf");
    RunnerPackage.Install(archive, target, "bin/larp.exe", _ => false);
    var runSh = Path.Combine(target, "linux", "run.sh");
    Check((File.GetUnixFileMode(runSh) & UnixFileMode.UserExecute) != 0, "a script in a package stays executable");

    var pack = Path.Combine(target, "bin", "pack");
    File.WriteAllText(pack, "read only");
    new FileInfo(pack).IsReadOnly = true;
    var moved = Path.Combine(root, "moved");
    FolderTransfer.CopyThenRemove(target, moved, new Progress<(long, long)>(), FolderTransfer.Measure(target));
    Check(!Directory.Exists(target) && File.Exists(Path.Combine(moved, "bin", "pack"))
          && (File.GetUnixFileMode(Path.Combine(moved, "linux", "run.sh")) & UnixFileMode.UserExecute) != 0,
        "a copied folder keeps permissions and the original is removed");

    // /home -> var/home (Bazzite, Silverblue): a link above the folder is normal; the folder itself must be real.
    var real2 = Directory.CreateDirectory(Path.Combine(root, "var", "home", "games")).FullName;
    Directory.CreateSymbolicLink(Path.Combine(root, "home"), Path.Combine(root, "var", "home"));
    var viaLink = Path.Combine(root, "home", "games", "runner");
    RunnerPackage.Install(archive, viaLink, "bin/larp.exe", _ => false);
    Check(File.Exists(Path.Combine(real2, "runner", "bin", "larp.exe")), "installs below a linked parent folder");
    Directory.CreateSymbolicLink(Path.Combine(root, "linked"), real2);
    Check(await Refused(() => Task.Run(() => FolderTransfer.Move(Path.Combine(root, "linked"), Path.Combine(root, "elsewhere"),
        new Progress<(long, long)>(), 0))), "a linked folder itself is not moved");

    // ---- Finding the game, runners and Steam libraries ----
    var home = Directory.CreateDirectory(Path.Combine(root, "user")).FullName;
    Environment.SetEnvironmentVariable("HOME", home);
    var library = Directory.CreateDirectory(Path.Combine(root, "drive", "SteamLibrary", "steamapps", "common")).FullName;
    var steamapps = Directory.CreateDirectory(Path.Combine(home, ".local", "share", "Steam", "steamapps")).FullName;
    File.WriteAllText(Path.Combine(steamapps, "libraryfolders.vdf"),
        "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + Path.Combine(root, "drive", "SteamLibrary") + "\"\n\t}\n}\n");
    Check(InstallFinder.DefaultRoots() is var roots && roots.Contains(library) && !roots.Contains("/"),
        "Steam libraries are searched, the whole system is not");
    var checkout = Path.Combine(root, "checkout");
    var built = Directory.CreateDirectory(Path.Combine(checkout, "target", "x86_64-pc-windows-msvc", "release")).FullName;
    File.WriteAllText(Path.Combine(built, "vodka.exe"), "");
    Check(InstallFinder.Identify(checkout, new Dictionary<string, string>()) is [{ RunnerId: "vodka" } found] && found.Folder == checkout,
        "a source build made on Linux is found");

    // ---- Vodka's recommended runtime paths follow the executable and use Proton paths ----
    using var profilesStream = typeof(ConfigService).Assembly.GetManifestResourceStream("Data/runners.json")!;
    using var profilesReader = new StreamReader(profilesStream);
    var profiles = ConfigService.ParseRunners(profilesReader.ReadToEnd())!;
    var vodkaProfile = profiles.Single(p => p.Id == "vodka");
    var vodkaPreset = vodkaProfile.PresetFor("nvidia")!;
    var vodkaOptions = LaunchService.MergeOptions(vodkaProfile, vodkaPreset, null, checkout, built, false);
    var expectedRuntimePaths = new Dictionary<string, string>
    {
        ["LARP_DLSS_PATH"] = "dlss",
        ["LARP_STREAMLINE_DIR"] = "streamline",
        ["LARP_FSR_PATH"] = "fsr",
        ["LARP_XESS_PATH"] = "xess",
        ["LARP_MFG_UNLOCKER"] = "mfg/MFGUnlocker.dll"
    };
    Check(expectedRuntimePaths.Keys.All(k => !vodkaOptions.Env.ContainsKey(k)), "runtimes that were not downloaded are not named to Vodka");
    foreach (var folder in new[] { "dlss", "streamline", "fsr", "xess", "mfg" }) Directory.CreateDirectory(Path.Combine(built, folder));
    File.WriteAllText(Path.Combine(built, "mfg", "MFGUnlocker.dll"), "");
    vodkaOptions = LaunchService.MergeOptions(vodkaProfile, vodkaPreset, null, checkout, built, false);
    Check(expectedRuntimePaths.All(pair => vodkaOptions.Env[pair.Key]
            == "Z:" + Path.Combine(built, pair.Value).Replace('/', '\\')),
        "Vodka runtime presets point beside the cross-built executable as Windows paths");

    var rdnaProfile = profiles.Single(p => p.Id == "vodka-rdna");
    var rdnaPreset = rdnaProfile.PresetFor("amd") ?? rdnaProfile.PresetFor("nvidia");
    var rdnaOptions = LaunchService.MergeOptions(rdnaProfile, rdnaPreset, null, checkout, built, false);
    Check(rdnaOptions.Env["LARP_FSR_PATH"] == "Z:" + Path.Combine(built, "fsr").Replace('/', '\\'),
        "Vodka-RDNA runtime presets use the same paths");

    var linkedDir = Directory.CreateDirectory(Path.Combine(root, "linked vodka")).FullName;
    Directory.CreateDirectory(Path.Combine(linkedDir, "dlss"));
    var overrides = new RunnerLaunchOptions { Env = { ["LARP_DLSS_PATH"] = @"D:\custom dlss", ["LARP_FSR_PATH"] = "" } };
    var linkedOptions = LaunchService.MergeOptions(vodkaProfile, vodkaPreset, overrides, linkedDir, linkedDir, true);
    Check(linkedOptions.Env["LARP_DLSS_PATH"] == @"D:\custom dlss"
        && linkedOptions.Env["LARP_FSR_PATH"] == ""
        && !linkedOptions.Env.ContainsKey("LARP_STREAMLINE_DIR"),
        "Vodka linked copies retain explicit overrides and skip missing runtimes");
    var linkedDefaults = LaunchService.MergeOptions(vodkaProfile, vodkaPreset, null, linkedDir, linkedDir, true);
    Check(linkedDefaults.Env["LARP_DLSS_PATH"] == "Z:" + Path.Combine(linkedDir, "dlss").Replace('/', '\\'),
        "Vodka linked copies find runtime folders beside their executable");
    // ---- A log for someone else names no home folder ----
    var preview = LogExport.Preview($"{home}/Games/x.exe Z:{home.Replace('/', '\\')}\\y.log /home/somebody/z /var/home/other/w",
        "", "", home);
    Check(!preview.Contains(home) && !preview.Contains("somebody") && !preview.Contains("other/") && !preview.Contains(home.Replace('/', '\\')),
        "Linux and Proton home paths are hidden");

    // ---- Advice for Linux ----
    var run1 = new RunDiagnosis(null);
    run1.Watch("memory allocation of 4096 bytes failed");
    Check(run1.Finish(1) is { } problem && !problem.Fix.Contains("Windows") && problem.Fix.Contains("swap"), "Linux advice for running out of memory");

    // ---- Mod installers (the Windows releases' batch files, done natively) ----
    string Dir(string name) => Directory.CreateDirectory(Path.Combine(root, name)).FullName;
    void Put(string path, string text = "new")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
    var kero = Dir("kerosene-zip");
    Put($"{kero}/bin/xinput1_4.dll");
    Put($"{kero}/mods/Kerosene.asi");
    Put($"{kero}/mods/ViceHook.dll");
    var larp = Dir("larp");
    Put($"{larp}/bin/XInput1_4.dll", "other");
    Put($"{larp}/mods/Kerosene/settings.ini", "mine");
    ModInstallers.Kerosene(kero, new($"{larp}/mods", $"{larp}/bin"));
    Check(File.ReadAllText($"{larp}/bin/XInput1_4.dll") == "new" && !File.Exists($"{larp}/bin/xinput1_4.dll"),
        "Kerosene's loader replaces a file of the same name in another case");
    Check(Directory.GetFiles($"{larp}/Kerosene-backup", "xinput1_4.dll", SearchOption.AllDirectories) is [var kept] &&
        File.ReadAllText(kept) == "other" && File.ReadAllText($"{larp}/mods/Kerosene/settings.ini") == "mine",
        "Kerosene saves what it replaces and keeps the settings");

    var darner = Dir("darner");
    Put($"{darner}/darner-settings.txt", "FPS=60\nDARNER_MODS=0\n");
    ModInstallers.EnableDarnerMods(darner);
    Check(File.ReadAllLines($"{darner}/darner-settings.txt") is ["FPS=60", "DARNER_MODS=1"], "darner's mods folder is turned on");

    var menyoo = Dir("menyoo-zip");
    Put($"{menyoo}/dxgi.dll", "menyoo");
    Put($"{menyoo}/config/menyooConfig.example.ini", "default");
    Put($"{menyoo}/config/rvas.json", "table2");
    var exeDir = Dir("menyoo-runner");
    Put($"{exeDir}/menyooStuff/menyooConfig.ini", "mine");
    Put($"{exeDir}/menyooStuff/rvas.json", "table1");
    Check(ModInstallers.Menyoo(menyoo, exeDir, "both", "v1") == "dxgi.dll" &&
        File.ReadAllText($"{exeDir}/menyooStuff/menyooConfig.ini") == "mine" &&
        File.ReadAllText($"{exeDir}/menyooStuff/rvas.json") == "table2", "Menyoo keeps the player's settings and updates the address table");
    Check(ModInstallers.RemoveMenyoo(exeDir) && !File.Exists($"{exeDir}/dxgi.dll") && Directory.Exists($"{exeDir}/menyooStuff") &&
        !ModInstallers.RemoveMenyoo(exeDir), "Menyoo is removed, its folder stays");
    Put($"{exeDir}/dxgi.dll", "optiscaler");
    Check(ModInstallers.Menyoo(menyoo, exeDir, "both", "v1") == "version.dll" && File.ReadAllText($"{exeDir}/dxgi.dll") == "optiscaler",
        "another mod's dxgi.dll is left alone");

    var vise = Dir("vise-zip");
    Put($"{vise}/xinput1_4.dll", "vise");
    Put($"{vise}/vise_core.dll");
    Put($"{vise}/vise.ini", "[vise]\nenable_overlay = false\n");
    Put($"{vise}/Install-VISE.cmd");
    var runner = Dir("vise-runner");
    Put($"{runner}/xinput1_4.dll", "weather");
    ModInstallers.Vise(vise, runner);
    Check(File.ReadAllText($"{runner}/xinput1_4.dll.pre-vise.bak") == "weather" && !File.Exists($"{runner}/Install-VISE.cmd"),
        "VISE saves another loader first and copies only its runtime");
    ModInstallers.EnableViseOverlay(runner);
    ModInstallers.Vise(vise, runner);
    Check(File.ReadAllText($"{runner}/vise.ini").Contains("enable_overlay = true"), "a VISE update keeps vise.ini");

    var radio = Dir("radio-zip");
    Put($"{radio}/plugins/gta6-custom-radio.asi");
    Put($"{radio}/plugins/gta6-custom-radio/radio.ini", "default");
    Put($"{runner}/plugins/gta6-custom-radio/radio.ini", "mine");
    ModInstallers.Radio(radio, runner, "v2");
    Check(File.Exists($"{runner}/plugins/gta6-custom-radio.asi") && File.ReadAllText($"{runner}/plugins/gta6-custom-radio/radio.ini") == "mine",
        "the radio keeps the player's settings");
    Check(ModInstallers.RemoveRadio(runner) && Directory.Exists($"{runner}/plugins/gta6-custom-radio"), "the radio is removed, its folder stays");
    Check(await Refused(() => Task.Run(() => ModInstallers.Under(runner, "../x"))), "a path out of the folder is refused");

    // ---- Wine takes the loaders beside the exe ----
    var start = new System.Diagnostics.ProcessStartInfo("x");
    start.Environment["WINEDLLOVERRIDES"] = "d3dcompiler_47=n";
    Proton.UseLocalLoaders(start, runner);
    Check(start.Environment["WINEDLLOVERRIDES"] == "d3dcompiler_47=n;xinput1_4=n,b", "the loader beside the exe is native for Wine");

    // ---- Proton gets the runner as a Windows path, or its output never reaches the log ----
    var runStart = new System.Diagnostics.ProcessStartInfo("x");
    runStart.Environment.Remove("STEAM_COMPAT_INSTALL_PATH");
    Check(Proton.AsWindowsProgram(runStart, "/games/My Runner/larp.exe") == "Z:\\games\\My Runner\\larp.exe"
        && runStart.Environment["STEAM_COMPAT_INSTALL_PATH"] == "/games/My Runner",
        "a runner is started by its Windows path, with its folder shared");

    // ---- Folders on other drives are visible to Proton's container ----
    var share = new System.Diagnostics.ProcessStartInfo("x");
    share.Environment["PRESSURE_VESSEL_FILESYSTEMS_RW"] = "/mnt/mine";
    Proton.ShareFolders(share, ["/usr/bin", "--fps", "Z:" + home.Replace('/', '\\'), "/mnt/mine/game"]);
    Check(share.Environment["PRESSURE_VESSEL_FILESYSTEMS_RW"] == "/mnt/mine", "system and home folders are not added, a chosen list is kept");

    // ---- Leonida Exchange without PowerShell ----
    var lx = Dir("leonida-zip");
    var lxRuntime = new[] { "plugins/LeonidaExchange.asi", "vise_core.dll", "vise-luau.asi", "profiles/1.0.2.1.json",
        "profiles/natives.1.0.2.1.json", "vise.ini", "vise-bundle.json", "xinput1_4.dll" };
    foreach (var name in lxRuntime) Put($"{lx}/runtime/{name}", name == "vise-bundle.json" ? """{"version":"0.9.7"}""" : "lx " + name);
    File.WriteAllLines($"{lx}/runtime/SHA256SUMS.txt", lxRuntime.Select(n =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes($"{lx}/runtime/{n}"))).ToLowerInvariant() + "  " + n.Replace('/', '\\')));
    Put($"{lx}/Install.ps1");
    Put($"{lx}/scripts/lib/lx_market.luau");
    Put($"{lx}/scripts/leonida_exchange.luau");
    Put($"{lx}/scripts/leonida_exchange/icon.png");
    var lxRunner = Dir("leonida-runner");
    Put($"{lxRunner}/vodka.exe");
    Put($"{lxRunner}/vise.ini", "mine");
    ModInstallers.Leonida(lx, $"{lxRunner}/vodka.exe", lxRunner, false, _ => { });
    Check(File.Exists($"{lxRunner}/plugins/vise-luau.asi") && File.Exists($"{lxRunner}/LeonidaExchange/lib/lx_market.luau")
          && File.ReadAllText($"{lxRunner}/vise.ini") == "mine", "Leonida is installed and vise.ini kept");
    var lxOther = Dir("leonida-other");
    Put($"{lxOther}/vodka.exe");
    Put($"{lxOther}/XInput1_4.dll", "another mod");
    Check(await Refused(() => Task.Run(() => ModInstallers.Leonida(lx, $"{lxOther}/vodka.exe", lxOther, false, _ => { })))
          && Directory.GetFileSystemEntries(lxOther).Length == 2, "Leonida does not replace another mod's loader");
    if (args.Length > 1)   // a downloaded and unpacked Leonida release
    {
        var realRunner = Dir("leonida-real");
        Put($"{realRunner}/vodka.exe");
        ModInstallers.Leonida(args[1], $"{realRunner}/vodka.exe", realRunner, false, _ => { });
        Check(File.Exists($"{realRunner}/plugins/LeonidaExchange.asi") && File.Exists($"{realRunner}/LeonidaExchange/leonida_exchange.luau"),
            $"today's Leonida release installs ({Directory.GetFiles(realRunner, "*", SearchOption.AllDirectories).Length} files)");
    }
    File.WriteAllText($"{lx}/runtime/vise_core.dll", "tampered");
    Check(await Refused(() => Task.Run(() => ModInstallers.Leonida(lx, $"{lxRunner}/vodka.exe", lxRunner, true, _ => { }))),
        "a Leonida file with another hash is refused");

    // ---- Linux releases between two Windows ones have a fourth part ----
    Version V(string v) => LauncherUpdateService.Norm(Version.Parse(v));
    Check(V("3.5.4.1") > V("3.5.4") && V("3.5.4") == V("3.5.4.0") && V("3.5.5") > V("3.5.4.1"), "v3.5.4.1 updates v3.5.4, and v3.5.5 both");

    // ---- A Custom Runner that is Vodka keeps its Series S / X choice (issue 68) ----
    bool CustomVodka(string id, string url) => new RunnerProfile { Id = id, GitUrl = url }.IsCustomVodka;
    Check(CustomVodka("custom", "https://github.com/skuza-oss/vodka") && CustomVodka("custom2", "https://example.org/x/Vodka-RDNA.git/")
          && !CustomVodka("custom", "https://github.com/vodka/other") && !CustomVodka("custom", "") && !CustomVodka("vodka", "https://github.com/skuza-oss/vodka"),
        "a custom Vodka runner is recognised by its repository");

    // ---- The graphics card's name comes from the driver, not from the Windows registry ----
    Put($"{root}/gpus/0000:01:00.0/information", "Model: \t\t NVIDIA GeForce RTX 5070 Ti\nIRQ:   \t\t 76\n");
    Check(Proton.GpuNames($"{root}/gpus")[0] == "NVIDIA GeForce RTX 5070 Ti", "the NVIDIA card is found");
    Check(DlssNeuralRendering.BuildsFor(["NVIDIA GeForce RTX 5070 Ti"]).Single().Folder == "dlss"
          && DlssNeuralRendering.BuildsFor(["NVIDIA GeForce RTX 4060 Ti"]).Single().Folder == "dlss-nr-compat", "each card gets its Neural Rendering build");
    Check(!DlssNeuralRendering.Installed(root) && (DlssNeuralRendering.Applies("dlss/nvngx_dlssnr.dll") || DlssNeuralRendering.Applies("dlss-nr-compat/nvngx_dlssnr.dll")),
        "the Runtime dialog can ask for Neural Rendering on Linux");

    // ---- Shared saves: two runners, one folder ----
    byte[] Header(string title, double progress)
    {
        var data = new byte[296];
        BitConverter.GetBytes(6).CopyTo(data, 0);
        BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).CopyTo(data, 16);
        BitConverter.GetBytes((uint)(progress * 0xFFFC8600)).CopyTo(data, 24);
        Encoding.Unicode.GetBytes(title).CopyTo(data, 36);
        return data;
    }
    SharedSaves.Runner SaveOf(string id, string title, double progress)
    {
        var folder = $"{root}/share/{id}/data/7952987A/saves";
        var slot = Directory.CreateDirectory($"{folder}/user/profile/SARC0015~{id}/v1").FullName;
        File.WriteAllBytes($"{slot}/1", Header(title, progress));
        File.WriteAllText($"{slot}/0", id);
        return new SharedSaves.Runner(id, id, folder);
    }
    var one = SaveOf("vodka", "Prologue", 0.01);
    var two = SaveOf("larpcity", "Pipework", 0.03);
    var sharing = new SharedSaves($"{root}/share/launcher/shared-saves");
    Directory.CreateDirectory($"{root}/share/launcher");
    string Slot(SharedSaves.Runner r, string slot) => $"{r.Folder}/user/profile/{slot}";
    Check(sharing.Describe([one, two]).CanEnable, "two runners with saves can share");
    sharing.Enable([one, two], two);
    Check(File.Exists($"{Slot(one, "SARC0015~larpcity")}/v1/1") && File.Exists($"{Slot(two, "SARC0015~larpcity")}/v1/1")
          && !Directory.Exists(Slot(one, "SARC0015~vodka")), "both runners see the chosen save");
    using (sharing.BeginPlay("vodka", "Vodka", () => one.Folder))
    {
        Directory.CreateDirectory($"{Slot(one, "SARC0000~new")}/v1");
        File.WriteAllBytes($"{Slot(one, "SARC0000~new")}/v1/1", Header("Gone Fishing", 0.05));
    }
    Check(File.Exists($"{Slot(two, "SARC0000~new")}/v1/1") && sharing.Describe([one, two]).Slots.Any(s => s.Save.Title == "Gone Fishing" && s.WrittenBy?.Id == "vodka"),
        "a save made in one runner is there in the other");
    Check(!sharing.Describe([one, two]).NeedsRecovery, "shared saves are in order");
    sharing.Disable();
    Check(new DirectoryInfo(one.Folder).LinkTarget == null && Directory.Exists(Slot(one, "SARC0015~vodka")) && !Directory.Exists(Slot(one, "SARC0000~new"))
          && Directory.Exists(Slot(two, "SARC0015~larpcity")) && File.Exists($"{sharing.Folder}/user/profile/SARC0000~new/v1/1"),
        "turned off, each runner has its own saves back and the shared ones are kept");

    // ---- Performance report from a MangoHud log ----
    var log = Path.Combine(root, "larp.csv");
    File.WriteAllText(log, "os,cpu,gpu,ram,kernel,driver,cpuscheduler\nArch,x,y,1,6,1,none\n" +
        "fps,frametime,cpu_load,elapsed\n100,10,5,1\n50,20,5,2\n100,10,5,3\n4");
    var report = FrameReport.ReadFile(log);
    Check(report.Intervals == 3 && Math.Abs(report.AverageFps - 75) < 0.01 && report.MaxMs == 20, "a MangoHud log gives a report");

    // ---- The runtime list is written with Windows separators ----
    Check(RuntimeCheck.Manifest().Values.SelectMany(set => set.Files).All(f => !f.Path.Contains('\\')), "runtime paths use Linux separators");

    // ---- The controller is a pad, not any joystick device (issue 62) ----
    // The numbers are real devices: a keyboard's 2.4G receiver, a keyd virtual pointer, an absolute pointer,
    // and a pad at rest.
    Check(!GamepadService.WorksAsAPad(4, 82, -32767, -32767, 0, 0), "a keyboard dongle with parked axes is not a pad");
    Check(!GamepadService.WorksAsAPad(2, 8, -32767, -32767, 0, 0), "a virtual pointer with parked axes is not a pad");
    Check(!GamepadService.WorksAsAPad(2, 1, 16042, 11588, 0, 0), "an absolute pointer is not a pad");
    Check(!GamepadService.WorksAsAPad(2, 4, 0, 0, 0, 0), "a device without the pad's buttons is not a pad");
    Check(GamepadService.WorksAsAPad(6, 16, -120, 90, 0, 0), "a pad at rest passes");
    Check(GamepadService.WorksAsAPad(8, 16, -120, 90, -1, 1), "a pad with a d-pad at rest passes");
    Check(!GamepadService.WorksAsAPad(8, 16, 0, 0, -32767, 0), "a parked d-pad axis does not pass");

    // ---- Saves chosen in the list ----
    var saves = Directory.CreateDirectory(Path.Combine(root, "saves")).FullName;
    var save = Path.Combine(saves, "saves.test.zip");
    File.WriteAllText(save, "zip");
    var url = new Uri(save).AbsoluteUri;
    var chosen = LocalSaveArchive.Inspect(saves, url);
    File.WriteAllText(save, "changed");
    Check(chosen != null && await Refused(() => Task.Run(() => LocalSaveArchive.Delete(saves, url, chosen))), "a changed save is not deleted");
    LocalSaveArchive.Delete(saves, url, LocalSaveArchive.Inspect(saves, url));
    Check(!File.Exists(save), "the chosen save is deleted");
}
finally
{
    Environment.SetEnvironmentVariable("HOME", oldHome);
    Directory.Delete(root, recursive: true);
}
