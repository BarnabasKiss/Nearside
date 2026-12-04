using Avalonia.Controls;
using Avalonia.Layout;

namespace Nearside;

/// The phone's apps, to open one in a window on this PC: type to find one, Enter opens the first.
/// Recents (the whole phone screen first, then the apps used last) above all apps, as on the Mac.
/// Closes when it loses focus, as Start does.
/// TODO(phase: launcher): port windows/App/LauncherWindow.cs ("listApps", "apps"/"appIcons" events).
/// Stub until then: a window that says so.
public sealed class LauncherWindow : Window
{
    public sealed record AppEntry(string Id, string? Package, string? Activity, string Label, long LastUsed);

    public LauncherWindow()
    {
        Title = "Nearside";
        Content = new TextBlock { Text = "The launcher arrives in a later phase.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        Deactivated += (_, _) => Close();
    }

    public void ShowCentered()
    {
        Width = 640;
        Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }
}
