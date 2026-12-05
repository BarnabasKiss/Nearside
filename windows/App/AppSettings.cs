using Microsoft.Win32;

namespace Nearside;

/// The app's own settings (the engine keeps its own): HKCU\Software\Nearside.
internal static class AppSettings
{
    private const string KeyPath = @"Software\Nearside";

    public static string? Get(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(name) as string;
    }

    public static void Set(string name, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(name, value);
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

    /// Which phone files drag out of the Files window: "safe" (the default), "documents" or
    /// "all". A dragged copy has no Mark of the Web; saving from the menu keeps it.
    public static string FileDrags
    {
        get => Get("FileDrags") is "documents" or "all" ? Get("FileDrags")! : "safe";
        set => Set("FileDrags", value);
    }
}
