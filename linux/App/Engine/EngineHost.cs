using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;

namespace Nearside.Engine;

/// Runs the engine on the UI thread (its main thread) and hands its snapshots and events to the
/// interface. The engine's queued work runs when its wake handle is signalled; its timers run on a
/// short tick.
/// On Linux the wake handle is libdispatch's main-queue eventfd: a background thread waits for it
/// to be readable, then the UI thread drains the main queue and pumps (see Arm).
public static unsafe partial class EngineHost
{
    /// The engine's latest state; Changed fires with each new one.
    public static Snapshot Current { get; private set; } = new();
    public static event Action<Snapshot>? Changed;
    /// Every other event: (name, the whole JSON object).
    public static event Action<string, JsonElement>? Event;

    private static Dispatcher? queue;
    private static int wake = -1;
    private static DispatcherTimer? ticker;
    private static int wakes;
    private static string lastState = "";

    /// Sample content instead of the engine (Nearside --demo), for screenshots: nothing personal.
    /// Showing sample content (--demo).
    public static bool IsDemo { get; private set; }

    public static void StartDemo(bool setup, bool muted = false, bool away = false, bool photos = false)
    {
        IsDemo = true;
        queue = Dispatcher.UIThread;
        Current = Demo.Snapshot(setup);
        if (photos) Current = Current with { Photos = Demo.Photos() };
        if (away) Current = Current with { State = "searching", InUseOn = "MacBook Pro", PhoneStatus = null };
        if (muted) Current = Current with { MutedIndefinitely = false, MutedUntil = DateTimeOffset.Now.AddHours(2).ToUnixTimeMilliseconds() };
        Changed?.Invoke(Current);
    }

    public static void Start(Dispatcher uiQueue, string? apkPath)
    {
        queue = uiQueue;
        Native.Start(apkPath, &OnEvent);
        // The engine's real state now, not the placeholder's "needsSetup": the first "changed"
        // event arrives later, and launch decides from this whether setup should open.
        Current = ReadSnapshot();
        var debug = Native.Debug();
        Log.Info($"engine thread: {Marshal.PtrToStringUTF8((nint)debug)}, UI thread {Environment.CurrentManagedThreadId}");
        Native.Free(debug);
        wake = Native.LinuxWakeFd();
        if (wake >= 0) Arm();
        else Log.Error("the engine has no wake fd: it only runs on the 100 ms tick");
        // Run-loop timers (the engine's reconnect and keepalive ticks) have no handle to wait on.
        ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (_, _) => PumpNow());
        ticker.Start();
        // How often the engine wakes the UI thread (it should be rare while nothing happens).
        var report = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Background, (_, _) =>
        {
            Log.Info($"engine wakes in the last minute: {wakes}");
            wakes = 0;
        });
        report.Start();
    }

    /// The main dispatch queue, then the run loop (nearside_pump only drains the queue on Windows).
    private static void PumpNow()
    {
        Native.LinuxDrain();
        Native.Pump();
    }

    /// Waits on the engine's wake fd on a thread of its own; each time it's readable, pumps on the
    /// UI thread and waits for that to finish before polling again (the drain clears the fd, so
    /// polling before it would spin).
    private static void Arm()
    {
        var thread = new Thread(() =>
        {
            using var drained = new AutoResetEvent(false);
            var burst = System.Diagnostics.Stopwatch.StartNew();
            var inBurst = 0;
            var warned = false;
            while (true)
            {
                var fd = new PollFd { Fd = wake, Events = PollIn };
                var ready = Poll(&fd, 1, -1);
                if (ready < 0)
                {
                    if (Marshal.GetLastPInvokeError() == EINTR) continue;
                    Log.Error($"engine wake fd: poll failed ({Marshal.GetLastPInvokeError()}); only the 100 ms tick runs it now");
                    return;
                }
                if ((fd.Revents & (PollErr | PollNval)) != 0)
                {
                    Log.Error("engine wake fd: closed; only the 100 ms tick runs it now");
                    return;
                }
                queue!.Post(() =>
                {
                    try
                    {
                        wakes++;
                        PumpNow();
                    }
                    finally
                    {
                        drained.Set();
                    }
                });
                drained.WaitOne();
                // A drain that doesn't clear the fd would make this a busy loop: slow it down.
                if (burst.ElapsedMilliseconds > 1000) { burst.Restart(); inBurst = 0; }
                if (++inBurst > 500)
                {
                    if (!warned) Log.Error("engine wake fd stays readable after draining: slowing down");
                    warned = true;
                    Thread.Sleep(10);
                }
            }
        }) { IsBackground = true, Name = "Engine wake" };
        thread.Start();
    }

    public static void Command(string name, object? fields = null)
    {
        if (IsDemo)
        {
            // The launcher's apps, made up; other commands do nothing.
            if (name == "listApps") queue?.Post(() => { foreach (var (e, json) in Demo.Apps()) Handle(json); });
            if (name == "photoFetch")
            {
                // As slow as pulling a photo from the phone over Wi-Fi.
                var fetched = Demo.PhotoFetched(fields);
                _ = Task.Delay(1500).ContinueWith(_ => queue?.Post(() => Handle(fetched)));
            }
            return;
        }
        var json = JsonSerializer.SerializeToNode(fields ?? new { })!.AsObject();
        json["c"] = name;
        Native.Command(json.ToJsonString());
    }

    /// From the engine, during a pump on the UI thread. Handled after the pump returns, so nothing
    /// here runs inside the engine's own call (and no exception can cross back into it).
    [UnmanagedCallersOnly]
    private static void OnEvent(byte* json)
    {
        var text = Marshal.PtrToStringUTF8((nint)json) ?? "{}";
        queue?.Post(() => Handle(text));
    }

    private static void Handle(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var name = doc.RootElement.GetProperty("e").GetString() ?? "";
        if (name == "log")
        {
            Log.Info($"engine {doc.RootElement.GetProperty("line").GetString()}");
            return;
        }
        if (name == "changed")
        {
            Current = ReadSnapshot();
            var state = $"{Current.State}{(Current.AppLinked ? ", phone app linked" : "")}";
            if (state != lastState) Log.Info($"engine: {lastState = state}");
            Changed?.Invoke(Current);
        }
        else
        {
            Event?.Invoke(name, doc.RootElement.Clone());
        }
    }

    private static Snapshot ReadSnapshot()
    {
        var p = Native.SnapshotJson();
        try
        {
            return JsonSerializer.Deserialize<Snapshot>(Marshal.PtrToStringUTF8((nint)p) ?? "{}", Snapshot.Json) ?? new();
        }
        finally
        {
            Native.Free(p);
        }
    }

    // poll(2), for the wake fd.
    private const short PollIn = 0x1, PollErr = 0x8, PollNval = 0x20;
    private const int EINTR = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(PollFd* fds, nuint count, int timeout);
}
