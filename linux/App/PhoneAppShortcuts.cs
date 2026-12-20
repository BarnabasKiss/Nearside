using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// The phone's apps in the Start menu (Settings, off by default, as the Mac's launchers): a
/// shortcut per app in "Nearside Phone Apps", so Start search (and launchers that read the Start
/// menu) finds them. Each opens `nearside://open?package=<package>` with Nearside. Kept in step
/// with the phone's app list; the folder is Nearside's own, and turning the setting off removes it.
/// Linux: a desktop entry per app in $XDG_DATA_HOME/applications/nearside-phone-apps/ (so
/// KRunner, Kickoff and other launchers find them), shown in a "Nearside Phone Apps" submenu (an
/// applications-merged menu file); and Nearside's own entry, nearside.desktop, which takes
/// `nearside:` links (x-scheme-handler/nearside). Each runs Nearside with `--link <link>`, which
/// a running Nearside is handed (SingleInstance).
internal static class PhoneAppShortcuts
{
    public const string SettingKey = "PhoneApps.startMenu";
    public static bool On => AppSettings.Get(SettingKey) == "1";

    // Linux: XDG folders ($XDG_DATA_HOME, $XDG_CONFIG_HOME), not the Start menu's.
    private static readonly string Applications = Path.Combine(Log.XdgDir("XDG_DATA_HOME", ".local/share"), "applications");
    private static readonly string Folder = Path.Combine(Applications, "nearside-phone-apps");
    private static readonly string IconFolder = Path.Combine(Log.XdgDir("XDG_DATA_HOME", ".local/share"), "Nearside", "shortcut-icons");
    /// The submenu: a menu file merged into the desktop's application menu, and its name and icon.
    private static readonly string MenuFile = Path.Combine(Log.XdgDir("XDG_CONFIG_HOME", ".config"), "menus", "applications-merged", "nearside-phone-apps.menu");
    private static readonly string DirectoryFile = Path.Combine(Log.XdgDir("XDG_DATA_HOME", ".local/share"), "desktop-directories", "nearside-phone-apps.directory");
    private const string Category = "X-Nearside-PhoneApps";
    /// Nearside's own entry: it takes `nearside:` links, and names and draws Nearside for the
    /// desktop (the media controls' player, SystemMedia).
    public const string DesktopEntryId = "nearside";
    private static readonly string SelfEntry = Path.Combine(Applications, $"{DesktopEntryId}.desktop");
    public static bool DesktopEntryInstalled => File.Exists(SelfEntry);
    /// The apps as last listed: id -> (package, label); and each package's shortcut.
    private static Dictionary<string, (string Package, string Label)> apps = [];
    private static readonly Dictionary<string, string> shortcuts = [];
    private static bool listedThisRun;

    public static void Start()
    {
        EngineHost.Event += (name, e) =>
        {
            if (!On) return;
            if (name == "apps" && e.TryGetProperty("apps", out var list)) Sync(list);
            else if (name == "appIcons") _ = IconsAsync(e.GetProperty("icons"));
        };
        // Once connected, the list is asked for once per run (the phone may have new apps). The
        // phone away for a minute: its shortcuts go until it's back (then they're listed again).
        EngineHost.Changed += s =>
        {
            if (!On) return;
            if (s.PhoneAway)
            {
                if (Directory.Exists(Folder)) { RemoveAll(); Log.Info("start menu: phone away; its apps removed"); }
                listedThisRun = false;
                return;
            }
            if (listedThisRun || !s.Connected || !s.AppLinked) return;
            listedThisRun = true;
            EngineHost.Command("listApps");
        };
    }

