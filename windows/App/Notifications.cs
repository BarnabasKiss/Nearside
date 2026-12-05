using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Nearside.Engine;

namespace Nearside;

/// The phone's notifications (and Nearside's own) as Windows notifications. The engine says what to
/// show (BridgeNotifications.swift); what the user does with one goes back to it as a command.
/// Windows doesn't report a notification being cleared, so clearing is noticed when the engine
/// asks (reconcile): what's no longer in the notification center was cleared.
internal sealed class Notifications
{
    private const string PhoneGroup = "phone", LocalGroup = "local";
    private const int MaxTracked = 20;

    /// Tag (Windows allows 64 characters) to the engine's key, for what's on screen.
    private readonly Dictionary<string, (string Key, DateTime Shown)> shown = [];
    private readonly string iconFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nearside", "icons");

    public Notifications(Microsoft.UI.Dispatching.DispatcherQueue queue)
    {
        var manager = AppNotificationManager.Default;
        // Called on a pool thread: handled on the UI thread, the engine's.
        manager.NotificationInvoked += (_, e) =>
        {
            var (arguments, input) = (e.Arguments.ToDictionary(p => p.Key, p => Uri.UnescapeDataString(p.Value)), new Dictionary<string, string>(e.UserInput));
            queue.TryEnqueue(() => Invoked(arguments, input));
        };
        manager.Register();
        _ = manager.RemoveAllAsync(); // from an earlier run: the phone sends what's current
        EngineHost.Event += OnEvent;
        EngineHost.Changed += ShowRinging;
    }

    // MARK: Calls

    private const string CallGroup = "call";
    private static readonly string[] QuickReplies = ["Can't talk now. I'll call you back.", "I'll call you later.", "On my way."];
    /// The ringing call shown (its key and state), so it's only re-shown when it changes.
    private (string Key, string State)? ringShown;

    /// A call ringing on the phone: Windows' call notification (it stays up and rings), with
    /// Answer, Decline and, for a phone call, declining with a text.
    private void ShowRinging(Snapshot s)
    {
        var calls = s.Calls;
        var call = calls.Show ? calls.List.FirstOrDefault(c => c.Key == calls.Ringing) : null;
        var now = call == null ? ((string, string)?)null : (call.Key, call.State);
        if (now == ringShown) return;
        ringShown = now;
        _ = AppNotificationManager.Default.RemoveByGroupAsync(CallGroup);
        if (call == null) return;
        try
        {
            var builder = new AppNotificationBuilder()
                .SetScenario(AppNotificationScenario.IncomingCall)
                .AddArgument("call", Arg(call.Key))
                .AddText(Clean(call.Title, 100))
                .AddText(call.State == "screening" ? $"{call.Kind} · screening" : call.Kind);
            if (call.Photo != null && SaveIcon("call-" + call.Key, call.Photo) is { } photo)
            {
                builder.SetAppLogoOverride(new Uri(photo), AppNotificationImageCrop.Circle);
            }
            if (call.Number != null && s.Settings.TextMessages && call.Can.Contains("decline"))
            {
                var replies = new AppNotificationComboBox("reply").SetSelectedItem("0");
                for (var i = 0; i < QuickReplies.Length; i++) replies.AddItem(i.ToString(), QuickReplies[i]);
                builder.AddComboBox(replies);
                builder.AddButton(new AppNotificationButton("Text").AddArgument("call", Arg(call.Key)).AddArgument("do", "text"));
            }
            if (call.Can.Contains("decline"))
            {
                builder.AddButton(new AppNotificationButton("Decline").AddArgument("call", Arg(call.Key)).AddArgument("do", "decline")
                    .SetButtonStyle(AppNotificationButtonStyle.Critical));
            }
            if (call.Can.Contains("answer"))
            {
                builder.AddButton(new AppNotificationButton("Answer").AddArgument("call", Arg(call.Key)).AddArgument("do", "answer")
                    .SetButtonStyle(AppNotificationButtonStyle.Success));
            }
            if (calls.RingHere && call.State == "incoming") builder.SetAudioEvent(AppNotificationSoundEvent.Call, AppNotificationAudioLooping.Loop);
            else builder.MuteAudio();
            var notification = builder.BuildNotification();
            notification.Tag = "ringing";
            notification.Group = CallGroup;
            AppNotificationManager.Default.Show(notification);
        }
        catch (Exception error)
        {
            Log.Error($"the call notification couldn't be shown: {error.GetType().Name} 0x{error.HResult:X8}");
        }
    }

