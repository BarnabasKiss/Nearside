using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Threading;
using Nearside.Engine;
using Tmds.DBus.Protocol;

namespace Nearside;

/// The phone's notifications (and Nearside's own) as desktop notifications. The engine says what to
/// show (BridgeNotifications.swift); what the user does with one goes back to it as a command.
/// Linux: freedesktop notifications over D-Bus (org.freedesktop.Notifications; Plasma's own on
/// KDE). Unlike Windows, the server reports a notification being closed, and why: one the user
/// dismissed is dismissed on the phone at once, so there's nothing to reconcile later.
internal sealed class Notifications
{
    private const string Service = "org.freedesktop.Notifications", ObjectPath = "/org/freedesktop/Notifications", Interface = "org.freedesktop.Notifications";
    private const int MaxTracked = 20;

    /// The server's id to what it shows, for what's on screen.
    private readonly Dictionary<uint, Shown> shown = [];
    private readonly string iconFolder = IconFolder;
    private readonly Dispatcher queue;
    private DBusConnection? connection;
    private readonly List<IDisposable> watches = [];
    /// What the server can do (GetCapabilities): markup in the body, KDE's inline reply.
    private bool markup, inlineReply;
    /// Shown before the connection was up: shown once it is.
    private readonly Task ready;

    /// What a notification on screen is: a phone notification (its key, package and app), one of
    /// Nearside's own (local), or the ringing call.
    private sealed record Shown(string Key, string Package, string App, DateTime When, bool Local = false, bool Call = false)
    {
        /// The actions it was shown with, by the id the server reports ("0".."4", "here"...).
        public Dictionary<string, int> Buttons { get; } = [];
        /// The button that takes a reply (KDE's inline reply), if one does.
        public int? ReplyIndex { get; set; }
    }

    public Notifications(Dispatcher queue)
    {
        this.queue = queue;
        ready = ConnectAsync();
        EngineHost.Event += OnEvent;
        EngineHost.Changed += ShowRinging;
    }

