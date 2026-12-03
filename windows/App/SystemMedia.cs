using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Nearside.Engine;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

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
internal sealed class SystemMedia
{
    private readonly DispatcherQueue queue;
    private readonly DispatcherTimer release = new() { Interval = TimeSpan.FromMinutes(1) };
    private MediaPlayer? player;
    private SystemMediaTransportControls? controls;
    private bool claimed;
    private string? shownKey;

    public SystemMedia(DispatcherQueue queue)
    {
        this.queue = queue;
        release.Tick += (_, _) => LetGo();
        EngineHost.Changed += Update;
        Update(EngineHost.Current);
    }

    private void Update(Snapshot s)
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
        var c = controls!;
        c.PlaybackStatus = now.Playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        c.IsPreviousEnabled = now.Can.Contains("prev");
        c.IsNextEnabled = now.Can.Contains("next");
        var key = $"{now.Title}\n{now.Artist}\n{now.ArtId}";
        if (key != shownKey)
        {
            shownKey = key;
            var display = c.DisplayUpdater;
            display.Type = MediaPlaybackType.Music;
            display.MusicProperties.Title = now.Title;
            display.MusicProperties.Artist = now.Artist.Length > 0 ? now.Artist : now.App;
            display.Thumbnail = MediaArt.For(now.ArtId) is { } jpeg ? Thumbnail(jpeg) : null;
            display.Update();
        }
        if (now.Duration > 0)
        {
            c.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                EndTime = TimeSpan.FromSeconds(now.Duration),
                MaxSeekTime = TimeSpan.FromSeconds(now.Can.Contains("seek") ? now.Duration : 0),
                Position = TimeSpan.FromSeconds(Math.Min(now.Position, now.Duration)),
            });
        }
    }

    private static RandomAccessStreamReference Thumbnail(byte[] jpeg)
    {
        var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(jpeg);
            writer.StoreAsync().AsTask().Wait();
            writer.DetachStream();
        }
        stream.Seek(0);
        return RandomAccessStreamReference.CreateFromStream(stream);
    }

    private void Claim()
    {
        // A player that never plays, only for its transport controls (a desktop app's way to them).
        player ??= new MediaPlayer();
        player.CommandManager.IsEnabled = false;
        controls = player.SystemMediaTransportControls;
        controls.IsEnabled = true;
        controls.IsPlayEnabled = controls.IsPauseEnabled = true;
        controls.ButtonPressed += OnButton;
        controls.PlaybackPositionChangeRequested += OnSeek;
        claimed = true;
        Log.Info("the phone is playing: the PC's media controls are its now");
    }

    private void LetGo()
    {
        release.Stop();
        if (!claimed || controls == null) return;
        claimed = false;
        shownKey = null;
        controls.ButtonPressed -= OnButton;
        controls.PlaybackPositionChangeRequested -= OnSeek;
        controls.DisplayUpdater.ClearAll();
        controls.DisplayUpdater.Update();
        controls.PlaybackStatus = MediaPlaybackStatus.Closed;
        controls.IsEnabled = false;
        Log.Info("the PC's media controls are its own again");
    }

    // From the system's thread: the engine is on the UI thread.
    private void OnButton(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs e)
    {
        var action = e.Button switch
        {
            SystemMediaTransportControlsButton.Play => "play",
            SystemMediaTransportControlsButton.Pause => "pause",
            SystemMediaTransportControlsButton.Next => "next",
            SystemMediaTransportControlsButton.Previous => "prev",
            _ => null,
        };
        if (action != null) queue.TryEnqueue(() => EngineHost.Command("media", new { @do = action }));
    }

    private void OnSeek(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs e)
    {
        var seconds = e.RequestedPlaybackPosition.TotalSeconds;
        queue.TryEnqueue(() => EngineHost.Command("media", new { @do = "seek", position = seconds }));
    }
}
