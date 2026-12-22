// SPDX-License-Identifier: GPL-2.0-only
using AmericasLauncher.Services;

namespace AmericasLauncher;

// Linux-only MainWindow parts: the window chrome WPF's WindowChrome gives, and WPF event semantics.
public partial class MainWindow
{
    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1) BeginMoveDrag(e);
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void ResizeGrip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Normal && sender is Control { Tag: string edge } && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(Enum.Parse<WindowEdge>(edge), e);
    }

    /// <summary>
    /// True when a tab was chosen, not left. Avalonia reports the new tab before it clears the old one, so both would count
    /// as chosen and both pages would show. The others of its group are cleared here first, as WPF does.
    /// </summary>
    private bool Picked(object? sender)
    {
        if (sender is not RadioButton { IsChecked: true } tab) return false;
        foreach (var other in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(this).OfType<RadioButton>())
            if (other != tab && other.GroupName == tab.GroupName && other.IsChecked == true) other.IsChecked = false;
        return true;
    }

    // WPF's Checked: Avalonia also raises this on uncheck, and before the group unchecks the previous page.
    private void Nav_IsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { IsChecked: true } b)
            Dispatcher.UIThread.Post(() => { if (b.IsChecked == true) Nav_Checked(b, e); }, DispatcherPriority.Send);
    }

    // No WindowChrome overhang to pad when maximized.
    protected override void OnStateChanged()
    {
        RootGrid.Margin = default;
        ResizeGrips.IsVisible = WindowState == WindowState.Normal;
    }
}
