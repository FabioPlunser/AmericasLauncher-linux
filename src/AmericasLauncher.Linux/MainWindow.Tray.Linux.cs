// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;
using Avalonia.Platform;
using Tmds.DBus.Protocol;

namespace AmericasLauncher;

// --minimized and --tray on Linux: the icon is a StatusNotifierItem. A desktop without a tray (GNOME without its
// extension) would leave no way back to a hidden window, so there the window starts minimized instead.
public partial class MainWindow
{
    private bool _argMinimized;
    private bool _argTray;
    private TrayIcon? _trayIcon;

    /// <summary>Called at the end of the constructor, after Start maximized has set the state.</summary>
    private void ApplyStartWindowState()
    {
        if (!_argTray && !_argMinimized) return;
        WindowState = WindowState.Minimized;
        ShowActivated = false;
        if (!_argTray) return;
        // Shown once (minimized, without the focus) so --play and its dialogs work, then hidden.
        Loaded += async (_, _) =>
        {
            if (!await HasTrayAsync()) return;
            AddTrayIcon();
            Hide();
        };
        Closed += (_, _) => RemoveTrayIcon();
    }

    private static async Task<bool> HasTrayAsync()
    {
        if (DBusAddress.Session is not { } address) return false;
        try
        {
            using var bus = new DBusConnection(address);
            await bus.ConnectAsync();
            MessageBuffer Ask()
            {
                using var w = bus.GetMessageWriter();
                w.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameHasOwner", "s", MessageFlags.None);
                w.WriteString("org.kde.StatusNotifierWatcher");
                return w.CreateMessage();
            }
            return await bus.CallMethodAsync(Ask(), static (m, _) => m.GetBodyReader().ReadBool(), null);
        }
        catch (Exception) { return false; }
    }

    private void AddTrayIcon()
    {
        var show = new NativeMenuItem(Localizer.T("Show Americas Launcher"));
        show.Click += (_, _) => ShowFromTray();
        var exit = new NativeMenuItem(Localizer.T("Exit"));
        exit.Click += (_, _) => Close();
        _trayIcon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://AmericasLauncher/assets/americas-logo.ico"))),
            ToolTipText = "Americas Launcher",
            Menu = new NativeMenu { show, new NativeMenuItemSeparator(), exit }
        };
        _trayIcon.Clicked += (_, _) => ShowFromTray();
        _trayIcon.IsVisible = true;
    }

    private void RemoveTrayIcon()
    {
        _trayIcon?.Dispose();
        _trayIcon = null;
    }

    /// <summary>Shows the window from the tray and removes the icon: the tray is only how this start began.</summary>
    private void ShowFromTray()
    {
        RemoveTrayIcon();
        Show();
        WindowState = _config.StartMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
    }
}
