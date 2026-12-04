using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Nearside.Engine;

namespace Nearside.Audio;

/// Opus packets → interleaved float samples, with FFmpeg's own Opus decoder.
public sealed unsafe class OpusDecoder : IDisposable
{
    private AVCodecContext* context;
    private AVPacket* packet = ffmpeg.av_packet_alloc();
    private AVFrame* frame = ffmpeg.av_frame_alloc();
    public int Channels { get; }

    public OpusDecoder(int sampleRate, int channels)
    {
        Channels = channels;
        var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_OPUS);
        if (codec == null) return;
        var c = ffmpeg.avcodec_alloc_context3(codec);
        c->sample_rate = sampleRate;
        ffmpeg.av_channel_layout_default(&c->ch_layout, channels);
        if (ffmpeg.avcodec_open2(c, codec, null) != 0)
        {
            ffmpeg.avcodec_free_context(&c);
            return;
        }
        context = c;
    }

    /// Samples written to `output` (frames × channels), or 0.
    public int Decode(ReadOnlySpan<byte> opus, Span<float> output)
    {
        if (context == null || opus.IsEmpty || ffmpeg.av_new_packet(packet, opus.Length) != 0) return 0;
        opus.CopyTo(new Span<byte>(packet->data, opus.Length));
        var sent = ffmpeg.avcodec_send_packet(context, packet);
        ffmpeg.av_packet_unref(packet);
        if (sent != 0) return 0;
        var written = 0;
        while (ffmpeg.avcodec_receive_frame(context, frame) == 0)
        {
            var frames = Math.Min(frame->nb_samples, (output.Length - written) / Channels);
            var planar = (AVSampleFormat)frame->format == AVSampleFormat.AV_SAMPLE_FMT_FLTP;
            for (var i = 0; i < frames; i++)
            {
                for (var ch = 0; ch < Channels; ch++)
                {
                    output[written + i * Channels + ch] = planar
                        ? ((float*)frame->extended_data[ch])[i]
                        : ((float*)frame->extended_data[0])[i * Channels + ch];
                }
            }
            written += frames * Channels;
            ffmpeg.av_frame_unref(frame);
        }
        return written;
    }

    public void Dispose()
    {
        if (context != null)
        {
            var c = context;
            ffmpeg.avcodec_free_context(&c);
            context = null;
        }
        var p = packet;
        ffmpeg.av_packet_free(&p);
        var f = frame;
        ffmpeg.av_frame_free(&f);
    }
}

/// A window's sound playing on this PC's default output: the output pulls from the engine's
/// jitter buffer (nearside_audio_read), which the decoded packets fill.
/// Linux: PulseAudio's simple API (PipeWire's pipewire-pulse on Fedora) instead of WASAPI. A
/// thread of its own reads 10 ms at a time and writes it; the write waits while the server holds
/// ~30 ms (as WASAPI's 30 ms latency), which paces the thread.
public sealed unsafe class WindowSound : IDisposable
{
    /// Where the samples come from: (out, frames, channels). The engine's jitter buffer, unless a
    /// test hands its own.
    public delegate void Source(float* output, int frames, int channels);

    private const int LatencyMs = 30, ChunkMs = 10;
    private readonly long session;
    private readonly OpusDecoder decoder;
    private readonly object decoding = new();
    private readonly int sampleRate, channels;
    private readonly Source source;
    private readonly Thread? thread;
    private volatile bool playing = true;

    public WindowSound(long session, int sampleRate, int channels, Source? source = null)
    {
        this.session = session;
        this.sampleRate = sampleRate;
        this.channels = channels;
        this.source = source ?? ((output, frames, count) => Native.AudioRead(this.session, output, frames, count));
        decoder = new OpusDecoder(sampleRate, channels);
        var output = Pulse.Open(Pulse.Playback, "Phone sound", Pulse.Float32LE, sampleRate, channels, LatencyMs, ChunkMs);
        if (output == 0)
        {
            Log.Error("sound: no output");
            return;
        }
        thread = new Thread(() => Play(output)) { IsBackground = true, Name = "Sound", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        Log.Info($"sound: {sampleRate} Hz, {channels} channels, playing");
    }

    public int Decode(ReadOnlySpan<byte> opus, Span<float> into)
    {
        lock (decoding) return decoder.Decode(opus, into);
    }

    /// The output's thread: the next stretch of sound, again and again, until stopped.
    private void Play(nint output)
    {
        var frames = sampleRate * ChunkMs / 1000;
        var buffer = new float[frames * channels];
        try
        {
            fixed (float* samples = buffer)
            {
                while (playing)
                {
                    source(samples, frames, channels);
                    if (Pulse.pa_simple_write(output, samples, (nuint)(buffer.Length * sizeof(float)), out var error) < 0)
                    {
                        Log.Error($"sound: the output stopped ({Pulse.Error(error)})");
                        break;
                    }
                }
            }
        }
        finally
        {
            Pulse.pa_simple_free(output);
        }
    }

    public void Dispose()
    {
        playing = false;
        thread?.Join(500);
        lock (decoding) decoder.Dispose();
    }
}

/// Hands each session's sound (from the engine's threads) to its WindowSound.
public static unsafe class SoundRouter
{
    private static readonly ConcurrentDictionary<long, WindowSound> Sounds = new();

