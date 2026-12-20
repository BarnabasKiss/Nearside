using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Nearside.Engine;

namespace Nearside.Video;

/// Where a session's video goes: a window, or the virtual camera.
public interface IVideoSink : IDisposable
{
    bool Configure(int codec, ReadOnlySpan<byte> parameterSets, uint gen);
    void Decode(ReadOnlySpan<byte> annexB, uint gen, long pts, long received);
    void Invalidate();
}

/// A phone window's video: decoded, drawn, and each frame reported back to the session.
/// Linux: frames come back to memory and their planes are drawn with OpenGL (VideoView.ShowFrame);
/// without OpenGL, or for a format the shader doesn't take, they're converted to BGRA first.
public sealed unsafe class PhoneStream : IVideoSink
{
    private readonly long id;
    private readonly VideoView view;
    private readonly Decoder decoder = new();
    /// Settings → Phone apps → Motion: smooth (paced by arrival times) or responsive (at once).
    private readonly Smoother? smoother;

    /// Linux: `report` false for --video-test (no session to report frames to).
    public PhoneStream(long id, VideoView view, bool report = true)
    {
        this.id = id;
        this.view = view;
        this.report = report;
        // Linux: --video-test (no report) measures decoding as fed, unpaced.
        if (AppSettings.Smooth && report) smoother = new Smoother((data, gen, pts, received) => DecodeNow(data, gen, pts, received));
    }
    private readonly bool report;
    private readonly object counts = new();
    private int frames;
    private long decodeTicks, drawTicks;

    /// Frames shown and their average decode and draw times (ms) since the last call.
    /// Linux: "draw" is handing the frame to the view (or converting it, without OpenGL); the
    /// view's own upload and drawing time is in VideoView.TakeStats.
    public (int Frames, double DecodeMs, double DrawMs) TakeStats()
    {
        lock (counts)
        {
            double Ms(long ticks) => frames > 0 ? ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / frames : 0;
            var result = (frames, Ms(decodeTicks), Ms(drawTicks));
            frames = 0;
            decodeTicks = drawTicks = 0;
            return result;
        }
    }

    public bool Configure(int codec, ReadOnlySpan<byte> parameterSets, uint gen) => decoder.Configure(codec, parameterSets, gen);

    public void Decode(ReadOnlySpan<byte> annexB, uint gen, long pts, long received)
    {
        if (smoother != null) smoother.Add(annexB, gen, pts, received);
        else DecodeNow(annexB, gen, pts, received);
    }

    private void DecodeNow(ReadOnlySpan<byte> annexB, uint gen, long pts, long received)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        long drawing = 0;
        var shown = 0;
        decoder.DecodeFrames(annexB, gen, pts, f =>
        {
            var frame = (AVFrame*)f;
            var drawStart = System.Diagnostics.Stopwatch.GetTimestamp();
            bool black;
            if (view.ShowFrame(frame))
            {
                black = view.LastBlack;
            }
            else if (decoder.Convert(frame) is { } picture)
            {
                view.Show(picture);
                black = picture.IsBlack();
            }
            else return;
            drawing += System.Diagnostics.Stopwatch.GetTimestamp() - drawStart;
            shown++;
            if (report) Native.SessionFrame(id, gen, pts, received, black ? 1 : 0);
        });
        lock (counts)
        {
            frames += shown;
            decodeTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started - drawing;
            drawTicks += drawing;
        }
    }

    public void Invalidate() => decoder.Invalidate();

    public void Dispose()
    {
        smoother?.Dispose();
        decoder.Dispose();
    }
}

/// Hands each session's video (from the engine's reading threads) to its window's stream.
public static unsafe class VideoRouter
{
    private static readonly ConcurrentDictionary<long, IVideoSink> Streams = new();
    private static long lastId;

    public static void Install()
    {
        Decoder.Load();
        // Linux: FFmpeg is the system's; without it no video reaches the app (logged once).
        if (!Decoder.Available()) return;
        Native.SetVideo(&OnVideo);
    }

    public static long NextId() => Interlocked.Increment(ref lastId);

    public static void Add(long id, IVideoSink stream) => Streams[id] = stream;

    public static PhoneStream? Get(long id) => Get<PhoneStream>(id);

    public static T? Get<T>(long id) where T : class => Streams.TryGetValue(id, out var stream) ? stream as T : null;

    public static void Remove(long id)
    {
        if (Streams.TryRemove(id, out var stream)) stream.Dispose();
    }

    [UnmanagedCallersOnly]
    private static int OnVideo(long session, int kind, int codec, byte* data, int length, uint gen, long pts, long received)
    {
        try
        {
            if (!Streams.TryGetValue(session, out var stream)) return 0;
            var bytes = new ReadOnlySpan<byte>(data, length);
            switch (kind)
            {
                case 0: return stream.Configure(codec, bytes, gen) ? 1 : 0;
                case 1: stream.Decode(bytes, gen, pts, received); return 1;
                case 2: stream.Invalidate(); return 1;
            }
        }
        catch (Exception e)
        {
            Log.Error($"video: {e.GetType().Name}: {e.Message}"); // never into the engine's thread
        }
        return 0;
    }
}
