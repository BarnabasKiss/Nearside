using Avalonia.Threading;
using Nearside.Engine;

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
/// TODO(phase: audio): Linux: an MPRIS player (org.mpris.MediaPlayer2.Nearside on the session bus)
/// with the phone's title, artist and cover, whose Play/Pause/Next/Previous send the engine's
/// "media" command. Stub until then: nothing is claimed.
internal sealed class SystemMedia
{
    private readonly Dispatcher queue;

    public SystemMedia(Dispatcher queue)
    {
        this.queue = queue;
    }
}
