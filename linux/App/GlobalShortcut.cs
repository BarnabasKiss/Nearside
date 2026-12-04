using Tmds.DBus.Protocol;

namespace Nearside;

/// Linux only (Windows: RegisterHotKey in TrayIcon). Ctrl+Alt+N, "Open the launcher", as a KDE
/// global shortcut: registered with kglobalaccel over D-Bus (component "nearside", action
/// "launcher"), so it shows in System Settings → Keyboard → Shortcuts, where it can be changed;
/// kglobalaccel then signals globalShortcutPressed. Elsewhere (no kglobalaccel), `Nearside
/// --launcher` does the same (SingleInstance hands it to the running Nearside): bind it to a key
/// in the desktop's own shortcut settings.
internal static class GlobalShortcut
{
    private const string Service = "org.kde.kglobalaccel", Path = "/kglobalaccel", Interface = "org.kde.KGlobalAccel";
    private const string Component = "nearside", Action = "launcher";
    /// componentUnique, actionUnique, componentFriendly, actionFriendly.
    private static readonly string[] ActionId = [Component, Action, "Nearside", "Open the launcher"];
    /// Qt's Ctrl+Alt+N: Qt::CTRL | Qt::ALT | Qt::Key_N.
    private const int CtrlAltN = 0x04000000 | 0x08000000 | 0x4E;
    /// kglobalaccel's SetShortcutFlag: SetPresent (the app is running), IsDefault.
    private const uint SetPresent = 2, IsDefault = 8;
    private static IDisposable? watch;

    /// Calls `pressed` (on D-Bus's thread) each time the shortcut is pressed.
    public static async Task RegisterAsync(Action pressed)
    {
        var step = "connect";
        try
        {
            var connection = new DBusConnection(DBusAddress.Session!);
            await connection.ConnectAsync();
            step = "doRegister";
            await connection.CallMethodAsync(Call(connection, "doRegister", "as", (ref MessageWriter w) => w.WriteArray(ActionId)));
            step = "setShortcut";
            // The default first, then present: kglobalaccel answers with what's in force (the
            // person's own choice, if they changed it in System Settings).
            await connection.CallMethodAsync(Call(connection, "setShortcut", "asaiu", (ref MessageWriter w) => { w.WriteArray(ActionId); w.WriteArray(new[] { CtrlAltN }); w.WriteUInt32(IsDefault); }),
                (Message m, object? _) => m.GetBodyReader().ReadArrayOfInt32());
            var keys = await connection.CallMethodAsync(Call(connection, "setShortcut", "asaiu", (ref MessageWriter w) => { w.WriteArray(ActionId); w.WriteArray(new[] { CtrlAltN }); w.WriteUInt32(SetPresent); }),
                (Message m, object? _) => m.GetBodyReader().ReadArrayOfInt32());
            step = "getComponent";
            var component = await connection.CallMethodAsync(Call(connection, "getComponent", "s", (ref MessageWriter w) => w.WriteString(Component)),
                (Message m, object? _) => m.GetBodyReader().ReadObjectPathAsString());
            step = "watch";
            watch = await connection.WatchSignalAsync(Service, component, "org.kde.kglobalaccel.Component", "globalShortcutPressed",
                (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadString(), r.ReadString()); },
                (Notification<(string Component, string Action)> n) =>
                {
                    if (!n.HasValue || n.Value is not (Component, Action)) return;
                    Log.Info("launcher shortcut: pressed");
                    pressed();
                },
                ObserverFlags.None, emitOnCapturedContext: false);
            Log.Info(keys.Any(k => k != 0)
                ? $"launcher shortcut: registered with KDE ({(keys[0] == CtrlAltN ? "Ctrl+Alt+N" : "changed in System Settings")})"
                : "launcher shortcut: Ctrl+Alt+N is taken by another app (set one in System Settings → Shortcuts → Nearside)");
        }
        catch (Exception e)
        {
            // Not KDE (or no session bus): `Nearside --launcher` is there to bind instead.
            Log.Info($"launcher shortcut: no KDE global shortcuts ({step}: {e.GetType().Name}: {e.Message}); bind `Nearside --launcher` to a key instead");
        }
    }

    /// Writes a call's arguments (by reference: the writer is a struct, a copy would write nowhere).
    private delegate void Body(ref MessageWriter writer);

    private static MessageBuffer Call(DBusConnection connection, string member, string signature, Body body)
    {
        var writer = connection.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination: Service, path: Path, @interface: Interface, member: member, signature: signature);
            body(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    public static void Dispose() => watch?.Dispose();
}
