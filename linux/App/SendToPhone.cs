using System.Text;

namespace Nearside;

/// "Your phone (Nearside)" in Explorer's Send to menu: the chosen files go to the phone as if
/// dropped on the panel. Explorer starts Nearside.exe --send-files <paths>; a second start hands
/// the paths to the running one (SingleInstance.SendFiles).
/// Linux: the entry is a KDE service menu, "Send to your phone (Nearside)" in Dolphin's
/// right-click menu (a desktop file in $XDG_DATA_HOME/kio/servicemenus; Plasma 6 runs only
/// executable ones from the user's folder). Its Exec starts Nearside the same way.
internal static class SendToPhone
{
    public const string Switch = "--send-files";

    private static bool IsDev => File.Exists(Path.Combine(AppContext.BaseDirectory, "phone-app.dev"));

    /// The Send to entry, pointing at this Nearside (made or corrected at each start). A
    /// development build has its own, so it never takes over the installed one's.
    private static string ShortcutPath => Path.Combine(Log.XdgDir("XDG_DATA_HOME", ".local/share"), "kio", "servicemenus",
        IsDev ? "nearside-dev-send.desktop" : "nearside-send.desktop");

    public static void Install()
    {
        if (!OperatingSystem.IsLinux()) return; // Linux: file modes are Unix's (and keeps the analyzer sure of it)
        try
        {
            var path = ShortcutPath;
            var text = Entry();
            // Linux: the desktop file is the shortcut; rewritten only when it changed (the app moved).
            if (File.Exists(path) && File.ReadAllText(path) == text
                && (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, text);
            File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            File.Move(temporary, path, overwrite: true);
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

    // Linux: what PhoneAppShortcuts.WriteShortcut does with a .lnk, as a service menu.

    /// The service menu: on any local file (all/allfiles leaves folders out), %F for the chosen files.
    private static string Entry()
    {
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png");
        return new StringBuilder()
            .Append("[Desktop Entry]\n")
            .Append("Type=Service\n")
            .Append("MimeType=all/allfiles;\n")
            .Append("X-KDE-Protocols=file\n")
            .Append("Actions=sendToPhone;\n")
            .Append('\n')
            .Append("[Desktop Action sendToPhone]\n")
            .Append(IsDev ? "Name=Send to your phone (Nearside Dev)\n" : "Name=Send to your phone (Nearside)\n")
            .Append($"Icon={Escape(icon)}\n")
            .Append($"Exec={LaunchCommand()} {Switch} %F\n")
            .ToString();
    }

    /// How this Nearside is started: the program itself, or `dotnet Nearside.dll` for a
    /// development build run that way (as PhoneAppShortcuts' LaunchCommand).
    private static string LaunchCommand()
    {
        var program = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Nearside");
        var parts = Path.GetFileNameWithoutExtension(program) == "dotnet"
            ? new[] { program, Path.Combine(AppContext.BaseDirectory, "Nearside.dll") }
            : new[] { program };
        return string.Join(" ", parts.Select(Quote));
    }

    /// An argument for Exec: in double quotes, with ", `, $ and \ escaped (the desktop entry
    /// spec), then escaped again as a desktop entry string; % doubled (a field code otherwise).
    private static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in argument)
        {
            if (c is '"' or '`' or '$' or '\\') quoted.Append('\\');
            quoted.Append(c == '%' ? "%%" : c.ToString());
        }
        return Escape(quoted.Append('"').ToString());
    }

    /// A desktop entry string value: backslashes and line breaks escaped, nothing unprintable.
    private static string Escape(string value)
    {
        var escaped = new StringBuilder();
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': escaped.Append(@"\\"); break;
                case '\n': escaped.Append(@"\n"); break;
                case '\t': escaped.Append(@"\t"); break;
                case '\r': escaped.Append(@"\r"); break;
                case < ' ': break;
                default: escaped.Append(c); break;
            }
        }
        return escaped.ToString();
    }
}
