// SPDX-License-Identifier: GPL-2.0-only
using System.Text;

namespace AmericasLauncher.Services;

/// <summary>The version text of a Windows program. .NET's FileVersionInfo only reads .NET files on Linux.</summary>
internal static class PeVersion
{
    private static readonly byte[] Key = Encoding.Unicode.GetBytes("ProductVersion\0");

    /// <summary>ProductVersion from the file's version resource, or null when it has none.</summary>
    public static string? ProductVersion(string file)
    {
        var data = File.ReadAllBytes(file).AsSpan();
        // The resource sits near the end; the value follows its key, padded to four bytes.
        var at = data.LastIndexOf(Key);
        if (at < 0) return null;
        var text = MemoryMarshalText(data[(at + Key.Length)..Math.Min(data.Length, at + Key.Length + 256)]).TrimStart('\0');
        var end = text.IndexOf('\0');
        return end > 0 ? text[..end].Trim() : null;
    }

    private static string MemoryMarshalText(ReadOnlySpan<byte> bytes) => Encoding.Unicode.GetString(bytes[..(bytes.Length & ~1)]);
}
