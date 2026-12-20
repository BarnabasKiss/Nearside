using System.Net.Sockets;
using System.Text;

namespace Nearside;

/// One Nearside per signed-in user. A second start asks the first to open its panel, then exits.
/// On Linux: a Unix domain socket in $XDG_RUNTIME_DIR (private to the user); the first start
/// listens on it, a second one connects and sends one line: "show", "launcher" (`Nearside --launcher`, for a
/// desktop shortcut), or "link <nearside: link>"; or "files" and a line break, then the paths from
/// the file manager's Send to (SendToPhone), each ended by a NUL (a Linux path may hold a line break).
internal static class SingleInstance
{
    private static readonly string SocketPath = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } runtime ? runtime : Path.GetTempPath(),
        $"nearside-{Environment.UserName}.sock");
    private static Socket? listener;
    private static Action? onShow;
    private static Action<string>? onLink;
    private static Action? onLauncher;
    private static Action<string[]>? onFiles;
    /// The most a "files" message reads (Explorer's command line is at most 32K characters; a
    /// Linux one is longer, and SendToPhone.Files keeps 500 paths).
    private const int MaxFiles = 1 << 20;

    /// True if this is the only one running (keep going); false after waking the other one.
    /// With `wake`, the other one opens its panel.
    public static bool Claim(bool wake = true)
    {
        if (Send(wake ? "show" : null)) return false;
        // Nobody answered: a socket file left by a crash is stale.
        try
        {
            if (File.Exists(SocketPath)) File.Delete(SocketPath);
            listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(SocketPath));
            listener.Listen(4);
        }
        catch (Exception e) when (e is SocketException or IOException or UnauthorizedAccessException)
        {
            // Two starting at the same moment: the other one won.
            Log.Error($"single instance: couldn't listen ({e.GetType().Name})");
            listener?.Dispose();
            listener = null;
            return !Send(wake ? "show" : null);
        }
        new Thread(Listen) { IsBackground = true, Name = "Single instance" }.Start();
        return true;
    }

    /// Hands a `nearside:` link to the running Nearside. False if it isn't there.
    public static bool SendLink(string link) => link.Length <= 2048 && !link.Contains('\n') && Send($"link {link}");

    /// Hands files from Explorer's Send to to the running Nearside (one path per line), as
    /// SendLink does. False if it isn't there.
    /// Linux: from Dolphin's service menu; each path ends with a NUL instead of a line.
    public static bool SendFiles(string[] paths) => Send("files\n" + string.Concat(paths.Select(p => p + "\0")), line: false);

    /// Calls `received` (on a pool thread) with the files another start hands over (TrayIcon.OnSendFiles).
    public static void OnFilesReceived(Action<string[]> received) => onFiles = received;

    /// Asks the running Nearside to open its launcher. False if it isn't there.
    public static bool SendLauncher() => Send("launcher");

    /// Calls `requested` (on a pool thread) each time another start asks for the launcher.
    public static void OnLauncherRequested(Action requested) => onLauncher = requested;

    /// Calls `requested` (on a pool thread) each time another start asks for the panel.
    public static void OnShowRequested(Action requested) => onShow = requested;

    /// Calls `received` (on a pool thread) with each link another start hands over (TrayIcon.OnLink).
    public static void OnLinkReceived(Action<string> received) => onLink = received;

    /// Connects to the running one and sends a line (null: only checks it's there), or with
    /// `line` false the text as it is.
    private static bool Send(string? text, bool line = true)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            if (text != null) socket.Send(Encoding.UTF8.GetBytes(line ? text + "\n" : text));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static void Listen()
    {
        while (listener != null)
        {
            try
            {
                using var client = listener.Accept();
                client.ReceiveTimeout = 2000;
                var buffer = new byte[4096];
                var length = 0;
                while (length < buffer.Length)
                {
                    var read = client.Receive(buffer, length, buffer.Length - length, SocketFlags.None);
                    if (read == 0) break;
                    length += read;
                    if (Array.IndexOf(buffer, (byte)'\n', 0, length) >= 0) break;
                }
                var text = Encoding.UTF8.GetString(buffer, 0, length).Split('\n')[0];
                if (text == "files")
                {
                    // The paths follow until the other start closes the socket.
                    var files = new MemoryStream();
                    files.Write(buffer, 0, length);
                    var read = 0;
                    do
                    {
                        read = client.Receive(buffer);
                        files.Write(buffer, 0, read);
                    }
                    while (read > 0 && files.Length < MaxFiles);
                    var all = Encoding.UTF8.GetString(files.GetBuffer(), 0, (int)files.Length);
                    var paths = all[(all.IndexOf('\n') + 1)..].Split('\0', StringSplitOptions.RemoveEmptyEntries);
                    Log.Info($"another start sent {paths.Length} files");
                    onFiles?.Invoke(SendToPhone.Files(paths));
                }
                else if (text == "show") onShow?.Invoke();
                else if (text == "launcher")
                {
                    Log.Info("another start asked for the launcher");
                    onLauncher?.Invoke();
                }
                else if (text.StartsWith("link ", StringComparison.Ordinal)) onLink?.Invoke(text[5..]);
            }
            catch (SocketException e)
            {
                Log.Error($"single instance: {e.SocketErrorCode}");
            }
        }
    }
}
