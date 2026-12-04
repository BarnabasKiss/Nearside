namespace Nearside;

/// The phone's apps in the Start menu (Settings, off by default, as the Mac's launchers): a
/// shortcut per app in "Nearside Phone Apps", so Start search (and launchers that read the Start
/// menu) finds them. Each opens `nearside://open?package=<package>` with Nearside. Kept in step
/// with the phone's app list; the folder is Nearside's own, and turning the setting off removes it.
/// TODO(phase: launcher): Linux: a .desktop file per app in ~/.local/share/applications (in a
/// "Nearside Phone Apps" menu), and the nearside: scheme registered (x-scheme-handler/nearside).
/// Stub until then: the setting is kept, no shortcuts are written; links work (PackageFrom).
internal static class PhoneAppShortcuts
{
    public const string SettingKey = "PhoneApps.startMenu";
    public static bool On => AppSettings.Get(SettingKey) == "1";

    public static void Start()
    {
    }

    public static void SetOn(bool on)
    {
        AppSettings.Set(SettingKey, on ? "1" : "0");
    }

    /// What a package's shortcut runs Nearside with (the package is letters, digits, dots and
    /// underscores: nothing to quote).
    public static string Arguments(string package) => $"--link nearside://open?package={package}";

    public static bool SafePackage(string package) =>
        package.Length is > 0 and <= 255 && package.All(c => c < 128 && (char.IsAsciiLetterOrDigit(c) || c is '.' or '_'));

    /// The package from a `nearside://open?package=...` link, if it is one.
    public static string? PackageFrom(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "nearside" || uri.Host != "open") return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return query["package"] is { } package && SafePackage(package) ? package : null;
    }
}
