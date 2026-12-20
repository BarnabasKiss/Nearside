using System.Text.Json;

namespace Nearside;

/// The app's own settings (the engine keeps its own): $XDG_CONFIG_HOME/Nearside/app.json
/// (~/.config/Nearside/app.json), as Windows' HKCU\Software\Nearside: names to strings.
internal static class AppSettings
{
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(Log.XdgDir("XDG_CONFIG_HOME", ".config"), "Nearside", "app.json");
    private static Dictionary<string, string>? values;

    public static string? Get(string name)
    {
        lock (Gate) return Load().GetValueOrDefault(name);
    }

    public static void Set(string name, string value)
    {
        lock (Gate)
        {
            var all = Load();
            if (all.TryGetValue(name, out var old) && old == value) return;
            all[name] = value;
            try
            {
                // Written whole, then moved over the old file: never half a file.
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var temporary = FilePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, FilePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"settings: couldn't save ({e.GetType().Name})");
            }
        }
    }

    private static Dictionary<string, string> Load()
    {
        if (values != null) return values;
        try
        {
            values = File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error($"settings: couldn't read them ({e.GetType().Name}); starting afresh");
        }
        return values ??= [];
    }

    /// Clicking a phone notification opens it in a window on this PC (the default), or on the phone.
    public static bool NotificationClickOpensHere
    {
        get => Get("NotificationClick") != "phone";
        set => Set("NotificationClick", value ? "pc" : "phone");
    }

    /// Phone-app windows work on this connection (not in the simple setup): "Open on PC", and a
    /// click opening a notification here, need them.
    public static bool PhoneAppsAvailable => !Engine.EngineHost.Current.Locked.Contains("phoneApps");

    /// A click opens the notification here: the setting, where this connection can.
    public static bool ClickOpensHere => NotificationClickOpensHere && PhoneAppsAvailable;

    /// Phone-app windows' motion, as the Mac's: "smooth" (the default: frames shown evenly, with
    /// as little delay as the Wi-Fi needs) or "responsive" (each frame the moment it's decoded).
    /// For windows opened from now on.
    public static bool Smooth
    {
        get => Get("Motion") != "responsive";
        set => Set("Motion", value ? "smooth" : "responsive");
    }

    /// Minutes a phone-app window may stay minimised before its app goes back to the phone; 0: never.
    public static int ReturnAfterMinutes
    {
        get => int.TryParse(Get("ReturnAfter"), out var minutes) && minutes > 0 ? minutes : 0;
        set => Set("ReturnAfter", value.ToString());
    }

    /// An Android keyboard layout's name chosen in Settings, or empty: the one matching this PC's.
    public static string KeyboardLayout
    {
        get => Get("KeyboardLayout") ?? "";
        set { Set("KeyboardLayout", value); KeyboardLayoutChanged?.Invoke(); }
    }

    /// The keyboard layout setting changed: open phone windows tell the phone.
    public static event Action? KeyboardLayoutChanged;

    /// Nearside looks for a new version a minute after it starts, then daily (the default).
    public static bool AutomaticUpdates
    {
        get => Get("AutomaticUpdates") != "0";
        set => Set("AutomaticUpdates", value ? "1" : "0");
    }

    /// "Nearside Camera" is there for this PC's apps (the default, as installed).
    public static bool Webcam
    {
        get => Get("Webcam") != "0";
        set => Set("Webcam", value ? "1" : "0");
    }

    /// Which phone files drag out of the Files window: "safe" (the default), "documents" or
    /// "all". A dragged copy has no Mark of the Web; saving from the menu keeps it.
    public static string FileDrags
    {
        get => Get("FileDrags") is "documents" or "all" ? Get("FileDrags")! : "safe";
        set => Set("FileDrags", value);
    }
}
