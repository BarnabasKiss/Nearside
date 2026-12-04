using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// Nearside's icon in the notification area: a click opens the panel, a right-click offers
/// Settings and Quit.
/// It follows the panel's theme (white mark on a dark panel, black on a light one) and is
/// outlined while the phone isn't connected, as on the Mac's menu bar.
/// On Linux: Avalonia's TrayIcon, a StatusNotifierItem on KDE (its menu over D-Bus).
internal sealed class TrayIcon : IDisposable
{
    private readonly Action onSelect, onSettings, onQuit;
    /// The launcher's shortcut was pressed.
    // TODO(phase: launcher): Ctrl+Alt+N through KDE's global shortcuts (org.kde.kglobalaccel).
    public Action? OnHotKey { get; set; }
    /// A `nearside:` link handed over by a second start.
    public Action<string>? OnLink { get; set; }
    /// "Check for updates" in the menu (release builds only).
    public Action? OnCheckForUpdates
    {
        get => onCheckForUpdates;
        set
        {
            onCheckForUpdates = value;
            BuildMenu();
        }
    }
    private Action? onCheckForUpdates;
    private readonly Avalonia.Controls.TrayIcon icon;
    private bool connected;
    private string tip = "Nearside";

    public TrayIcon(Action onSelect, Action onSettings, Action onQuit)
    {
        this.onSelect = onSelect;
        this.onSettings = onSettings;
        this.onQuit = onQuit;
        icon = new Avalonia.Controls.TrayIcon { ToolTipText = tip };
        icon.Clicked += (_, _) => Guard(onSelect);
        BuildMenu();
        Avalonia.Controls.TrayIcon.SetIcons(Application.Current!, [icon]);
        Show();
        // A theme switch: the mark's colour follows.
        Application.Current!.ActualThemeVariantChanged += (_, _) => Show();
        // A second start's `nearside:` link (WM_COPYDATA to the tray's window on Windows).
        SingleInstance.OnLinkReceived(link => Dispatcher.UIThread.Post(() => OnLink?.Invoke(link)));
        // TODO(phase: lock gate): the session locking or sleeping locks phone apps again
        // (AuthGate.Lock), from logind's Lock and PrepareForSleep signals.
    }

    /// The icon's place on screen, to open the panel next to it. A StatusNotifierItem doesn't say
    /// where it is: the panel goes to the corner the system's panel is in (PanelWindow.ShowNearTray).
    public PixelRect? Bounds => null;

    public void Update(Snapshot s)
    {
        var text = s.State switch
        {
            "connected" => $"Nearside: {s.PhoneName}{(s.OverUSB ? " (USB)" : "")}",
            "searching" when s.InUseOn != null => $"Nearside: {s.PhoneName} is in use on {s.InUseOn}",
            "searching" => $"Nearside: looking for {s.PhoneName}",
            _ => "Nearside: not set up",
        };
        if (s.Connected == connected && text == tip) return;
        connected = s.Connected;
        tip = text;
        Show();
    }

    /// Updates the icon and its tooltip (after a change, or a theme switch).
    private void Show()
    {
        icon.Icon = LoadIcon();
        icon.ToolTipText = tip;
        icon.IsVisible = true;
    }

    private WindowIcon LoadIcon()
    {
        var name = $"tray-{(TaskbarIsLight() ? "light" : "dark")}{(connected ? "" : "-off")}.png";
        return new WindowIcon(new Bitmap(Path.Combine(AppContext.BaseDirectory, "Assets", name)));
    }

    /// KDE's panel follows the colour scheme: light with a light theme.
    private static bool TaskbarIsLight() => Application.Current?.ActualThemeVariant != ThemeVariant.Dark;

    private void BuildMenu()
    {
        NativeMenuItem Item(string header, Action action)
        {
            var item = new NativeMenuItem(header);
            item.Click += (_, _) => Guard(action);
            return item;
        }
        var menu = new NativeMenu();
        menu.Items.Add(Item("Open Nearside", onSelect));
        menu.Items.Add(Item("Settings", onSettings));
        if (OnCheckForUpdates is { } check) menu.Items.Add(Item("Check for updates", check));
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(Item("Quit Nearside", onQuit));
        icon.Menu = menu;
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Log.Error($"tray: {e}"); // never let an exception into the tray's D-Bus handling
        }
    }

    public void Dispose()
    {
        icon.IsVisible = false;
        icon.Dispose();
    }
}
