using System.Text;
using Avalonia.Threading;
using Nearside.Engine;
using Tmds.DBus.Protocol;

namespace Nearside;

/// The cover of what's playing on the phone, read from the engine once per cover.
internal static unsafe class MediaArt
{
    private static string? id;
    private static byte[]? bytes;

    public static byte[]? For(string? artId)
    {
        if (artId == null) return null;
        if (artId == id) return bytes;
        var p = Native.MediaArt(out var length);
        if (p == null) return null;
        try
        {
            bytes = new ReadOnlySpan<byte>(p, length).ToArray();
        }
        finally
        {
            Native.Free(p);
        }
        id = artId;
        return bytes;
    }
}

/// While the phone plays, Windows' own media controls are the phone's: the media overlay (volume
/// keys, Quick Settings) and the keyboard's play and skip keys. Nearside claims them only while
/// the phone plays (and Settings allows it); a minute after it pauses or stops they're let go.
/// Linux: an MPRIS player on the session bus (org.mpris.MediaPlayer2.Nearside), which Plasma's
/// media controls (the panel's Media Player widget, the lock screen, the media keys through
/// KDE's MPRIS handling) show and drive. Claiming is owning that bus name; letting go is releasing
/// it, so the player disappears from Plasma.
internal sealed class SystemMedia
{
    private const string BusName = "org.mpris.MediaPlayer2.Nearside", ObjectPath = "/org/mpris/MediaPlayer2";
    private const string RootInterface = "org.mpris.MediaPlayer2", PlayerInterface = "org.mpris.MediaPlayer2.Player";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private readonly Dispatcher queue;
    private readonly DispatcherTimer release = new() { Interval = TimeSpan.FromMinutes(1) };
    private bool claimed;
    private string? shownKey;
    /// What the player shows, read from the bus's thread (replaced whole, never changed).
    private volatile Shown shown = new("Stopped", false, false, false, [], 0, 0, false);
    private DBusConnection? connection;
    private bool handlerAdded;
    /// Claims and releases, one after another (each is a call on the bus).
    private Task busWork = Task.CompletedTask;
    private int track;
    private string? artFile;

    /// The player's state. Position in microseconds at `Stamp` (Stopwatch ticks); it moves on by
    /// itself while playing, as MPRIS expects.
    private sealed record Shown(string Status, bool CanNext, bool CanPrevious, bool CanSeek,
        Dictionary<string, VariantValue> Metadata, long Position, long Stamp, bool Playing)
    {
        public long PositionNow => Playing
            ? Position + (long)((System.Diagnostics.Stopwatch.GetTimestamp() - Stamp) * 1_000_000.0 / System.Diagnostics.Stopwatch.Frequency)
            : Position;
    }

    public SystemMedia(Dispatcher queue)
    {
        this.queue = queue;
        release.Tick += (_, _) => LetGo();
        EngineHost.Changed += Update;
        Update(EngineHost.Current);
    }

    internal void Update(Snapshot s)
    {
        var now = s.Connected && s.Settings.MediaControls && s.Settings.MediaKeys ? s.Media : null;
        if (now == null)
        {
            LetGo();
            return;
        }
        if (now.Playing)
        {
            release.Stop();
            if (!claimed) Claim();
        }
        else if (!claimed)
        {
            return; // paused before it was ever claimed: the PC's own players keep the keys
        }
        else if (!release.IsEnabled)
        {
            release.Start();
        }
        var before = shown;
        var metadata = before.Metadata;
        var key = $"{now.Title}\n{now.Artist}\n{now.ArtId}\n{now.Duration}";
        var newTrack = key != shownKey;
        if (newTrack)
        {
            shownKey = key;
            metadata = Metadata(now);
        }
        var position = (long)(Math.Min(now.Position, now.Duration > 0 ? now.Duration : now.Position) * 1_000_000);
        var next = new Shown(now.Playing ? "Playing" : "Paused", now.Can.Contains("next"), now.Can.Contains("prev"),
            now.Can.Contains("seek") && now.Duration > 0, metadata, position, System.Diagnostics.Stopwatch.GetTimestamp(), now.Playing);
        shown = next;
        // What changed, for whoever shows the player (Plasma reads the rest when it needs it).
        var changed = new Dictionary<string, VariantValue>();
        if (next.Status != before.Status) changed["PlaybackStatus"] = next.Status;
        if (next.CanNext != before.CanNext) changed["CanGoNext"] = next.CanNext;
        if (next.CanPrevious != before.CanPrevious) changed["CanGoPrevious"] = next.CanPrevious;
        if (next.CanSeek != before.CanSeek) changed["CanSeek"] = next.CanSeek;
        if (newTrack) changed["Metadata"] = new Dict<string, VariantValue>(metadata);
        if (changed.Count > 0) Signal(PropertiesChangedMessage, changed);
        // A jump (a seek on the phone, a new track): position isn't sent as a change, but as Seeked.
        if (!newTrack && Math.Abs(before.PositionNow - position) > 2_000_000) Signal(SeekedMessage, position);
    }

