namespace Nearside;

/// Starting Nearside at sign-in: an XDG autostart entry (~/.config/autostart/nearside.desktop), as
/// KDE's Autostart settings list it.
internal static class Startup
{
    private const string Name = "Nearside";
    private static readonly string FilePath = Path.Combine(Log.XdgDir("XDG_CONFIG_HOME", ".config"), "autostart", "nearside.desktop");

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsOn
    {
        get
        {
            try
            {
                return File.Exists(FilePath) && File.ReadLines(FilePath).Any(l => l == $"Exec={Command}")
                    && !File.ReadLines(FilePath).Any(l => l.Trim() is "Hidden=true" or "X-KDE-autostart-enabled=false");
            }
            catch (IOException)
            {
                return false;
            }
        }
        set
        {
            try
            {
                if (!value)
                {
                    File.Delete(FilePath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png");
                File.WriteAllText(FilePath, $"""
                    [Desktop Entry]
                    Type=Application
                    Name={Name}
                    Comment=Your Android phone and this computer, working together
                    Exec={Command}
                    Icon={icon}
                    Terminal=false
                    X-GNOME-Autostart-enabled=true

                    """);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Error($"start at sign-in: couldn't change it ({e.GetType().Name})");
            }
        }
    }
}
