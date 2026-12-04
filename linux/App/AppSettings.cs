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
}