    private static void CallInvoked(string key, Dictionary<string, string> args, Dictionary<string, string> input)
    {
        switch (args.GetValueOrDefault("do"))
        {
            case "answer": EngineHost.Command("callAct", new { key, action = "answer" }); break;
            case "decline": EngineHost.Command("callAct", new { key, action = "decline" }); break;
            case "text":
                var choice = int.TryParse(input.GetValueOrDefault("reply"), out var i) && i >= 0 && i < QuickReplies.Length ? i : 0;
                EngineHost.Command("callDeclineText", new { key, text = QuickReplies[choice] });
                break;
        }
    }

    public void Unregister() => AppNotificationManager.Default.Unregister();

    private void OnEvent(string name, JsonElement e)
    {
        switch (name)
        {
            case "notify": Show(e); break;
            case "notifyLocal": ShowLocal(e); break;
            case "notifyRemove": Remove(e.GetProperty("key").GetString()!); break;
            case "notifyKeepOnly":
                var keep = e.GetProperty("keys").EnumerateArray().Select(k => k.GetString()).ToHashSet();
                foreach (var (tag, entry) in shown.ToList())
                {
                    if (!keep.Contains(entry.Key)) Remove(entry.Key);
                }
                break;
            case "notifyRemoveAll":
                shown.Clear();
                _ = AppNotificationManager.Default.RemoveByGroupAsync(PhoneGroup);
                break;
            case "notifyReconcile": _ = ReconcileAsync(); break;
        }
    }

    /// An argument's value, safe inside the notification's XML: Windows doesn't escape quotes and
    /// apostrophes there, and one (a key, an app's name) made it refuse the whole notification.
    /// Decoded again where notifications are clicked.
    private static string Arg(string value) => Uri.EscapeDataString(value);

    /// A button's label, safe inside the XML for the same reason: an apostrophe in a button
    /// ("Don't …") made Windows refuse the notification. Typographic quotes look the same.
    private static string Label(string text) => text.Replace('\'', '\u2019').Replace('"', '\u201D');

    /// Which of a notification's fields hold characters XML treats specially (names only).
    private static string Awkward(JsonElement e, string key, string app, string title, string text)
    {
        var fields = new List<(string Name, string Value)> { ("key", key), ("app", app), ("title", title), ("text", text),
            ("package", e.GetProperty("package").GetString() ?? "") };
        foreach (var a in e.GetProperty("actions").EnumerateArray()) fields.Add(("button", a.GetProperty("title").GetString() ?? ""));
        var found = fields.SelectMany(f => new[] { ('"', "double quote"), ('\'', "apostrophe"), ('<', "<"), ('&', "&") }
            .Where(c => f.Value.Contains(c.Item1)).Select(c => $"{f.Name}: {c.Item2}")).Distinct().ToList();
        return found.Count == 0 ? " (no special characters)" : $" ({string.Join(", ", found)})";
    }