    private static void RemoveAll()
    {
        try
        {
            if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true);
            if (Directory.Exists(IconFolder)) Directory.Delete(IconFolder, recursive: true);
            // Linux: the submenu and Nearside's own entry go with them.
            foreach (var file in new[] { MenuFile, DirectoryFile, SelfEntry }) if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"start menu: couldn't remove the shortcuts ({e.GetType().Name})");
        }
        Refresh();
    }

    /// A package's icon file (".b": with the Nearside badge; a new name so the desktop draws it afresh).
    private static string IconPath(string package) => Path.Combine(IconFolder, $"{package}.b.png");

    public static void SetOn(bool on)
    {
        AppSettings.Set(SettingKey, on ? "1" : "0");
        if (on)
        {
            listedThisRun = true;
            EngineHost.Command("listApps");
        }
        else
        {
            RemoveAll();
        }
    }

    /// What a package's shortcut runs Nearside with (the package is letters, digits, dots and
    /// underscores: nothing to quote).
    public static string Arguments(string package) => $"--link nearside://open?package={package}";

    /// A shortcut per app; apps sharing a name all get their packages added, so a newly installed
    /// app can never take another's shortcut. One that runs anything else is written again;
    /// others are removed.
    /// Linux: each file is named after its package (a desktop entry's id), so names can't collide.
    private static void Sync(JsonElement list)
    {
        if (EngineHost.Current.PhoneAway) return;
        apps = [];
        shortcuts.Clear();
        foreach (var app in list.EnumerateArray())
        {
            var package = app.GetProperty("package").GetString();
            if (package == null || !SafePackage(package)) continue;
            apps[app.GetProperty("id").GetString()!] = (package, app.GetProperty("label").GetString() ?? package);
        }
        try
        {
            Directory.CreateDirectory(Folder);
            WriteMenu();
            var shared = apps.Values.GroupBy(a => Label(a.Label), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Select(a => a.Package).Distinct().Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (package, label) in apps.Values.OrderBy(a => a.Package, StringComparer.Ordinal))
            {
                var name = Label(label);
                if (shared.Contains(name)) name = $"{name} ({package})";
                var file = $"{package}.desktop";
                if (!wanted.Add(file)) continue; // the same package listed twice (two activities): one shortcut
                var path = Path.Combine(Folder, file);
                shortcuts[package] = path;
                var icon = IconPath(package);
                Write(path, package, name, File.Exists(icon) ? icon : null);
            }
            foreach (var file in Directory.GetFiles(Folder, "*.desktop"))
            {
                if (!wanted.Contains(Path.GetFileName(file))) File.Delete(file);
            }
            Log.Info($"start menu: {wanted.Count} phone apps");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"start menu: couldn't write the shortcuts ({e.GetType().Name})");
        }
        Refresh();
    }

    /// The phone's icons as PNG files (rounded if they're full-bleed, with Nearside's badge), and
    /// the shortcuts that didn't have theirs yet.
    private static async Task IconsAsync(JsonElement icons)
    {
        Directory.CreateDirectory(IconFolder);
        var drawn = 0;
        foreach (var icon in icons.EnumerateObject())
        {
            if (!apps.TryGetValue(icon.Name, out var app)) continue;
            var file = IconPath(app.Package);
            var had = File.Exists(file);
            if (had) continue; // drawn once per app (removed with the shortcuts)
            try
            {
                var png = await File.ReadAllBytesAsync(icon.Value.GetProperty("path").GetString()!);
                png = Draw(png, round: icon.Value.GetProperty("adaptive").GetBoolean());
                await File.WriteAllBytesAsync(file, png);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
            {
                continue;
            }
            if (!had && shortcuts.TryGetValue(app.Package, out var path) && File.Exists(path))
            {
                var name = DesktopValue(path, "Name") ?? Label(app.Label);
                Write(path, app.Package, name, file);
                drawn++;
            }
        }
        if (drawn > 0) Refresh();
    }

    /// Nearside's logo, for the badge on each shortcut's icon (tells them from real PC apps).
    private static readonly string BadgeFile = Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png");

    /// The phone's icon as the shortcut shows it: full-bleed (adaptive) ones in a rounded square,
    /// as Android shows them, then Nearside's logo small in the bottom-right corner.
    /// Linux: drawn with Avalonia (on the UI thread) instead of Windows' pixel loops; the same picture.
    public static byte[] Draw(byte[] png, bool round)
    {
        using var source = new Bitmap(new MemoryStream(png));
        var size = source.PixelSize;
        using var target = new RenderTargetBitmap(size);
        using (var context = target.CreateDrawingContext())
        {
            var whole = new Rect(0, 0, size.Width, size.Height);
            if (round)
            {
                var radius = Math.Min(size.Width, size.Height) * 0.22;
                using (context.PushGeometryClip(new RectangleGeometry(whole, radius, radius)))
                {
                    context.DrawImage(source, whole);
                }
            }
            else
            {
                context.DrawImage(source, whole);
            }
            if (File.Exists(BadgeFile))
            {
                using var badge = new Bitmap(BadgeFile);
                var side = (int)(Math.Min(size.Width, size.Height) * 0.42);
                context.DrawImage(badge, new Rect(size.Width - side, size.Height - side, side, side));
            }
        }
        using var output = new MemoryStream();
        target.Save(output, new PngBitmapEncoderOptions());
        return output.ToArray();
    }

    private static void Write(string path, string package, string name, string? icon) =>
        WriteShortcut(path, $"--link {Quote($"nearside://open?package={package}")}", $"{name} on your phone, in a window (Nearside)", icon,
            name: name, category: Category);

    /// A shortcut to this Nearside with [arguments] (also the "Send to" one, SendToPhone).
    /// Linux: a desktop entry, written only when it would change (so the desktop isn't told of a
    /// change for nothing). `arguments` go into Exec as given: already quoted (Quote), field codes
    /// such as %F allowed. `name` is its name in menus (a .lnk's is its file name, the default
    /// here); `category` puts it in a submenu.
    public static void WriteShortcut(string path, string arguments, string description, string? icon = null, string? name = null, string? category = null)
    {
        var entry = new StringBuilder()
            .Append("[Desktop Entry]\n")
            .Append("Type=Application\n")
            .Append($"Name={Escape(name ?? Path.GetFileNameWithoutExtension(path))}\n")
            .Append($"Comment={Escape(description)}\n")
            .Append($"Exec={LaunchCommand()} {arguments}\n")
            .Append($"Icon={Escape(icon ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"))}\n")
            .Append(category != null ? $"Categories={category};\n" : "")
            .Append("Terminal=false\n")
            .Append("StartupNotify=false\n")
            .ToString();
        WriteIfChanged(path, entry);
    }

    /// What an existing shortcut starts, and with which arguments; null if there's none.
    /// Linux: from its Exec line. The path is this Nearside's own when the entry starts it as
    /// LaunchCommand does; otherwise the whole command, with no arguments.
    public static (string Path, string Arguments)? Target(string path)
    {
        try
        {
            if (!File.Exists(path) || DesktopValue(path, "Exec") is not { } exec) return null;
            var program = Unescape(LaunchCommand()) + " ";
            return exec.StartsWith(program, StringComparison.Ordinal) ? (Environment.ProcessPath ?? "", exec[program.Length..]) : (exec, "");
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// The submenu, and Nearside's own entry (for `nearside:` links).
    private static void WriteMenu()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(MenuFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(DirectoryFile)!);
        WriteIfChanged(MenuFile, $"""
            <!DOCTYPE Menu PUBLIC "-//freedesktop//DTD Menu 1.0//EN" "http://www.freedesktop.org/standards/menu-spec/1.0/menu.dtd">
            <Menu>
              <Name>Applications</Name>
              <Menu>
                <Name>Nearside Phone Apps</Name>
                <Directory>nearside-phone-apps.directory</Directory>
                <Include><Category>{Category}</Category></Include>
              </Menu>
            </Menu>

            """);
        WriteIfChanged(DirectoryFile, "[Desktop Entry]\nType=Directory\nName=Nearside Phone Apps\n"
            + $"Icon={Escape(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"))}\n");
        WriteIfChanged(SelfEntry, new StringBuilder()
            .Append("[Desktop Entry]\n")
            .Append("Type=Application\n")
            .Append("Name=Nearside\n")
            .Append("Comment=Your Android phone, on this PC\n")
            .Append($"Exec={LaunchCommand()} --link %u\n")
            .Append($"Icon={Escape(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"))}\n")
            .Append("MimeType=x-scheme-handler/nearside;\n")
            .Append("Categories=Utility;\n")
            .Append("NoDisplay=true\n")
            .Append("Terminal=false\n")
            .Append("StartupWMClass=Nearside\n")
            .ToString());
    }

    private static void WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, overwrite: true);
    }

    /// One key's value in a desktop entry (unescaped as written here), if it's there.
    private static string? DesktopValue(string path, string key)
    {
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith(key + "=", StringComparison.Ordinal)) return Unescape(line[(key.Length + 1)..]);
        }
        return null;
    }

    /// How this Nearside is started (arguments go after it): the program itself, or `dotnet
    /// Nearside.dll` for a development build run that way (a package will install a fixed path).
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
    public static string Quote(string argument)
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

    private static string Unescape(string value) =>
        value.Replace(@"\n", "\n").Replace(@"\t", "\t").Replace(@"\r", "\r").Replace(@"\\", "\\");

    /// Tells the desktop the entries changed: update-desktop-database for the link handler's
    /// cache (Plasma notices the files itself), if it's installed.
    private static void Refresh()
    {
        try
        {
            var start = new ProcessStartInfo("update-desktop-database") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
            start.ArgumentList.Add(Applications);
            using var process = Process.Start(start);
            process?.WaitForExit(5000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Not installed: the link handler is found once the desktop rebuilds its cache itself.
        }
    }

    public static bool SafePackage(string package) =>
        package.Length is > 0 and <= 255 && package.All(c => c < 128 && (char.IsAsciiLetterOrDigit(c) || c is '.' or '_'));

    /// The package from a `nearside://open?package=...` link, if it is one.
    public static string? PackageFrom(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "nearside" || uri.Host != "open") return null;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        return query["package"] is { } package && SafePackage(package) ? package : null;
    }

    /// A label as a menu entry's name: not empty, not too long, on one line. Its own parentheses
    /// become brackets, so a "(package)" suffix only ever comes from Sync.
    private static string Label(string label)
    {
        var name = new string(label.Select(c => c switch
        {
            '(' => '[',
            ')' => ']',
            _ when char.IsControl(c) => ' ',
            _ => c,
        }).ToArray()).Trim();
        if (name.Length == 0) name = "App";
        return name.Length > 80 ? name[..80] : name;
    }
}
