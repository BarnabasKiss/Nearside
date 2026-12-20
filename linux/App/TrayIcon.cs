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
    /// The launcher's shortcut was pressed: Ctrl+Alt+N through KDE's global shortcuts
    /// (GlobalShortcut), or `Nearside --launcher` from another start (SingleInstance).
    public Action? OnHotKey { get; set; }
    /// A `nearside:` link handed over by a second start.
    public Action<string>? OnLink { get; set; }
    /// Files from Explorer's Send to, handed over by a second start (paths that exist).
    /// Linux: from the file manager's "Send to your phone" (SendToPhone), through SingleInstance.
    public Action<string[]>? OnSendFiles { get; set; }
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
        // Files from Send to (WM_COPYDATA on Windows, one path per line).
        SingleInstance.OnFilesReceived(paths => Dispatcher.UIThread.Post(() => Guard(() => OnSendFiles?.Invoke(SendToPhone.Files(paths)))));
        instance = this;
        // The launcher's shortcut (Ctrl+Alt+N unless changed in Settings) opens it from anywhere.
        RegisterLauncherShortcut();
        SingleInstance.OnLauncherRequested(() => Dispatcher.UIThread.Post(() => Guard(() => OnHotKey?.Invoke())));
        // Locking or sleeping this PC locks phone apps again (a password to show them).
        WatchLocks();
    }

    private static TrayIcon? instance;

    /// Registers the launcher's shortcut; false if another app has it. Again after a change.
    /// Linux: through KDE's kglobalaccel (GlobalShortcut; RegisterHotKey on Windows), which answers
    /// later: whether another app has it is logged then, so this says only whether it was asked.
    public static bool RegisterLauncherShortcut()
    {
        if (instance is not { } self) return false;
        _ = GlobalShortcut.RegisterAsync(() => Dispatcher.UIThread.Post(() => Guard(() => self.OnHotKey?.Invoke())));
        return true;
    }

    private readonly List<IDisposable> lockWatches = [];

    /// Linux: logind on the system bus (WTSRegisterSessionNotification and power broadcasts on
    /// Windows): this session's Lock signal and its LockedHint turning true (Plasma's screen
    /// locker sets that), and the Manager's PrepareForSleep(true). The display turning off alone
    /// doesn't lock here (Windows' ConsoleDisplayState has no logind twin).
    private async void WatchLocks()
    {
        const string Login = "org.freedesktop.login1";
        try
        {
            var bus = Tmds.DBus.Protocol.DBusConnection.System;
            // "auto": this process's session, or the user's graphical one when Nearside runs
            // outside it (Plasma starts autostart apps as systemd user services).
            var session = await bus.CallMethodAsync(SessionMessage(bus), (Tmds.DBus.Protocol.Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString());
            void Locked(string why) => Dispatcher.UIThread.Post(() =>
            {
                Log.Info($"session {why}: phone apps locked");
                AuthGate.Lock();
            });
            lockWatches.Add(await bus.WatchSignalAsync(Login, session, $"{Login}.Session", "Lock",
                (Tmds.DBus.Protocol.Message _, object? _) => true,
                (Tmds.DBus.Protocol.Notification<bool> n) => { if (n.HasValue) Locked("locked"); },
                Tmds.DBus.Protocol.ObserverFlags.None, emitOnCapturedContext: false));
            lockWatches.Add(await bus.WatchSignalAsync(Login, session, "org.freedesktop.DBus.Properties", "PropertiesChanged",
                (Tmds.DBus.Protocol.Message m, object? _) =>
                {
                    var r = m.GetBodyReader();
                    r.ReadString();
                    return r.ReadDictionaryOfStringToVariantValue().TryGetValue("LockedHint", out var hint) && hint.GetBool();
                },
                (Tmds.DBus.Protocol.Notification<bool> n) => { if (n.HasValue && n.Value) Locked("locked"); },
                Tmds.DBus.Protocol.ObserverFlags.None, emitOnCapturedContext: false));
            lockWatches.Add(await bus.WatchSignalAsync(Login, "/org/freedesktop/login1", $"{Login}.Manager", "PrepareForSleep",
                (Tmds.DBus.Protocol.Message m, object? _) => m.GetBodyReader().ReadBool(),
                (Tmds.DBus.Protocol.Notification<bool> n) => { if (n.HasValue && n.Value) Locked("going to sleep"); },
                Tmds.DBus.Protocol.ObserverFlags.None, emitOnCapturedContext: false));
        }
        catch (Exception e)
        {
            AuthGate.NoLockSignal = true; // can't tell a lock: ask every time
            Log.Error($"no session lock signals from logind ({e.GetType().Name}): the password is asked every time");
        }
    }

    /// logind's Manager.GetSession("auto"): the message (a writer can't live across an await).
    private static Tmds.DBus.Protocol.MessageBuffer SessionMessage(Tmds.DBus.Protocol.DBusConnection bus)
    {
        using var writer = bus.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.freedesktop.login1", path: "/org/freedesktop/login1",
            @interface: "org.freedesktop.login1.Manager", member: "GetSession", signature: "s");
        writer.WriteString("auto");
        return writer.CreateMessage();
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
        if (instance == this) instance = null;
        foreach (var watch in lockWatches) watch.Dispose();
        icon.IsVisible = false;
        icon.Dispose();
    }
}