    private void Show(JsonElement e)
    {
        var key = e.GetProperty("key").GetString()!;
        var app = Clean(e.GetProperty("app").GetString(), 100);
        var title = Clean(e.GetProperty("title").GetString(), 200);
        var text = Clean(e.GetProperty("text").GetString(), 1000);
        var quiet = e.GetProperty("quiet").GetBoolean();
        try
        {
            // A click opens it on this PC or on the phone (Settings): the app's package goes along.
            var builder = new AppNotificationBuilder()
                .AddArgument("key", Arg(key))
                .AddArgument("package", Arg(e.GetProperty("package").GetString() ?? ""))
                .AddArgument("app", Arg(app))
                .SetAttributionText(app)
                .AddText(title.Length > 0 ? title : app)
                .AddText(text);
            var iconPackage = e.GetProperty("package").GetString() ?? app;
            // The phone sends an app's icon once per connection: later ones use the saved file.
            var iconData = e.TryGetProperty("icon", out var icon) ? icon.GetString() : null;
            if (SaveIcon(iconPackage, iconData) is { } file)
            {
                builder.SetAppLogoOverride(new Uri(file), AppNotificationImageCrop.Default);
            }
            var index = 0;
            foreach (var action in e.GetProperty("actions").EnumerateArray().Take(5)) // Windows shows up to 5 buttons
            {
                var label = Clean(action.GetProperty("title").GetString(), 40);
                var button = new AppNotificationButton(Label(label)).AddArgument("key", Arg(key)).AddArgument("action", Arg(index.ToString()));
                if (action.GetProperty("reply").GetBoolean())
                {
                    builder.AddTextBox("reply", Label(label), "");
                    button.SetInputId("reply");
                }
                builder.AddButton(button);
                index++;
            }
            // "Open on PC": the app in a window here, at this notification (room permitting: 5 buttons).
            var package = e.GetProperty("package").GetString() ?? "";
            if (index < 5 && package.Length > 0 && AppSettings.PhoneAppsAvailable)
            {
                builder.AddButton(new AppNotificationButton("Open on PC").AddArgument("key", Arg(key)).AddArgument("here", "1")
                    .AddArgument("package", Arg(package)).AddArgument("app", Arg(app)));
            }
            if (package.Length > 0)
            {
                // In the notification's right-click menu, not among its buttons.
                builder.AddButton(new AppNotificationButton(Label($"Mute notifications from {app}")).AddArgument("key", Arg(key))
                    .AddArgument("mute", Arg(package)).SetContextMenuPlacement());
            }
            if (quiet) builder.MuteAudio();
            var notification = builder.BuildNotification();
            notification.Tag = Tag(key);
            notification.Group = PhoneGroup;
            notification.SuppressDisplay = quiet; // in the notification center only, no pop-up
            AppNotificationManager.Default.Show(notification);
            if (notification.Id == 0) return; // not shown (notifications off for Nearside)
            shown[notification.Tag] = (key, DateTime.UtcNow);
            // Windows keeps 20 per app and drops the oldest: those aren't cleared by the user, so
            // they're no longer tracked (never dismissed on the phone for it).
            foreach (var old in shown.OrderByDescending(p => p.Value.Shown).Skip(MaxTracked).Select(p => p.Key).ToList()) shown.Remove(old);
            Log.Info($"notification shown{(quiet ? " (quiet)" : "")}, {shown.Count} on screen");
        }
        catch (Exception error)
        {
            Log.Error($"a phone notification couldn't be shown: {error.GetType().Name} 0x{error.HResult:X8}{Awkward(e, key, app, title, text)}"); // no content in the log
        }
    }

