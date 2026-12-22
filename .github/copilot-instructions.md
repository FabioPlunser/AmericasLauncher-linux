# Working on this repository

This is the Linux version (Avalonia, .NET 10) of the Windows launcher isaac-btw/AmericasLauncher (WPF).

- `src/AmericasLauncher`: the Windows code. The Linux project compiles its `.cs` files too, with `AVALONIA` defined. Linux behaviour is in `#if AVALONIA` or `OperatingSystem.IsLinux()`.
- `src/AmericasLauncher.Linux`: the Linux project. Its `.axaml` pages are the Linux versions of the `.xaml` pages.
- `.windows-sync`: the Windows commit merged last. Do not change it by hand.

## Solving a sync's conflicts

`tools/sync-from-windows.py` leaves both sides in the file:

```
<<<<<<< linux
the code here
||||||| windows before
the Windows code it was made from
=======
the new Windows code
>>>>>>> windows now
```

1. See what Windows changed between "windows before" and "windows now", and make that change to the Linux code.
2. Keep every Linux part: `#if AVALONIA`, `OperatingSystem.IsLinux()`, `Proton`, `Tools`, `Localizer.Screen`, and the bug fixes made here.
3. In `.axaml`, use Avalonia's names: `IsVisible`, `Theme` in place of `Style`, `ToolTip.Tip`, `IsCheckedChanged`.
4. Something that cannot work on Linux (HDR, the NVIDIA driver profile, PowerShell installers) stays behind a check for Windows.
5. Search for leftover markers: `grep -rnE '^(<<<<<<<|\|\|\|\|\|\|\||>>>>>>>)' src release-notes`

Then all of these have to pass:

```
dotnet build src/AmericasLauncher.Linux -c Release
dotnet run --project tests/LinuxChecks -c Release
dotnet run --project tests/UiChecks -c Release
```

Say in the pull request what you could not test. No game can be started in CI.
