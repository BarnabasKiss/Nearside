using System.Diagnostics;
using Avalonia.Threading;
using FFmpeg.AutoGen;
using Nearside.Audio;
using Nearside.Video;

namespace Nearside;

/// Linux only, hidden: checks of the video and sound paths with no phone behind them.
///   --video-test <file.h264> [seconds]: an H.264 Annex B file through Decoder and VideoView in a
///     phone window, at 60 frames a second (as a session sends them), logging each second's frame
///     rate and decode/draw times, then quits. NEARSIDE_SOFTWARE_DECODE=1 skips the graphics
///     card; NEARSIDE_VIDEO_BITMAP=1 draws without OpenGL.
///   --sound-test <file.ogg>: an Ogg Opus file's packets through WindowSound's decoder and its
///     PulseAudio output (at most 2 s), then quits.
internal static class DevTests
{
    /// True if `line` asked for a test (it's running; the app quits when it's done).
    public static bool Run(string[] line)
    {
        string? Value(string flag) => Array.IndexOf(line, flag) is var i and >= 0 && i + 1 < line.Length ? line[i + 1] : null;
        if (Value("--video-test") is { } video)
        {
            var seconds = int.TryParse(Value(video), out var s) ? s : 10;
            VideoTest(video, seconds);
            return true;
        }
        if (Value("--sound-test") is { } sound)
        {
            new Thread(() => SoundTest(sound)) { IsBackground = true, Name = "Sound test" }.Start();
            return true;
        }
        return false;
    }

    private static void Quit(int code)
    {
        Log.Info("test: done");
        Environment.Exit(code);
    }

    private static unsafe void VideoTest(string file, int seconds)
    {
        Decoder.Load();
        if (!Decoder.Available()) Quit(1);
        var (config, frames) = AccessUnits(File.ReadAllBytes(file));
        Log.Info($"video test: {Path.GetFileName(file)}, {frames.Count} frames");
        var window = PhoneWindow.ShowTest("Video test");
        var stream = new PhoneStream(window.Id, window.View, report: false);
        VideoRouter.Add(window.Id, stream);
        if (!stream.Configure(Decoder.H264, config, 1)) Quit(1);

        var stats = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var totals = new List<(int Fps, double Decode, double Draw)>();
        stats.Tick += (_, _) =>
        {
            var decoded = stream.TakeStats();
            var drawn = window.View.TakeStats();
            Log.Info($"video test: {decoded.Frames} decoded, {drawn.Drawn} drawn/s, {decoded.DecodeMs:0.00} ms to decode, "
                + $"{decoded.DrawMs:0.00} ms to hand over, {drawn.DrawMs:0.00} ms to draw, {drawn.Dropped} not drawn");
            totals.Add((drawn.Drawn, decoded.DecodeMs, drawn.DrawMs));
        };
        stats.Start();

        new Thread(() =>
        {
            Thread.Sleep(500); // the window's first layout
            var clock = Stopwatch.StartNew();
            var period = Stopwatch.Frequency / 60;
            var end = Stopwatch.Frequency * seconds;
            for (long n = 0; clock.ElapsedTicks < end; n++)
            {
                var frame = frames[(int)(n % frames.Count)];
                stream.Decode(frame, 1, n * 1_000_000 / 60, 0);
                var next = (n + 1) * period;
                while (clock.ElapsedTicks < next) Thread.Sleep(TimeSpan.FromTicks(Math.Max(0, (next - clock.ElapsedTicks) * TimeSpan.TicksPerSecond / Stopwatch.Frequency)));
            }
            Dispatcher.UIThread.Post(() =>
            {
                stats.Stop();
                var steady = totals.Skip(1).ToList(); // the first second has the window opening
                if (steady.Count > 0)
                {
                    Log.Info($"video test: average {steady.Average(t => t.Fps):0.0} fps drawn, {steady.Average(t => t.Decode):0.00} ms to decode, "
                        + $"{steady.Average(t => t.Draw):0.00} ms to draw");
                }
                Quit(0);
            });
        }) { IsBackground = true, Name = "Video test" }.Start();
    }