    private static void ShowLocal(JsonElement e)
    {
        var id = e.GetProperty("id").GetString()!;
        try
        {
            var builder = new AppNotificationBuilder()
                .AddArgument("key", Arg(id))
                .AddArgument("local", "1")
                .AddText(Clean(e.GetProperty("title").GetString(), 200))
                .AddText(Clean(e.GetProperty("body").GetString(), 1000));
            // Its button does as a click does.
            if (e.TryGetProperty("button", out var button) && button.GetString() is { Length: > 0 } title)
            {
                builder.AddButton(new AppNotificationButton(Label(title)).AddArgument("key", Arg(id)).AddArgument("local", "1"));
            }
            var notification = builder.BuildNotification();
            notification.Tag = Tag(id);
            notification.Group = LocalGroup;
            AppNotificationManager.Default.Show(notification);
            // Id 0: Windows didn't show it (notifications off for Nearside, say). No content logged.
            Log.Info(notification.Id == 0 ? "a notification of Nearside's own wasn't shown (notifications off?)"
                : $"a notification of Nearside's own shown{(e.TryGetProperty("button", out _) ? ", with a button" : "")}");
        }
        catch (Exception error)
        {
            Log.Error($"a notification of Nearside's own couldn't be shown: {error.GetType().Name} 0x{error.HResult:X8}");
        }
    }

    /// Text for a notification: bounded, without characters XML can't carry.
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
        var tag = Tag(key);
        shown.Remove(tag);
        _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(tag, PhoneGroup);
    }

    /// The ones no longer in the notification center were cleared on this PC: dismiss them on the phone.
    /// Fails closed: nothing is dismissed unless notifications are on and the center's list looks whole.
    private async Task ReconcileAsync()
    {
        if (shown.Count == 0 || !Enabled) return;
        var all = await AppNotificationManager.Default.GetAllAsync();
        if (!Enabled || all.Count == 0) return; // turned off meanwhile, or an empty answer: no conclusions
        var present = all.Select(n => n.Tag).ToHashSet();
        var settled = DateTime.UtcNow.AddSeconds(-3); // just-shown ones may not be listed yet
        foreach (var (tag, entry) in shown.ToList())
        {
            if (present.Contains(tag) || entry.Shown > settled) continue;
            shown.Remove(tag);
            Log.Info("notification cleared on this PC: dismissing it on the phone");
            EngineHost.Command("notifDismissed", new { key = entry.Key });
        }
    }

    private static bool Enabled => AppNotificationManager.Default.Setting == AppNotificationSetting.Enabled;

    private void Invoked(Dictionary<string, string> args, Dictionary<string, string> input)
    {
        if (args.TryGetValue("call", out var call))
        {
            CallInvoked(call, args, input);
            return;
        }
        if (!args.TryGetValue("key", out var key)) return;
        // The engine treats "file:" keys as files it saved (a click reveals them): only our own
        // notifications may carry one.
        if (key.StartsWith("file:", StringComparison.Ordinal) && !args.ContainsKey("local")) return;
        // The same for "link:" (a link shared from the phone, opened by a click).
        if (key.StartsWith("link:", StringComparison.Ordinal) && !args.ContainsKey("local")) return;
        if (args.TryGetValue("mute", out var mutedPackage))
        {
            EngineHost.Command("setAppMuted", new { package = mutedPackage, muted = true });
        }
        else if (args.ContainsKey("here"))
        {
            EngineHost.Command("notifOpenHere", new { key, package = args.GetValueOrDefault("package"), app = args.GetValueOrDefault("app") });
        }
        else if (args.TryGetValue("action", out var action) && int.TryParse(action, out var index))
        {
            input.TryGetValue("reply", out var text);
            EngineHost.Command("notifAction", new { key, i = index, text });
        }
        else if (AppSettings.ClickOpensHere && args.GetValueOrDefault("package") is { Length: > 0 } package)
        {
            EngineHost.Command("notifOpenHere", new { key, package, app = args.GetValueOrDefault("app") });
        }
        else
        {
            EngineHost.Command("notifOpened", new { key });
        }
        shown.Remove(Tag(key));
    }

    /// A short, stable tag for a key of any length.
    /// The icon the phone sent with an app's notifications, if one was saved.
    public static string? IconFile(string package)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nearside", "icons", Tag(package) + ".png");
        return File.Exists(path) ? path : null;
    }

    private static string Tag(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    /// The app's icon as a file (Windows shows images from files): one per app, rewritten as it changes;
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
