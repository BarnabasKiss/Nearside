using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace Nearside;

/// Linux only (no Windows twin): what windows/App does with explorer.exe and the shell. Opening
/// files and links with their default app (xdg-open), showing a file in the file manager
/// (org.freedesktop.FileManager1), and the user's folders (xdg-user-dirs).
internal static class Desktop
{
    /// A file or a web link, in its default app.
    public static void Open(string pathOrUrl)
    {
        try
        {
            var start = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            start.ArgumentList.Add(pathOrUrl);
            Process.Start(start)?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Error($"xdg-open failed: {e.GetType().Name}");
        }
    }

    /// The file selected in the file manager (Dolphin on KDE), or its folder opened if that can't be asked.
    public static async void Reveal(string path)
    {
        try
        {
            var connection = DBusConnection.Session;
            await connection.CallMethodAsync(ShowItems(connection, path));
        }
        catch (Exception e)
        {
            Log.Info($"reveal: no file manager over D-Bus ({e.GetType().Name}); opening the folder");
            if (Path.GetDirectoryName(path) is { } folder) Open(folder);
        }
    }

    /// FileManager1.ShowItems([file URI], startup id): the message (a writer can't live across an await).
    private static MessageBuffer ShowItems(DBusConnection connection, string path)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(destination: "org.freedesktop.FileManager1", path: "/org/freedesktop/FileManager1",
            @interface: "org.freedesktop.FileManager1", member: "ShowItems", signature: "ass");
        writer.WriteArray(new[] { new Uri(path).AbsoluteUri });
        writer.WriteString("");
        return writer.CreateMessage();
    }

    /// An XDG user folder ("DOWNLOAD", "DESKTOP", "PICTURES"), from ~/.config/user-dirs.dirs; the
    /// English default under home when it isn't set.
    public static string Folder(string name)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var file = Path.Combine(Log.XdgDir("XDG_CONFIG_HOME", ".config"), "user-dirs.dirs");
        try
        {
            if (File.Exists(file))
            {
                foreach (var line in File.ReadLines(file))
                {
                    var prefix = $"XDG_{name}_DIR=";
                    if (!line.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    var value = line[prefix.Length..].Trim().Trim('"').Replace("$HOME", home);
                    if (Path.IsPathRooted(value)) return value;
                }
            }
        }
        catch (IOException)
        {
        }
        return Path.Combine(home, name switch { "DOWNLOAD" => "Downloads", "DESKTOP" => "Desktop", "PICTURES" => "Pictures", _ => name });
    }
}