    public static void Install() => Native.SetAudio(&OnAudio);

    [UnmanagedCallersOnly]
    private static int OnAudio(long session, int kind, byte* data, int length, int sampleRate, int channels, float* output, int capacity)
    {
        try
        {
            switch (kind)
            {
                case 0:
                    if (Sounds.TryRemove(session, out var old)) old.Dispose();
                    Sounds[session] = new WindowSound(session, sampleRate, channels);
                    return 1;
                case 1:
                    return Sounds.TryGetValue(session, out var sound)
                        ? sound.Decode(new ReadOnlySpan<byte>(data, length), new Span<float>(output, capacity))
                        : 0;
                case 3:
                    if (Sounds.TryRemove(session, out var stopped)) stopped.Dispose();
                    return 1;
            }
        }
        catch (Exception e)
        {
            Log.Error($"sound: {e.GetType().Name}: {e.Message}");
        }
        return 0;
    }
}

/// Linux only: PulseAudio's simple API (libpulse-simple.so.0), which PipeWire serves too. Blocking
/// reads and writes on a stream of one format, enough for the phone's sound and this PC's mic.
internal static unsafe partial class Pulse
{
    private const string Library = "libpulse-simple.so.0";
    public const int Playback = 1, Record = 2; // pa_stream_direction_t
    public const int S16LE = 3, Float32LE = 5; // pa_sample_format_t

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr
    {
        public uint MaxLength, TargetLength, PreBuffer, MinRequest, FragmentSize;
    }

    /// A stream named Nearside / `name`; `latencyMs` of buffer and `chunkMs` pieces (playback: the
    /// server's target and minimum request; recording: its fragment). 0 if it couldn't be opened.
    public static nint Open(int direction, string name, int format, int rate, int channels, int latencyMs, int chunkMs)
    {
        var spec = new SampleSpec { Format = format, Rate = (uint)rate, Channels = (byte)channels };
        var bytesPerMs = rate / 1000 * channels * (format == S16LE ? 2 : 4);
        var attr = new BufferAttr { MaxLength = uint.MaxValue, TargetLength = uint.MaxValue, PreBuffer = uint.MaxValue, MinRequest = uint.MaxValue, FragmentSize = uint.MaxValue };
        if (direction == Playback)
        {
            attr.TargetLength = (uint)(bytesPerMs * latencyMs);
            attr.MinRequest = (uint)(bytesPerMs * chunkMs);
        }
        else attr.FragmentSize = (uint)(bytesPerMs * chunkMs);
        try
        {
            var stream = pa_simple_new(null, "Nearside", direction, null, name, &spec, null, &attr, out var error);
            if (stream == 0) Log.Error($"pulse: {name} couldn't open ({Error(error)})");
            return stream;
        }
        catch (DllNotFoundException)
        {
            Log.Error($"pulse: no {Library} (install pulseaudio-libs, which PipeWire's pipewire-pulse serves)");
            return 0;
        }
    }

    public static string Error(int error)
    {
        try
        {
            return Marshal.PtrToStringUTF8(pa_strerror(error)) ?? error.ToString();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return error.ToString();
        }
    }

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint pa_simple_new(string? server, string name, int direction, string? device, string streamName,
        SampleSpec* spec, void* channelMap, BufferAttr* attributes, out int error);

    [LibraryImport(Library)]
    public static partial int pa_simple_write(nint stream, void* data, nuint bytes, out int error);

    [LibraryImport(Library)]
    public static partial int pa_simple_read(nint stream, void* data, nuint bytes, out int error);

    [LibraryImport(Library)]
    public static partial void pa_simple_free(nint stream);

    /// pa_strerror lives in libpulse, which libpulse-simple loads.
    [LibraryImport("libpulse.so.0")]
    private static partial nint pa_strerror(int error);
}
