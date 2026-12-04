namespace Nearside;

/// The app's log, in $XDG_STATE_HOME/Nearside/nearside.log (~/.local/state/Nearside/nearside.log;
/// no phone content goes in it).
internal static class Log
{
    private static readonly object Gate = new();
    private static readonly string FilePath = Path.Combine(XdgDir("XDG_STATE_HOME", ".local/state"), "Nearside", "nearside.log");

    public static void Info(string message) => Write("info", message);
    public static void Error(string message) => Write("error", message);

    /// An XDG base directory: the variable if it's an absolute path, else its default under home.
    public static string XdgDir(string variable, string fallback) =>
        Environment.GetEnvironmentVariable(variable) is { Length: > 0 } dir && Path.IsPathRooted(dir)
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down.
        }
    }
}
