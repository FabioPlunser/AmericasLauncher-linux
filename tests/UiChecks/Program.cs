// SPDX-License-Identifier: GPL-2.0-only
// Opens the launcher without a display, in an empty home folder, clicks through its tabs and opens its dialogs.
// Run: dotnet run --project tests/UiChecks -c Release [-- <folder for a picture of each dialog>]
using System.Reflection;
using AmericasLauncher.Models;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
var pictures = args.FirstOrDefault();
if (pictures != null) Directory.CreateDirectory(pictures);
var home = Directory.CreateTempSubdirectory("al-ui-").FullName;
Environment.SetEnvironmentVariable("HOME", home);
foreach (var (name, folder) in new[] { ("XDG_DATA_HOME", ".local/share"), ("XDG_CONFIG_HOME", ".config"), ("XDG_CACHE_HOME", ".cache") })
    Environment.SetEnvironmentVariable(name, Path.Combine(home, folder));
var data = Directory.CreateDirectory(Path.Combine(home, ".local/share/AmericasLauncher")).FullName;
File.WriteAllText(Path.Combine(data, "config.json"), """{"WelcomeSetupDone": true}""");

var failed = 0;
void Check(bool ok, string what)
{
    Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
    if (!ok) failed++;
}

var life = new ClassicDesktopStyleApplicationLifetime { Args = [], ShutdownMode = ShutdownMode.OnExplicitShutdown };
AppBuilder.Configure<AmericasLauncher.App>().UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .With(new FontManagerOptions { DefaultFamilyName = "avares://AmericasLauncher/assets/fonts#Selawik" })
    .SetupWithLifetime(life);
var window = life.MainWindow!;
window.Width = 1440;
window.Height = 900;
window.Show();

void Wait(int ms)
{
    for (var end = DateTime.Now.AddMilliseconds(ms); DateTime.Now < end; Thread.Sleep(10))
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }
}

// A dialog waits until it is closed: this closes each one shortly after it opened.
string current = "start";
var opened = 0;
var closer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
closer.Tick += (_, _) =>
{
    foreach (var dialog in life.Windows.Where(d => d != window && d.IsVisible).Reverse().ToList())
    {
        opened++;
        if (pictures != null) dialog.CaptureRenderedFrame()?.Save(Path.Combine(pictures, $"{current}-{opened}.png"));
        dialog.Close();
    }
};
closer.Start();
Wait(2500);

// ---- Tabs: a click shows the tab's own page and no other ----
void Click(string name)
{
    var button = window.FindControl<Control>(name)!;
    var at = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
    window.MouseDown(at, MouseButton.Left);
    window.MouseUp(at, MouseButton.Left);
    Wait(300);
}
void Tabs(string page, params (string Tab, string Panel)[] tabs)
{
    Click(page);
    foreach (var (tab, _) in tabs.Skip(1).Append(tabs[0]).Concat(tabs.Reverse()))
    {
        Click(tab);
        var shown = tabs.Where(t => window.FindControl<Control>(t.Panel)!.IsVisible).Select(t => t.Tab).ToList();
        Check(shown.SequenceEqual([tab]), $"{tab} shows its page only" + (shown.SequenceEqual([tab]) ? "" : $" (shown: {string.Join(", ", shown)})"));
    }
}
Tabs("SaveNavButton", ("SaveBackupsTab", "SaveBackupView"), ("SaveLibraryTab", "SaveLibraryPanel"), ("SaveFoldersTab", "SaveFoldersPanel"));
Tabs("ModsNavButton", ("ModsInstallerTab", "ModsInstallerPanel"), ("ModsFoldersTab", "ModsFoldersPanel"));
Click("ModsInstallerTab");
Click("ModPickMenyoo");
Check(window.FindControl<RadioButton>("ModPickMenyoo")!.IsChecked == true, "a click picks a mod");
foreach (var (page, view) in new[] { ("HomeNavButton", "HomeView"), ("LaunchNavButton", "RunnerView"), ("RuntimeNavButton", "RuntimeView"), ("SettingsNavButton", "SettingsView") })
{
    Click(page);
    Check(window.FindControl<Control>(view)!.IsVisible, $"{page} opens its page");
}

