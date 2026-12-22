// SPDX-License-Identifier: GPL-2.0-only
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AmericasLauncher.Services;

/// <summary>
/// Linux version of the Windows shortcuts: a .desktop file that starts the launcher with --play, with the game's own Xbox
/// logo as its icon.
/// </summary>
internal static class ShortcutService
{
    /// <summary>The logo files the game ships next to its exe, sharpest first.</summary>
    private static readonly string[] LogoFiles = ["xbs_logo_480.png", "xbs_logo_150.png", "xbs_logo_store.png", "xbs_logo_44.png"];

    /// <summary>The user's applications menu: $XDG_DATA_HOME/applications.</summary>
    public static string MenuFolder => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } data && Path.IsPathRooted(data) ? data
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "applications");

    /// <summary>One argument of an Exec line: quoted, with the characters the Desktop Entry spec reserves escaped.</summary>
    private static string ExecArgument(string value)
    {
        var quoted = "\"" + System.Text.RegularExpressions.Regex.Replace(value, @"[\\""`$]", @"\$0") + "\"";
        return Text(quoted).Replace("%", "%%");
    }

    /// <summary>A string value: backslashes and line ends are escapes there.</summary>
    private static string Text(string value) => value.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "");

    internal static string Entry(string name, string target, string arguments, string workingDir, string? iconPath, string description) =>
        string.Join('\n',
            "[Desktop Entry]",
            "Type=Application",
            "Version=1.0",
            "Name=" + Text(name),
            "Comment=" + Text(description),
            "Exec=" + string.Join(' ', new[] { target }.Concat(Proton.SplitArgs(arguments)).Select(ExecArgument)),
            "Path=" + Text(workingDir),
            "Icon=" + Text(string.IsNullOrEmpty(iconPath) ? "americas-launcher" : iconPath),
            "Terminal=false",
            "Categories=Game;",
            "");

    /// <summary>Writes (or replaces) a shortcut at <paramref name="linkPath"/>.</summary>
    public static void CreateLink(string linkPath, string target, string arguments, string workingDir, string? iconPath,
        string description, bool minimized)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        if (minimized) arguments += " --minimized";
        File.WriteAllText(linkPath, Entry(Path.GetFileNameWithoutExtension(linkPath), target, arguments, workingDir, iconPath, description));
        // File managers only start a .desktop file that is executable; GNOME's desktop also wants it marked trusted.
        File.SetUnixFileMode(linkPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        if (Tools.Find("gio") is not { } gio || Path.GetDirectoryName(linkPath) == MenuFolder) return;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(gio, ["set", linkPath, "metadata::trusted", "true"])
                { RedirectStandardError = true, RedirectStandardOutput = true });
            p?.WaitForExit(2000);
        }
        catch (System.ComponentModel.Win32Exception) { /* the shortcut works from the menu all the same */ }
    }

    /// <summary>The first of the game's logo files found in <paramref name="folders"/>, or null.</summary>
    public static string? FindGameLogo(IEnumerable<string?> folders) => FindGameImage(folders, LogoFiles);

    /// <summary>The game's 1920x1080 splash (the art with the logo in the middle), or null.</summary>
    public static string? FindGameSplash(IEnumerable<string?> folders) => FindGameImage(folders, ["xbs_splash.png"]);

    private static string? FindGameImage(IEnumerable<string?> folders, string[] names) => folders
        .Where(folder => !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder))
        .SelectMany(folder => names.Select(name => ModInstallers.Under(folder!, name)))
        .FirstOrDefault(File.Exists);

    /// <summary>A PNG scaled to cover the whole size and cut from the middle, as Steam's library images want.</summary>
    public static void WriteCover(string pngPath, string outPath, int width, int height) => Render(pngPath, outPath, width, height, cover: true);

    /// <summary>The shortcut's icon: a square 256 px PNG with the logo centred on it.</summary>
    public static void WriteIcon(string pngPath, string iconPath) => Render(pngPath, iconPath, 256, 256, cover: false);

    private static void Render(string pngPath, string outPath, int width, int height, bool cover)
    {
        using var source = new Bitmap(pngPath);
        double w = source.PixelSize.Width, h = source.PixelSize.Height;
        var scale = cover ? Math.Max(width / w, height / h) : Math.Min(width / w, height / h);
        var rect = new Rect((width - w * scale) / 2, (height - h * scale) / 2, w * scale, h * scale);

        using var target = new RenderTargetBitmap(new PixelSize(width, height));
        using (var dc = target.CreateDrawingContext())
        using (dc.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
            dc.DrawImage(source, new Rect(source.Size), rect);

        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        var temp = outPath + ".tmp";
        using (var file = File.Create(temp)) target.Save(file);
        File.Move(temp, outPath, overwrite: true);
    }
}
