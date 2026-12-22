using System;
using System.IO;

namespace AmericasLauncher.Services;

/// <summary>Moves the contents of the old Vodka folder (%LOCALAPPDATA%\larp) into the new one (%LOCALAPPDATA%\vodka).</summary>
public static class VodkaFolderMigration
{
    /// <summary>
    /// Moves every entry of <paramref name="from"/> into <paramref name="to"/>. An entry that already exists in the target
    /// is left where it is. The old folder is removed when it ends up empty. Returns how many entries were moved.
    /// </summary>
    public static int MoveAll(string from, string to, Action<string> log, IReadOnlyCollection<string>? onlyNames = null)
    {
        if (!Directory.Exists(from)) return 0;
        Directory.CreateDirectory(to);
        var moved = 0;
        foreach (var entry in Directory.GetFileSystemEntries(from))
        {
            var name = Path.GetFileName(entry);
            if (onlyNames != null && !onlyNames.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(to, name);
            if (File.Exists(target) || Directory.Exists(target))
            {
                log($"Left {entry} in place: {target} already exists.");
                continue;
            }
            try
            {
                if (Directory.Exists(entry)) Directory.Move(entry, target);
                else File.Move(entry, target);
                moved++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Could not move {entry}: {ex.Message}");
            }
        }
        try
        {
            if (Directory.GetFileSystemEntries(from).Length == 0) Directory.Delete(from);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not remove the empty folder {from}: {ex.Message}");
        }
        return moved;
    }

    /// <summary>
    /// Moves the named folders, also to another disk. An empty target folder is replaced; one with files wins and the old
    /// folder stays where it is. Returns false when a move failed (the old folder is then still complete).
    /// </summary>
    public static bool MoveFolders(string from, string to, IEnumerable<string> names, Action<string> log)
    {
        var ok = true;
        foreach (var name in names)
        {
            var source = Path.Combine(from, name);
            var target = Path.Combine(to, name);
            if (!Directory.Exists(source)) continue;
            var part = target + ".moving";
            try
            {
                if (Directory.Exists(target))
                {
                    if (Directory.EnumerateFileSystemEntries(target).Any())
                    {
                        log($"Left {source} in place: {target} already has files.");
                        continue;
                    }
                    Directory.Delete(target);
                }
                Directory.CreateDirectory(to);
                try { Directory.Move(source, target); }
                catch (IOException)   // another disk: copy completely first, then delete
                {
                    if (Directory.Exists(part)) Directory.Delete(part, true);
                    CopyFolder(source, part);
                    Directory.Move(part, target);
                    Directory.Delete(source, true);
                }
                log($"Moved {source} to {target}.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Could not move {source}: {ex.Message}");
                // The copy is complete when only deleting the old folder failed.
                ok &= Directory.Exists(target);
            }
        }
        return ok;
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var entry in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var target = Path.Combine(to, entry.Name);
            if (entry.LinkTarget is { } link)
            {
                // A relative link is resolved first: it would point elsewhere from the new folder.
                var full = Path.GetFullPath(link, from);
                if (entry is DirectoryInfo) Directory.CreateSymbolicLink(target, full);
                else File.CreateSymbolicLink(target, full);
            }
            else if (entry is DirectoryInfo) CopyFolder(entry.FullName, target);
            else File.Copy(entry.FullName, target);
        }
    }
}