    /// Splits an H.264 Annex B stream into its parameter sets (SPS, PPS) and access units (each
    /// frame's NAL units, start codes kept: what a session hands to Decode).
    private static (byte[] Config, List<byte[]> Frames) AccessUnits(byte[] data)
    {
        var starts = new List<(int Start, int Payload)>();
        for (var i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                starts.Add((i > 0 && data[i - 1] == 0 ? i - 1 : i, i + 3));
                i += 2;
            }
        }
        var config = new List<byte>();
        var frames = new List<byte[]>();
        var current = new List<byte>();
        var hasSlice = false;
        for (var k = 0; k < starts.Count; k++)
        {
            var end = k + 1 < starts.Count ? starts[k + 1].Start : data.Length;
            var nal = data.AsSpan(starts[k].Start, end - starts[k].Start);
            var type = data[starts[k].Payload] & 0x1F;
            if (type is 7 or 8)
            {
                if (frames.Count == 0 && !hasSlice) config.AddRange(nal.ToArray());
                continue;
            }
            // A slice whose first_mb_in_slice is 0 (its first bit set) starts a new picture; so do
            // the units that come before a picture (AUD, SEI).
            var startsPicture = type is 1 or 5 && (data[starts[k].Payload + 1] & 0x80) != 0 || type is 6 or 9;
            if (startsPicture && hasSlice)
            {
                frames.Add([.. current]);
                current.Clear();
                hasSlice = false;
            }
            current.AddRange(nal.ToArray());
            if (type is 1 or 5) hasSlice = true;
        }
        if (hasSlice) frames.Add([.. current]);
        return ([.. config], frames);
    }

    private static unsafe void SoundTest(string file)
    {
        Decoder.Load();
        if (!Decoder.Available()) Quit(1);
        // The file's Opus packets, as the phone sends them.
        var packets = new List<byte[]>();
        int rate = 48_000, channels = 2;
        AVFormatContext* format = null;
        if (ffmpeg.avformat_open_input(&format, file, null, null) != 0 || ffmpeg.avformat_find_stream_info(format, null) < 0)
        {
            Log.Error("sound test: can't read the file");
            Quit(1);
        }
        var index = ffmpeg.av_find_best_stream(format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
        if (index >= 0)
        {
            channels = format->streams[index]->codecpar->ch_layout.nb_channels;
            var packet = ffmpeg.av_packet_alloc();
            while (ffmpeg.av_read_frame(format, packet) == 0)
            {
                if (packet->stream_index == index) packets.Add(new ReadOnlySpan<byte>(packet->data, packet->size).ToArray());
                ffmpeg.av_packet_unref(packet);
            }
            ffmpeg.av_packet_free(&packet);
        }
        ffmpeg.avformat_close_input(&format);
        Log.Info($"sound test: {packets.Count} Opus packets, {channels} channels");

        // Decoded ahead into a buffer that the output's thread reads from (the engine's jitter
        // buffer, in a session); silence once it's used up.
        var samples = new float[rate * channels * 2];
        int filled = 0, read = 0;
        var gate = new object();
        var started = Stopwatch.StartNew();
        long firstOut = -1;
        var sound = new WindowSound(0, rate, channels, (output, frames, count) =>
        {
            lock (gate)
            {
                var n = Math.Min(frames * count, filled - read);
                if (n > 0 && firstOut < 0) firstOut = started.ElapsedMilliseconds;
                for (var i = 0; i < frames * count; i++) output[i] = i < n ? samples[read + i] : 0;
                read += Math.Max(0, n);
            }
        });
        var decodeTime = Stopwatch.StartNew();
        var piece = new float[rate / 10 * channels];
        foreach (var packet in packets)
        {
            var written = sound.Decode(packet, piece);
            lock (gate)
            {
                written = Math.Min(written, samples.Length - filled);
                piece.AsSpan(0, written).CopyTo(samples.AsSpan(filled));
                filled += written;
            }
        }
        Log.Info($"sound test: decoded {filled / channels * 1000.0 / rate:0} ms of sound in {decodeTime.Elapsed.TotalMilliseconds:0.0} ms");
        // Plays until it's used up (at most 2 s), then a little more for the output to drain.
        while (started.ElapsedMilliseconds < 2000)
        {
            lock (gate) if (read >= filled) break;
            Thread.Sleep(10);
        }
        Log.Info($"sound test: played {read / channels * 1000.0 / rate:0} ms; first samples taken {firstOut} ms after opening the output");
        Thread.Sleep(60);
        sound.Dispose();
        Quit(0);
    }
}