    private async Task ConnectAsync()
    {
        try
        {
            connection = DBusConnection.Session;
            // Signals arrive on the connection's thread: handled on the UI thread, the engine's.
            watches.Add(await connection.WatchSignalAsync(Service, ObjectPath, Interface, "ActionInvoked",
                (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadString()); },
                (Notification<(uint, string)> n) => { if (n.HasValue) { var (id, arg) = n.Value; queue.Post(() => ActionInvoked(id, arg)); } },
                ObserverFlags.None, emitOnCapturedContext: false));
            watches.Add(await connection.WatchSignalAsync(Service, ObjectPath, Interface, "NotificationClosed",
                (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadUInt32()); },
                (Notification<(uint, uint)> n) => { if (n.HasValue) { var (id, arg) = n.Value; queue.Post(() => Closed(id, arg)); } },
                ObserverFlags.None, emitOnCapturedContext: false));
            // KDE: the text typed into a notification's reply box.
            watches.Add(await connection.WatchSignalAsync(Service, ObjectPath, Interface, "NotificationReplied",
                (Message m, object? _) => { var r = m.GetBodyReader(); return (r.ReadUInt32(), r.ReadString()); },
                (Notification<(uint, string)> n) => { if (n.HasValue) { var (id, arg) = n.Value; queue.Post(() => Replied(id, arg)); } },
                ObserverFlags.None, emitOnCapturedContext: false));
            var capabilities = await connection.CallMethodAsync(CapabilitiesMessage(connection),
                (Message m, object? _) => m.GetBodyReader().ReadArrayOfString());
            markup = capabilities.Contains("body-markup");
            inlineReply = capabilities.Contains("inline-reply");
            Log.Info($"notifications: {string.Join(", ", capabilities.Where(c => c is "actions" or "body-markup" or "inline-reply" or "persistence" or "sound"))}");
        }
        catch (Exception e)
        {
            Log.Error($"notifications: no notification server over D-Bus ({e.GetType().Name}: {e.Message})");
            connection = null;
        }
    }

    // MARK: Calls

    private static readonly string[] QuickReplies = ["Can't talk now. I'll call you back.", "I'll call you later.", "On my way."];
    /// The ringing call shown (its key and state), so it's only re-shown when it changes.
    private (string Key, string State)? ringShown;
    private uint ringId;

    /// A call ringing on the phone: a critical notification (it stays up, and rings when the call
    /// rings here), with Answer, Decline and, for a phone call, declining with a text.
    /// Linux: freedesktop notifications have no list to pick from (Windows' combo box), so each
    /// quick reply is a button of its own.
    private async void ShowRinging(Snapshot s)
    {
        var calls = s.Calls;
        var call = calls.Show ? calls.List.FirstOrDefault(c => c.Key == calls.Ringing) : null;
        var now = call == null ? ((string, string)?)null : (call.Key, call.State);
        if (now == ringShown) return;
        ringShown = now;
        if (ringId != 0)
        {
            shown.Remove(ringId);
            _ = CloseAsync(ringId);
            ringId = 0;
        }
        if (call == null) return;
        try
        {
            var entry = new Shown(call.Key, "", "", DateTime.UtcNow, Call: true);
            var actions = new List<string> { "default", "" };
            if (call.Can.Contains("answer")) actions.AddRange(["answer", "Answer"]);
            if (call.Can.Contains("decline")) actions.AddRange(["decline", "Decline"]);
            if (call.Number != null && s.Settings.TextMessages && call.Can.Contains("decline"))
            {
                for (var i = 0; i < QuickReplies.Length; i++) actions.AddRange([$"text{i}", QuickReplies[i]]);
            }
            var hints = new Dictionary<string, VariantValue> { ["urgency"] = (byte)2, ["category"] = "call.incoming" };
            if (call.Photo != null && SaveIcon("call-" + call.Key, call.Photo) is { } photo) hints["image-path"] = new Uri(photo).AbsoluteUri;
            if (calls.RingHere && call.State == "incoming") hints["sound-name"] = "phone-incoming-call";
            else hints["suppress-sound"] = true;
            var body = call.State == "screening" ? $"{call.Kind}, screening" : call.Kind;
            var id = await NotifyAsync(Clean(call.Title, 100), body, "", actions, hints, timeout: 0);
            if (id == 0) return;
            if (ringShown != now) // the call changed while it was being shown
            {
                _ = CloseAsync(id);
                return;
            }
            ringId = id;
            shown[id] = entry;
        }
        catch (Exception error)
        {
            Log.Error($"the call notification couldn't be shown: {error.GetType().Name}");
        }
    }

    private static void CallInvoked(string key, string action)
    {
        switch (action)
        {
            case "answer": EngineHost.Command("callAct", new { key, action = "answer" }); break;
            case "decline": EngineHost.Command("callAct", new { key, action = "decline" }); break;
            case var text when text.StartsWith("text", StringComparison.Ordinal):
                var choice = int.TryParse(text[4..], out var i) && i >= 0 && i < QuickReplies.Length ? i : 0;
                EngineHost.Command("callDeclineText", new { key, text = QuickReplies[choice] });
                break;
        }
    }

    /// Nearside's notifications go with it (Windows: the registration with the notification center).
    public void Unregister()
    {
        foreach (var id in shown.Keys.ToList()) _ = CloseAsync(id);
        shown.Clear();
        foreach (var watch in watches) watch.Dispose();
        watches.Clear();
    }

    private void OnEvent(string name, JsonElement e)
    {
        switch (name)
        {
            case "notify": Show(e.Clone()); break;
            case "notifyLocal": ShowLocal(e.Clone()); break;
            case "notifyRemove": Remove(e.GetProperty("key").GetString()!); break;
            case "notifyKeepOnly":
                var keep = e.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).ToHashSet();
                foreach (var (id, entry) in shown.ToList())
                {
                    if (!entry.Local && !entry.Call && !keep.Contains(entry.Key)) Remove(entry.Key);
                }
                break;
            case "notifyRemoveAll":
                foreach (var (id, entry) in shown.ToList())
                {
                    if (entry.Local || entry.Call) continue;
                    shown.Remove(id);
                    _ = CloseAsync(id);
                }
                break;
            // Windows asks the notification center what was cleared; here NotificationClosed said so already.
            case "notifyReconcile": break;
        }
    }

    private async void Show(JsonElement e)
    {
        var key = e.GetProperty("key").GetString()!;
        var app = Clean(e.GetProperty("app").GetString(), 100);
        var title = Clean(e.GetProperty("title").GetString(), 200);
        var text = Clean(e.GetProperty("text").GetString(), 1000);
        var quiet = e.GetProperty("quiet").GetBoolean();
        try
        {
            // A click opens it on this PC or on the phone (Settings): the app's package goes along.
            var package = e.GetProperty("package").GetString() ?? "";
            var entry = new Shown(key, package, app, DateTime.UtcNow);
            var actions = new List<string> { "default", "" };
            var hints = new Dictionary<string, VariantValue>
            {
                // KDE shows it as the notification's source, as Windows' attribution text.
                ["x-kde-origin-name"] = app,
                // Quiet: no pop-up, no sound (in the history only, as far as the server allows).
                ["urgency"] = (byte)(quiet ? 0 : 1),
            };
            if (quiet) hints["suppress-sound"] = true;
            var iconPackage = e.GetProperty("package").GetString() ?? app;
            // The phone sends an app's icon once per connection: later ones use the saved file.
            var iconData = e.TryGetProperty("icon", out var icon) ? icon.GetString() : null;
            var file = SaveIcon(iconPackage, iconData);
            var index = 0;
            foreach (var action in e.GetProperty("actions").EnumerateArray().Take(5)) // Windows shows up to 5 buttons
            {
                var label = Clean(action.GetProperty("title").GetString(), 40);
                if (action.GetProperty("reply").GetBoolean() && inlineReply && entry.ReplyIndex == null)
                {
                    // KDE's reply box: "inline-reply" opens it, NotificationReplied brings the text.
                    entry.ReplyIndex = index;
                    actions.AddRange(["inline-reply", label]);
                    hints["x-kde-reply-placeholder-text"] = label;
                }
                else if (!action.GetProperty("reply").GetBoolean())
                {
                    entry.Buttons[index.ToString()] = index;
                    actions.AddRange([index.ToString(), label]);
                }
                // A reply button where the server can't take text (or a second one) is left out:
                // it would send an empty reply.
                index++;
            }
            // "Open on PC": the app in a window here, at this notification (room permitting: 5 buttons).
            if (index < 5 && package.Length > 0 && AppSettings.PhoneAppsAvailable) actions.AddRange(["here", "Open on PC"]);
            // TODO(phase: notifications): "Mute notifications from {app}" (Windows: the notification's
            // right-click menu). Freedesktop notifications have no menu; the panel's card offers it.
            var id = await NotifyAsync(title.Length > 0 ? title : app, text, file != null ? new Uri(file).AbsoluteUri : "", actions, hints, timeout: -1);
            if (id == 0) return; // not shown (no notification server)
            shown[id] = entry;
            // Only the latest are tracked, as on Windows: older ones are never dismissed on the phone for it.
            foreach (var old in shown.Where(p => !p.Value.Local && !p.Value.Call).OrderByDescending(p => p.Value.When).Skip(MaxTracked).Select(p => p.Key).ToList()) shown.Remove(old);
            Log.Info($"notification shown{(quiet ? " (quiet)" : "")}, {shown.Count} on screen");
        }
        catch (Exception error)
        {
            Log.Error($"a phone notification couldn't be shown: {error.GetType().Name}"); // no content in the log
        }
    }

    private async void ShowLocal(JsonElement e)
    {
        var id = e.GetProperty("id").GetString()!;
        try
        {
            var actions = new List<string> { "default", "" };
            // Its button does as a click does.
            if (e.TryGetProperty("button", out var button) && button.GetString() is { Length: > 0 } title)
            {
                actions.AddRange(["default-button", Clean(title, 40)]);
            }
            var shownId = await NotifyAsync(Clean(e.GetProperty("title").GetString(), 200), Clean(e.GetProperty("body").GetString(), 1000),
                "", actions, new Dictionary<string, VariantValue> { ["urgency"] = (byte)1 }, timeout: -1);
            if (shownId != 0) shown[shownId] = new Shown(id, "", "", DateTime.UtcNow, Local: true);
            // Id 0: it wasn't shown (no notification server, say). No content logged.
            Log.Info(shownId == 0 ? "a notification of Nearside's own wasn't shown (no notification server?)"
                : $"a notification of Nearside's own shown{(e.TryGetProperty("button", out _) ? ", with a button" : "")}");
        }
        catch (Exception error)
        {
            Log.Error($"a notification of Nearside's own couldn't be shown: {error.GetType().Name}");
        }
    }

    /// org.freedesktop.Notifications.Notify: the id the server gave it, 0 when there's no server.
    private async Task<uint> NotifyAsync(string summary, string body, string icon, List<string> actions,
        Dictionary<string, VariantValue> hints, int timeout)
    {
        await ready;
        if (connection == null) return 0;
        if (markup) body = body.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        hints.TryAdd("desktop-entry", "nearside");
        var message = NotifyMessage(connection, summary, body, icon.Length > 0 ? icon : AppIcon, actions.ToArray(), hints, timeout);
        return await connection.CallMethodAsync(message, (Message m, object? _) => m.GetBodyReader().ReadUInt32());
    }

    // The messages, written outside the async methods (a writer can't live across an await).

    private static MessageBuffer NotifyMessage(DBusConnection connection, string summary, string body, string icon, string[] actions,
        Dictionary<string, VariantValue> hints, int timeout)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Interface, member: "Notify", signature: "susssasa{sv}i");
        writer.WriteString("Nearside");
        writer.WriteUInt32(0);
        writer.WriteString(icon);
        writer.WriteString(summary);
        writer.WriteString(body);
        writer.WriteArray(actions);
        writer.WriteDictionary(hints);
        writer.WriteInt32(timeout);
        return writer.CreateMessage();
    }

    private static MessageBuffer CapabilitiesMessage(DBusConnection connection)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Interface, member: "GetCapabilities");
        return writer.CreateMessage();
    }

    private static MessageBuffer CloseMessage(DBusConnection connection, uint id)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: Service, path: ObjectPath, @interface: Interface, member: "CloseNotification", signature: "u");
        writer.WriteUInt32(id);
        return writer.CreateMessage();
    }

    private async Task CloseAsync(uint id)
    {
        try
        {
            await ready;
            if (connection == null) return;
            await connection.CallMethodAsync(CloseMessage(connection, id));
        }
        catch (Exception e)
        {
            Log.Info($"notifications: closing one failed ({e.GetType().Name})");
        }
    }

    /// Nearside's icon, for notifications without an app icon of their own.
    private static string AppIcon => new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png")).AbsoluteUri;

    /// Text for a notification: bounded, without control characters.
    private static string Clean(string? text, int limit)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var kept = new StringBuilder(Math.Min(text.Length, limit));
        foreach (var c in text)
        {
            if (kept.Length == limit) break;
            if (c is '\t' or '\n' or '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF)) kept.Append(c);
        }
        // Don't end on half a surrogate pair.
        if (kept.Length > 0 && char.IsHighSurrogate(kept[^1])) kept.Length--;
        return kept.ToString();
    }

    private void Remove(string key)
    {
        foreach (var (id, entry) in shown.ToList())
        {
            if (entry.Key != key || entry.Local || entry.Call) continue;
            shown.Remove(id);
            _ = CloseAsync(id);
        }
    }

    /// Closed (reason 1: expired, 2: dismissed by the user, 3: closed by us, 4: other). Only one
    /// the user dismissed is dismissed on the phone; one that expired stays in the history.
    private void Closed(uint id, uint reason)
    {
        if (!shown.TryGetValue(id, out var entry)) return;
        if (reason == 1) return; // timed out into the history: still there
        shown.Remove(id);
        if (reason != 2 || entry.Local || entry.Call) return;
        Log.Info("notification cleared on this PC: dismissing it on the phone");
        EngineHost.Command("notifDismissed", new { key = entry.Key });
    }

    private void Replied(uint id, string text)
    {
        if (!shown.TryGetValue(id, out var entry) || entry.ReplyIndex is not { } index) return;
        shown.Remove(id);
        EngineHost.Command("notifAction", new { key = entry.Key, i = index, text });
    }

    private void ActionInvoked(uint id, string action)
    {
        if (!shown.TryGetValue(id, out var entry)) return;
        var key = entry.Key;
        if (entry.Call)
        {
            CallInvoked(key, action);
            return;
        }
        if (action == "inline-reply") return; // KDE opened the reply box: NotificationReplied follows
        // The engine treats "file:" keys as files it saved (a click reveals them): only our own
        // notifications may carry one.
        if (key.StartsWith("file:", StringComparison.Ordinal) && !entry.Local) return;
        // The same for "link:" (a link shared from the phone, opened by a click).
        if (key.StartsWith("link:", StringComparison.Ordinal) && !entry.Local) return;
        if (entry.Local)
        {
            EngineHost.Command("notifOpened", new { key });
        }
        else if (action == "here")
        {
            EngineHost.Command("notifOpenHere", new { key, package = entry.Package, app = entry.App });
        }
        else if (entry.Buttons.TryGetValue(action, out var index))
        {
            EngineHost.Command("notifAction", new { key, i = index, text = (string?)null });
        }
        else if (AppSettings.ClickOpensHere && entry.Package.Length > 0)
        {
            EngineHost.Command("notifOpenHere", new { key, package = entry.Package, app = entry.App });
        }
        else
        {
            EngineHost.Command("notifOpened", new { key });
        }
        shown.Remove(id);
    }

    private static string IconFolder => Path.Combine(Log.XdgDir("XDG_CACHE_HOME", ".cache"), "Nearside", "icons");

    /// The icon the phone sent with an app's notifications, if one was saved.
    public static string? IconFile(string package)
    {
        var path = Path.Combine(IconFolder, Tag(package) + ".png");
        return File.Exists(path) ? path : null;
    }

    /// A short, stable tag for a key of any length.
    private static string Tag(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    /// The app's icon as a file (the server shows images from files): one per app, rewritten as it changes;
    /// the saved one when none came.
    private string? SaveIcon(string package, string? base64)
    {
        var path = Path.Combine(iconFolder, Tag(package) + ".png");
        if (string.IsNullOrEmpty(base64)) return File.Exists(path) ? path : null;
        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length > 512 * 1024) return null;
            Directory.CreateDirectory(iconFolder);
            if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length) File.WriteAllBytes(path, bytes);
            return path;
        }
        catch (Exception e) when (e is FormatException or IOException)
        {
            return null;
        }
    }
}
