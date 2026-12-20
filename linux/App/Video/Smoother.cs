using System.Diagnostics;

namespace Nearside.Video;

/// Smooth motion, as the Mac's (FramePacer in core): frames reach this PC unevenly (Wi-Fi delivers
/// in bunches), but the phone captured them evenly, so each is decoded and shown at its capture
/// time plus one delay: as small as the recent spread of arrival times allows. The delay rises at
/// once when frames start arriving later and eases back down over a few seconds once they're
/// steady, and never exceeds 100 ms beyond the quickest arrival (a stall shows late rather than
/// delaying everything).
///
/// Frames wait compressed, in order, and one thread decodes each when it's due, so every frame is
/// still decoded (each depends on the last) and a late bunch plays out at its own pace.
internal sealed class Smoother : IDisposable
{
    private const double Coverage = 0.95, MaxDelay = 0.1, Window = 2;

    private readonly Action<byte[], uint, long, long> decode;
    private readonly Queue<(byte[] Data, uint Gen, long Pts, long Received, double Due)> waiting = new();
    private readonly List<(double At, double Transit)> transits = [];
    private double? offset;
    private bool closed;
    private readonly Thread thread;

    /// `decode`: (data, gen, pts µs, received µs), on this smoother's own thread.
    public Smoother(Action<byte[], uint, long, long> decode)
    {
        this.decode = decode;
        thread = new Thread(Run) { IsBackground = true, Name = "Nearside smooth video" };
        thread.Start();
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// A frame as it arrives (the session's reading thread).
    public void Add(ReadOnlySpan<byte> data, uint gen, long ptsMicros, long received)
    {
        var now = Now;
        var pts = ptsMicros / 1_000_000.0;
        lock (waiting)
        {
            var transit = now - pts;
            // The phone's clock jumped (a new session, a reboot): start over.
            if (transits.Count > 0 && Math.Abs(transit - transits[^1].Transit) > 5) { transits.Clear(); offset = null; }
            transits.Add((now, transit));
            transits.RemoveAll(t => t.At < now - Window);
            var target = Target();
            // Up at once (frames are arriving later than they're shown), down slowly.
            offset = offset is { } current && target < current ? current - (current - target) * 0.02 : target;
            waiting.Enqueue((data.ToArray(), gen, ptsMicros, received, Math.Max(pts + offset.Value, now)));
            Monitor.Pulse(waiting);
        }
    }

    private double Target()
    {
        var sorted = transits.Select(t => t.Transit).Order().ToList();
        var covered = sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * Coverage))];
        return Math.Min(covered, sorted[0] + MaxDelay);
    }

    private void Run()
    {
        while (true)
        {
            (byte[] Data, uint Gen, long Pts, long Received, double Due) next;
            lock (waiting)
            {
                while (!closed && waiting.Count == 0) Monitor.Wait(waiting);
                if (closed) return;
                var wait = waiting.Peek().Due - Now;
                if (wait > 0.001)
                {
                    Monitor.Wait(waiting, TimeSpan.FromSeconds(Math.Min(wait, 0.2)));
                    continue;
                }
                next = waiting.Dequeue();
            }
            try { decode(next.Data, next.Gen, next.Pts, next.Received); }
            catch (Exception e) { Log.Error($"smooth video: {e.Message}"); }
        }
    }

    public void Dispose()
    {
        lock (waiting)
        {
            closed = true;
            waiting.Clear();
            Monitor.Pulse(waiting);
        }
        if (Thread.CurrentThread != thread) thread.Join(1000);
    }
}
