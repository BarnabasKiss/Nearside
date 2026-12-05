namespace Nearside;

/// "Your phone (Nearside)" in Explorer's Send to menu: the chosen files go to the phone as if
/// dropped on the panel. Explorer starts Nearside.exe --send-files <paths>; a second start hands
/// the paths to the running one (SingleInstance.SendFiles).
internal static class SendToPhone
{
    public const string Switch = "--send-files";

    private static bool IsDev => File.Exists(Path.Combine(AppContext.BaseDirectory, "phone-app.dev"));

    /// The Send to entry, pointing at this Nearside (made or corrected at each start). A
    /// development build has its own, so it never takes over the installed one's.
    private static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo),
        IsDev ? "Your phone (Nearside Dev).lnk" : "Your phone (Nearside).lnk");

    public static void Install()
    {
        try
        {
            var path = ShortcutPath;
            if (PhoneAppShortcuts.Target(path) is { } target
                && string.Equals(target.Path, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && target.Arguments == Switch) return;
            PhoneAppShortcuts.WriteShortcut(path, Switch, "Send to your phone with Nearside",
                Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.ico"));
            Log.Info("Send to: the entry for the phone is in place");
        }
        catch (Exception error)
        {
            Log.Error($"Send to: the entry couldn't be made: {error.GetType().Name}");
        }
    }

    /// The files Nearside was started with from Send to; null when it wasn't. Only files that
    /// exist count (a folder can't be sent).
    public static string[]? Arguments()
    {
        var args = Environment.GetCommandLineArgs();
        if (args.Length < 2 || args[1] != Switch) return null;
        return Files(args.Skip(2));
    }

    public static string[] Files(IEnumerable<string> paths) =>
        paths.Where(p => p.Length > 0 && Path.IsPathFullyQualified(p) && File.Exists(p)).Distinct().Take(500).ToArray();
}