// ---- The buttons at the foot of the menu sit next to each other, also with the menu collapsed ----
void Footer(string menu)
{
    Wait(700);
    var toolbar = window.FindControl<Control>("SidebarToolbar")!;
    var spots = new[] { "GithubPageButton", "DiscussionsButton", "DiscordButton", "QuitButton" }
        .Select(n => window.FindControl<Control>(n)!).Select(b => (b.Name, b.Bounds)).ToList();
    var bad = spots.SelectMany((a, i) => spots.Skip(i + 1).Where(b => a.Bounds.Intersects(b.Bounds)).Select(b => $"{a.Name} on {b.Name}"))
        .Concat(spots.Where(b => b.Bounds.X < 0 || b.Bounds.Right > toolbar.Bounds.Width || b.Bounds.Bottom > toolbar.Bounds.Height).Select(b => $"{b.Name} outside")).ToList();
    Check(bad.Count == 0, $"footer buttons do not overlap, menu {menu}" + (bad.Count == 0 ? "" : $" ({string.Join(", ", bad)})"));
    if (pictures != null) window.CaptureRenderedFrame()?.Save(Path.Combine(pictures, $"menu-{menu}.png"));
}
Footer("open");
Click("SidebarToggleButton");
Footer("collapsed");
Click("SidebarToggleButton");
Footer("open again");

// ---- Dialogs and panels: they open without an error ----
var type = window.GetType();
void Open(string method, object? argument = null, string? name = null)
{
    current = method + (name == null ? "" : "-" + name);
    try
    {
        var call = type.GetMethods(Any).FirstOrDefault(m => m.Name == method) ?? throw new MissingMethodException(method);
        call.Invoke(window, call.GetParameters().Select((p, i) => i == 0 ? argument : p.HasDefaultValue ? p.DefaultValue
            : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray());
        Wait(60);
        Check(true, current + " opens");
    }
    catch (Exception ex) { Check(false, $"{current}: {ex.InnerException ?? ex}"); }
}
var profiles = ((System.Collections.IEnumerable)type.GetField("_profiles", Any)!.GetValue(window)!).Cast<RunnerProfile>().ToList();
profiles.First(p => p.IsCustom).GitUrl = "https://github.com/skuza-oss/vodka";
foreach (var profile in profiles)
{
    if (profile.Id is "vodka" or "vodka-rdna" or "victory-bogdy")
    {
        Directory.CreateDirectory(Path.Combine(data, "sources", profile.Id));   // the Runtime dialog needs a runner that is there
        Open("ShowVodkaRuntimeDialog", profile, profile.Id);
    }
    if (profile.Id is "vodka" or "vodka-rdna") Open("ShowVodkaPreSettings", profile, profile.Id);
    foreach (var method in new[] { "ApplyActionButtons", "ShowLaunchOptions", "ShowRunnerSettingsPopup" }) Open(method, profile, profile.Id);
    if (!profile.IsCustom) Open("ShowQuickSetupDialog", profile, profile.Id);
}
foreach (var method in new[] { "ShowLmbRuntimeDialog", "ShowMiniXsRuntimeDialog", "ShowMiniXsQuickSetup", "ShowGameSettings", "ShowFindInstalls",
             "ShowVimpMod", "ShowLmbPanel", "OpenLarpPage", "DetectBogdyCards" }) Open(method);
foreach (var runner in Enum.GetValues(type.GetNestedType("CnfRunner", Any)!)) Open("ShowCnfRunner", runner, runner.ToString());
Check(opened >= 20, $"{opened} dialogs opened");

Console.WriteLine(failed == 0 ? "All checks passed." : $"{failed} failed.");
Directory.Delete(home, recursive: true);
Environment.Exit(failed == 0 ? 0 : 1);