    /// The track's metadata: its id (a new one per track), title, artist (else the app) and cover
    /// (as a file: MPRIS takes a URL).
    private Dictionary<string, VariantValue> Metadata(NowPlaying now)
    {
        var metadata = new Dictionary<string, VariantValue>
        {
            ["mpris:trackid"] = new ObjectPath($"/dev/nearside/track/{++track}"),
            ["xesam:title"] = now.Title,
            ["xesam:artist"] = VariantValue.Array(new[] { now.Artist.Length > 0 ? now.Artist : now.App }),
        };
        if (now.Duration > 0) metadata["mpris:length"] = (long)(now.Duration * 1_000_000);
        if (MediaArt.For(now.ArtId) is { } jpeg && ArtFile(jpeg) is { } path) metadata["mpris:artUrl"] = new Uri(path).AbsoluteUri;
        return metadata;
    }

    /// The cover in $XDG_CACHE_HOME/Nearside, a new name per cover (Plasma keeps what it read by
    /// its URL); the previous one goes.
    private string? ArtFile(byte[] jpeg)
    {
        try
        {
            var folder = Path.Combine(Log.XdgDir("XDG_CACHE_HOME", ".cache"), "Nearside");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"media-art-{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(jpeg))[..16].ToLowerInvariant()}.jpg");
            if (path == artFile && File.Exists(path)) return path;
            File.WriteAllBytes(path, jpeg);
            if (artFile != null && artFile != path) File.Delete(artFile);
            artFile = path;
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"media: the cover couldn't be saved ({e.GetType().Name})");
            return null;
        }
    }

    private void Claim()
    {
        claimed = true;
        OnBus(async () =>
        {
            if (connection == null)
            {
                // A connection of its own: the shared one (DBusConnection.Session) connects by
                // itself, and those can't own a name or serve an object.
                var own = new DBusConnection(DBusAddress.Session!);
                await own.ConnectAsync();
                connection = own;
            }
            if (!handlerAdded)
            {
                connection.AddMethodHandler(new Handler(this));
                handlerAdded = true;
            }
            await connection.RequestNameAsync(BusName, RequestNameOptions.Default);
        });
        Log.Info("the phone is playing: the PC's media controls are its now");
    }

    private void LetGo()
    {
        release.Stop();
        if (!claimed) return;
        claimed = false;
        shownKey = null;
        shown = shown with { Status = "Stopped", Playing = false, Metadata = [] };
        OnBus(async () =>
        {
            if (connection != null) await connection.ReleaseNameAsync(BusName);
        });
        Log.Info("the PC's media controls are its own again");
    }

    private void OnBus(Func<Task> work)
    {
        busWork = busWork.ContinueWith(async _ =>
        {
            try
            {
                await work();
            }
            catch (Exception e)
            {
                Log.Error($"media: no session bus for the media controls ({e.GetType().Name}: {e.Message})");
            }
        }, TaskScheduler.Default).Unwrap();
    }

    private void Signal<T>(Func<DBusConnection, T, MessageBuffer> message, T value)
    {
        if (connection == null || !claimed) return;
        try
        {
            connection.TrySendMessage(message(connection, value));
        }
        catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or DBusConnectionException)
        {
            // Not connected yet (the claim is underway): the player is read whole once it's there.
        }
    }

    private static MessageBuffer PropertiesChangedMessage(DBusConnection connection, Dictionary<string, VariantValue> changed)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteSignalHeader(null, ObjectPath, PropertiesInterface, "PropertiesChanged", "sa{sv}as");
        writer.WriteString(PlayerInterface);
        writer.WriteDictionary(changed);
        writer.WriteArray(Array.Empty<string>());
        return writer.CreateMessage();
    }

    private static MessageBuffer SeekedMessage(DBusConnection connection, long position)
    {
        using var writer = connection.GetMessageWriter();
        writer.WriteSignalHeader(null, ObjectPath, PlayerInterface, "Seeked", "x");
        writer.WriteInt64(position);
        return writer.CreateMessage();
    }

    // From the bus's thread: the engine is on the UI thread.
    private void OnButton(string action) => queue.Post(() =>
    {
        if (!claimed) return;
        Log.Info($"media: {action} from the desktop's media controls");
        EngineHost.Command("media", new { @do = action });
    });

    private void OnSeek(double seconds) => queue.Post(() =>
    {
        if (!claimed) return;
        EngineHost.Command("media", new { @do = "seek", position = seconds });
    });

    private Dictionary<string, VariantValue> Properties(string @interface)
    {
        var s = shown;
        if (@interface == RootInterface)
        {
            var properties = new Dictionary<string, VariantValue>
            {
                ["CanQuit"] = false,
                ["CanRaise"] = false,
                ["HasTrackList"] = false,
                ["Identity"] = "Nearside",
                ["SupportedUriSchemes"] = VariantValue.Array(Array.Empty<string>()),
                ["SupportedMimeTypes"] = VariantValue.Array(Array.Empty<string>()),
            };
            // Its icon and name in Plasma, when Nearside's desktop entry is there (PhoneAppShortcuts).
            if (PhoneAppShortcuts.DesktopEntryInstalled) properties["DesktopEntry"] = PhoneAppShortcuts.DesktopEntryId;
            return properties;
        }
        if (@interface == PlayerInterface)
        {
            return new Dictionary<string, VariantValue>
            {
                ["PlaybackStatus"] = s.Status,
                ["Rate"] = 1.0,
                ["MinimumRate"] = 1.0,
                ["MaximumRate"] = 1.0,
                ["Metadata"] = new Dict<string, VariantValue>(s.Metadata),
                ["Position"] = s.PositionNow,
                ["CanGoNext"] = s.CanNext,
                ["CanGoPrevious"] = s.CanPrevious,
                ["CanPlay"] = true,
                ["CanPause"] = true,
                ["CanSeek"] = s.CanSeek,
                ["CanControl"] = true,
            };
        }
        return [];
    }

    /// The player's object (/org/mpris/MediaPlayer2): its two interfaces' methods and properties.
    private sealed class Handler(SystemMedia media) : IPathMethodHandler
    {
        private static readonly ReadOnlyMemory<byte>[] Introspection =
        [
            Encoding.UTF8.GetBytes("""
                <interface name="org.mpris.MediaPlayer2">
                  <method name="Raise"/><method name="Quit"/>
                  <property name="CanQuit" type="b" access="read"/><property name="CanRaise" type="b" access="read"/>
                  <property name="HasTrackList" type="b" access="read"/><property name="Identity" type="s" access="read"/>
                  <property name="DesktopEntry" type="s" access="read"/>
                  <property name="SupportedUriSchemes" type="as" access="read"/><property name="SupportedMimeTypes" type="as" access="read"/>
                </interface>
                """),
            Encoding.UTF8.GetBytes("""
                <interface name="org.mpris.MediaPlayer2.Player">
                  <method name="Next"/><method name="Previous"/><method name="Pause"/><method name="PlayPause"/>
                  <method name="Stop"/><method name="Play"/>
                  <method name="Seek"><arg direction="in" name="Offset" type="x"/></method>
                  <method name="SetPosition"><arg direction="in" name="TrackId" type="o"/><arg direction="in" name="Position" type="x"/></method>
                  <method name="OpenUri"><arg direction="in" name="Uri" type="s"/></method>
                  <signal name="Seeked"><arg name="Position" type="x"/></signal>
                  <property name="PlaybackStatus" type="s" access="read"/><property name="Rate" type="d" access="readwrite"/>
                  <property name="Metadata" type="a{sv}" access="read"/><property name="Position" type="x" access="read"><annotation name="org.freedesktop.DBus.Property.EmitsChangedSignal" value="false"/></property>
                  <property name="MinimumRate" type="d" access="read"/><property name="MaximumRate" type="d" access="read"/>
                  <property name="CanGoNext" type="b" access="read"/><property name="CanGoPrevious" type="b" access="read"/>
                  <property name="CanPlay" type="b" access="read"/><property name="CanPause" type="b" access="read"/>
                  <property name="CanSeek" type="b" access="read"/><property name="CanControl" type="b" access="read"/>
                </interface>
                """),
        ];

        public string Path => ObjectPath;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            if (context.IsDBusIntrospectRequest)
            {
                context.ReplyIntrospectXml(Introspection, ReadOnlySpan<string>.Empty);
                return ValueTask.CompletedTask;
            }
            var request = context.Request;
            var @interface = request.InterfaceAsString ?? "";
            var member = request.MemberAsString ?? "";
            if (@interface == PropertiesInterface)
            {
                var reader = request.GetBodyReader();
                var of = reader.ReadString();
                var properties = media.Properties(of);
                if (member == "GetAll")
                {
                    using var writer = context.CreateReplyWriter("a{sv}");
                    writer.WriteDictionary(properties);
                    context.Reply(writer.CreateMessage());
                }
                else if (member == "Get" && properties.TryGetValue(reader.ReadString(), out var value))
                {
                    using var writer = context.CreateReplyWriter("v");
                    writer.WriteVariant(value);
                    context.Reply(writer.CreateMessage());
                }
                else if (member == "Set")
                {
                    context.ReplyError("org.freedesktop.DBus.Error.PropertyReadOnly", "Nearside's player can't be changed this way");
                }
                else
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", "No such property");
                }
                return ValueTask.CompletedTask;
            }
            if (@interface is RootInterface or "" && member is "Raise" or "Quit")
            {
                // Nothing to raise (the phone plays it), and quitting is Nearside's own menu's.
            }
            else if (@interface is PlayerInterface or "")
            {
                // As Windows' buttons: play, pause, next, prev; Play/Pause toggles by what it shows.
                switch (member)
                {
                    case "Play": media.OnButton("play"); break;
                    case "Pause": media.OnButton("pause"); break;
                    case "Stop": media.OnButton("pause"); break;
                    case "PlayPause": media.OnButton(media.shown.Playing ? "pause" : "play"); break;
                    case "Next": media.OnButton("next"); break;
                    case "Previous": media.OnButton("prev"); break;
                    case "Seek":
                        if (media.shown.CanSeek) media.OnSeek(Math.Max(0, media.shown.PositionNow + request.GetBodyReader().ReadInt64()) / 1_000_000.0);
                        break;
                    case "SetPosition":
                        var body = request.GetBodyReader();
                        var trackId = body.ReadObjectPathAsString();
                        var position = body.ReadInt64();
                        // Only for the track shown (MPRIS: a stale id is ignored).
                        if (media.shown.CanSeek && media.shown.Metadata.TryGetValue("mpris:trackid", out var id) && id.GetObjectPath().ToString() == trackId && position >= 0)
                        {
                            media.OnSeek(position / 1_000_000.0);
                        }
                        break;
                    case "OpenUri": break;
                    default:
                        context.ReplyUnknownMethodError();
                        return ValueTask.CompletedTask;
                }
            }
            else
            {
                context.ReplyUnknownMethodError();
                return ValueTask.CompletedTask;
            }
            if (!context.NoReplyExpected)
            {
                using var writer = context.CreateReplyWriter(null);
                context.Reply(writer.CreateMessage());
            }
            return ValueTask.CompletedTask;
        }
    }
}
