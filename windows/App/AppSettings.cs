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

    /// Which phone files drag out of the Files window: "safe" (the default), "documents" or
    /// "all". A dragged copy has no Mark of the Web; saving from the menu keeps it.
    public static string FileDrags
    {
        get => Get("FileDrags") is "documents" or "all" ? Get("FileDrags")! : "safe";
        set => Set("FileDrags", value);
    }
}
