using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Nearside.Engine;

namespace Nearside.Audio;

/// This PC's default microphone, while a phone app records or a call is talked here: sent as 20 ms
/// chunks of 48 kHz mono 16-bit samples.
/// Linux: recorded through PulseAudio's simple API (PipeWire's pipewire-pulse), which converts
/// from the device's own format to exactly that, so there's no mixing or resampling here.
public sealed unsafe class MicCapture : IDisposable
{
    private const int Rate = 48_000, ChunkSamples = Rate / 50;
    private readonly long id;
    private readonly nint input;
    private readonly Thread thread;
    private volatile bool recording = true;

    /// Throws if there's no microphone (or no sound server).
    public MicCapture(long id)
    {
        this.id = id;
        input = Pulse.Open(Pulse.Record, "Microphone", Pulse.S16LE, Rate, 1, latencyMs: 20, chunkMs: 20);
        if (input == 0) throw new InvalidOperationException("no microphone");
        thread = new Thread(Pump) { IsBackground = true, Name = "Microphone", Priority = ThreadPriority.AboveNormal };
        thread.Start();
    }

    /// Reads each whole 20 ms chunk (the read waits for it) and sends it.
    private void Pump()
    {
        var chunk = new short[ChunkSamples];
        try
        {
            fixed (short* p = chunk)
            {
                while (recording)
                {
                    if (Pulse.pa_simple_read(input, p, ChunkSamples * sizeof(short), out var error) < 0)
                    {
                        Log.Error($"microphone: recording stopped ({Pulse.Error(error)})");
                        break;
                    }
                    if (recording) Native.MicChunk(id, p, ChunkSamples);
                }
            }
        }
        finally
        {
            Pulse.pa_simple_free(input);
        }
    }

    public void Dispose()
    {
        recording = false;
        thread.Join(500); // a read in progress ends within its 20 ms
    }
}

/// Starts and stops captures for the engine's microphones.
public static unsafe class MicRouter
{
    private static readonly ConcurrentDictionary<long, MicCapture> Captures = new();

    public static void Install() => Native.SetMic(&OnMic);

    [UnmanagedCallersOnly]
    private static int OnMic(long id, int kind)
    {
        try
        {
            if (kind == 0)
            {
                if (Captures.TryRemove(id, out var previous)) previous.Dispose();
                var capture = new MicCapture(id);
                Captures[id] = capture;
                Log.Info("microphone: on");
                return 1;
            }
            if (Captures.TryRemove(id, out var stopped))
            {
                stopped.Dispose();
                Log.Info("microphone: off");
            }
            return 1;
        }
        catch (Exception e)
        {
            Log.Error($"microphone: can't start ({e.GetType().Name})"); // the phone's microphone is used instead
            return 0;
        }
    }
}
