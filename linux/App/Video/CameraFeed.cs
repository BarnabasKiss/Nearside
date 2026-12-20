using System.Runtime.InteropServices;
using Avalonia.Threading;
using FFmpeg.AutoGen;
using Nearside.Engine;

namespace Nearside.Video;

/// The phone's camera as "Nearside Camera" (NearsideCamera.dll, windows/Camera). The camera exists
/// while Nearside runs; when an app starts it, Windows' camera service (LocalService) loads the
/// DLL, which connects to this pipe: only then is the phone's camera turned on, and it's turned
/// off when the app stops. Frames go upright, cut to 16:9 and scaled to 1920x1080 NV12.
///
/// Linux: the camera is a v4l2loopback device labelled "Nearside Camera" (linux/modprobe: the
/// module's options and how to install them); Nearside is its producer. It opens the device,
/// sets 1920x1080 YUYV (what every Linux camera app takes; NV12 isn't), and writes one dark
/// picture, so the device shows itself to apps as a camera (exclusive_caps announces CAPTURE only
/// once a producer streams). An app using it is told by v4l2loopback's client-usage event
/// (V4L2_EVENT_PRI_CLIENT_USAGE, v4l2loopback 0.13 and later): its count is 1 from an app's
/// STREAMON until its STREAMOFF or close, so the phone's camera is on only while an app streams
/// (not while one merely lists cameras). The device is this user's (the video group's), so no
/// pipe and no checks of the other end.
public sealed unsafe partial class CameraFeed : IDisposable
{
    public const int Width = 1920, Height = 1080;
    /// Linux: YUYV, 2 bytes a pixel.
    private const int FrameBytes = Width * Height * 2;
    /// Linux: v4l2loopback's card_label (linux/modprobe/nearside-camera.conf).
    private const string Label = "Nearside Camera";
    private const string FrontKey = "WebcamFront";

    private readonly Dispatcher ui;
    private int device = -1;
    private Thread? server;
    private volatile bool running;
    private long sessionId;
    /// Linux: a dark picture (YUYV black), shown until the phone's pictures come, and while none do.
    private readonly byte[] dark = Dark();
    private long lastWrite;

    /// The phone's front camera (else the back one, the better one).
    public static bool Front
    {
        get => AppSettings.Get(FrontKey) == "1";
        set => AppSettings.Set(FrontKey, value ? "1" : "0");
    }

    /// --camera-test: a generated picture instead of the phone's camera (to test the camera
    /// itself without turning on the phone's), turned as a phone held upright would be.
    public bool TestPattern { get; init; }

    public CameraFeed(Dispatcher ui)
    {
        this.ui = ui;
        EngineHost.Event += OnEvent;
        Instance = this;
    }

    /// The app's camera, for Settings' switch.
    public static CameraFeed? Instance { get; private set; }

    /// Settings' switch: the camera appears to this PC's apps, or goes (stopping it if in use).
    /// Linux: with no producer, v4l2loopback's exclusive_caps device stops offering a picture.
    public static void SetOn(bool on)
    {
        AppSettings.Webcam = on;
        if (Instance is not { } feed) return;
        if (on && feed.device < 0) feed.Start();
        else if (!on) feed.Stop();
    }

    /// Linux: v4l2loopback works wherever it's installed (Windows needs Windows 11's virtual
    /// cameras); a missing device is logged by Start, as a missing camera DLL is on Windows.
    public static bool Supported => true;

    /// Makes the camera appear to this user's apps (if v4l2loopback's "Nearside Camera" is there).
    public void Start()
    {
        if (Find() is not { } path)
        {
            Log.Info("camera: not installed");
            return;
        }
        device = Open(path, ORdwr | ONonblock);
        if (device < 0)
        {
            Log.Error($"camera: {path} couldn't be opened (errno {Marshal.GetLastPInvokeError()})");
            return;
        }
        if (!SetFormat() || !Subscribe())
        {
            Close(device);
            device = -1;
            return;
        }
        Write(dark);
        running = true;
        server = new Thread(Serve) { IsBackground = true, Name = "Nearside camera" };
        server.Start();
        Log.Info($"camera: ready ({path})");
    }

    /// Linux: the v4l2loopback device whose card label is "Nearside Camera" (/sys's name).
    private static string? Find()
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories("/sys/class/video4linux", "video*"))
            {
                var name = Path.Combine(dir, "name");
                if (File.Exists(name) && File.ReadAllText(name).Trim() == Label) return Path.Combine("/dev", Path.GetFileName(dir));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    /// Linux: VIDIOC_S_FMT on the output side: 1920x1080 YUYV, progressive, BT.601 (what the
    /// filter chain's scale makes).
    private bool SetFormat()
    {
        var format = stackalloc byte[FormatSize];
        new Span<byte>(format, FormatSize).Clear();
        var words = (uint*)format;
        words[0] = BufTypeVideoOutput;
        var pix = (uint*)(format + 8); // the union is 8-aligned (v4l2_window has pointers)
        pix[0] = Width;
        pix[1] = Height;
        pix[2] = FourccYuyv;
        pix[3] = FieldNone;
        pix[4] = Width * 2; // bytesperline
        pix[5] = FrameBytes; // sizeimage
        pix[6] = ColorspaceSmpte170M;
        if (Ioctl(device, VidiocSFmt, format) < 0)
        {
            Log.Error($"camera: the device took no 1920x1080 YUYV (errno {Marshal.GetLastPInvokeError()})");
            return false;
        }
        return true;
    }

    /// Linux: v4l2loopback's client-usage event, with the current count straight away.
    private bool Subscribe()
    {
        var sub = stackalloc uint[8];
        new Span<uint>(sub, 8).Clear();
        sub[0] = EventClientUsage;
        sub[2] = EventSubFlSendInitial;
        if (Ioctl(device, VidiocSubscribeEvent, sub) < 0)
        {
            Log.Error($"camera: v4l2loopback can't tell when an app uses the camera (0.13 or later needed; errno {Marshal.GetLastPInvokeError()})");
            return false;
        }
        return true;
    }

    /// One app at a time: while some app streams from the camera.
    /// Linux: waits for client-usage events; while an app streams and nothing else came for a
    /// while, the dark picture goes, so the app's wait for a picture ends.
    private void Serve()
    {
        var ev = stackalloc byte[EventSize];
        long id = 0;
        while (running)
        {
            var fds = new PollFd { Fd = device, Events = PollPri };
            if (Poll(&fds, 1, 200) > 0 && (fds.Revents & PollPri) != 0)
            {
                while (running && Ioctl(device, VidiocDqEvent, ev) == 0)
                {
                    if (*(uint*)ev != EventClientUsage) continue;
                    var used = *(uint*)(ev + 8) != 0; // struct v4l2_event_client_usage { __u32 count; } in ev.u
                    if (used && id == 0) id = Started();
                    else if (!used && id != 0)
                    {
                        Stopped(id);
                        id = 0;
                    }
                }
            }
            if (id != 0 && Environment.TickCount64 - Interlocked.Read(ref lastWrite) > 200) Write(dark);
        }
        if (id != 0) Stopped(id);
    }

    private long Started()
    {
        var id = VideoRouter.NextId();
        var stream = new CameraStream(this);
        VideoRouter.Add(id, stream);
        Interlocked.Exchange(ref sessionId, id);
        var front = Front;
        if (TestPattern) StartPattern(stream, id);
        else ui.Post(() => EngineHost.Command("cameraStart", new { id, front }));
        Log.Info($"camera: an app started it; {(TestPattern ? "test picture" : "phone camera")} on");
        return id;
    }

    private void Stopped(long id)
    {
        Interlocked.CompareExchange(ref sessionId, 0, id);
        if (!TestPattern) ui.Post(() => EngineHost.Command("cameraStop"));
        VideoRouter.Remove(id);
        Log.Info("camera: stopped; phone camera off");
    }

    /// A 1920x1440 picture (as the phone's sensor sends) with bars, turned 90° (held upright).
    private void StartPattern(CameraStream stream, long id)
    {
        stream.Rotation = 90;
        new Thread(() =>
        {
            var frame = ffmpeg.av_frame_alloc();
            frame->width = 1920;
            frame->height = 1440;
            frame->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
            ffmpeg.av_frame_get_buffer(frame, 0);
            for (var n = 0; running && Interlocked.Read(ref sessionId) == id; n++)
            {
                for (var y = 0; y < 1440; y++)
                {
                    for (var x = 0; x < 1920; x++) frame->data[0][y * frame->linesize[0] + x] = (byte)(x / 240 * 32 + (y < 160 ? 0 : 0));
                }
                // The top rows white, so "up" shows; a moving block, so motion shows.
                for (var y = 0; y < 120; y++) for (var x = 0; x < 1920; x++) frame->data[0][y * frame->linesize[0] + x] = 235;
                var bx = n * 16 % 1800;
                for (var y = 600; y < 840; y++) for (var x = bx; x < bx + 120; x++) frame->data[0][y * frame->linesize[0] + x] = 16;
                for (var y = 0; y < 720; y++)
                {
                    for (var x = 0; x < 960; x++)
                    {
                        frame->data[1][y * frame->linesize[1] + x] = (byte)(64 + x / 8);
                        frame->data[2][y * frame->linesize[2] + x] = (byte)(192 - y / 6);
                    }
                }
                stream.Push(frame);
                Thread.Sleep(33);
            }
            ffmpeg.av_frame_free(&frame);
        }) { IsBackground = true, Name = "Nearside camera test" }.Start();
    }

    private void OnEvent(string name, System.Text.Json.JsonElement e)
    {
        if (name == "cameraRotation" && VideoRouter.Get<CameraStream>(e.GetProperty("id").GetInt64()) is { } stream)
        {
            stream.Rotation = e.GetProperty("degrees").GetInt32();
        }
        else if (name == "cameraEnded" && e.GetProperty("id").GetInt64() == Interlocked.Read(ref sessionId))
        {
            // Stopped on the phone (or it went away): the camera shows its dark frame until an app
            // starts it again; the phone's choice is honoured.
            Log.Info("camera: the phone's camera stopped");
        }
    }

    public void Dispose()
    {
        Stop();
        EngineHost.Event -= OnEvent;
        if (Instance == this) Instance = null;
    }

    /// The camera goes from this PC's apps (an app using it loses it).
    private void Stop()
    {
        running = false;
        server?.Join(1000);
        server = null;
        lock (writing)
        {
            if (device < 0) return;
            Close(device);
            device = -1;
        }
        Log.Info("camera: removed");
    }

    /// Writes a frame to the camera (any thread; one at a time).
    private readonly object writing = new();

    /// Linux: write() on the device (v4l2loopback's read/write I/O: each write is one picture).
    internal void Send(byte[] yuyv) => Write(yuyv);

    private void Write(byte[] yuyv)
    {
        lock (writing)
        {
            if (device < 0) return;
            fixed (byte* p = yuyv)
            {
                // A failed write (no app, a format change underway) drops the picture; the next goes.
                WriteFd(device, p, FrameBytes);
            }
            Interlocked.Exchange(ref lastWrite, Environment.TickCount64);
        }
    }

    private static byte[] Dark()
    {
        var frame = new byte[FrameBytes];
        for (var i = 0; i < FrameBytes; i += 2)
        {
            frame[i] = 16; // Y: black
            frame[i + 1] = 128; // U, V: no colour
        }
        return frame;
    }

    // Linux: V4L2 from <linux/videodev2.h>; the ioctl numbers are x86_64's (_IOWR('V', 5, struct
    // v4l2_format) and so on: the sizes are in them, and they differ on 32-bit machines).
    private const uint BufTypeVideoOutput = 2;
    private const uint FourccYuyv = 'Y' | 'U' << 8 | 'Y' << 16 | 'V' << 24;
    private const uint FieldNone = 1;
    private const uint ColorspaceSmpte170M = 1;
    private const int FormatSize = 208; // struct v4l2_format
    private const int EventSize = 136; // struct v4l2_event
    private const ulong VidiocSFmt = 0xC0D05605; // _IOWR('V', 5, struct v4l2_format)
    private const ulong VidiocDqEvent = 0x80885659; // _IOR('V', 89, struct v4l2_event)
    private const ulong VidiocSubscribeEvent = 0x4020565A; // _IOW('V', 90, struct v4l2_event_subscription)
    /// V4L2_EVENT_PRIVATE_START + v4l2loopback's offset 0x08E00000 + 1.
    private const uint EventClientUsage = 0x08000000 + 0x08E00000 + 1;
    private const uint EventSubFlSendInitial = 1;
    private const int ORdwr = 2, ONonblock = 0x800;
    private const short PollPri = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Open(string path, int flags);

    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int Close(int fd);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    private static partial int Ioctl(int fd, ulong request, void* argument);

    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    private static partial nint WriteFd(int fd, byte* buffer, nint count);

    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    private static partial int Poll(PollFd* fds, nuint count, int timeout);
}

/// The phone camera's video: decoded, turned upright, the middle 16:9 cut and scaled to
/// 1920x1080 NV12 (one FFmpeg filter chain, rebuilt when the picture turns), then sent.
/// Linux: YUYV (packed) instead of NV12, written to the v4l2loopback device.
public sealed unsafe class CameraStream(CameraFeed feed) : IVideoSink
{
    private readonly Decoder decoder = new();
    private readonly byte[] yuyv = new byte[CameraFeed.Width * CameraFeed.Height * 2];
    private AVFilterGraph* graph;
    private AVFilterContext* source, sink;
    private (int Width, int Height, int Format, int Rotation) built;
    private AVFrame* filtered = ffmpeg.av_frame_alloc();
    private volatile int rotation;

    public int Rotation { get => rotation; set => rotation = value; }

    public bool Configure(int codec, ReadOnlySpan<byte> parameterSets, uint gen) => decoder.Configure(codec, parameterSets, gen);

    public void Decode(ReadOnlySpan<byte> annexB, uint gen, long pts, long received) =>
        decoder.DecodeFrames(annexB, gen, pts, frame => Filter((AVFrame*)frame));

    public void Invalidate() => decoder.Invalidate();

    private readonly object filtering = new();
    private int sent;

    /// A picture from elsewhere than the phone (the test pattern).
    public void Push(AVFrame* frame)
    {
        lock (filtering) Filter(frame);
    }

    private void Filter(AVFrame* frame)
    {
        var want = (frame->width, frame->height, frame->format, rotation);
        if (graph == null || want != built)
        {
            Build(frame);
            built = want;
        }
        if (graph == null || ffmpeg.av_buffersrc_add_frame_flags(source, frame, 8 /* AV_BUFFERSRC_FLAG_KEEP_REF: the decoder keeps its frame */) < 0) return;
        while (ffmpeg.av_buffersink_get_frame(sink, filtered) >= 0)
        {
            // Tightly packed: YUYV rows, two bytes a pixel.
            fixed (byte* outp = yuyv)
            {
                const int row = CameraFeed.Width * 2;
                for (var y = 0; y < CameraFeed.Height; y++)
                {
                    Buffer.MemoryCopy(filtered->data[0] + y * filtered->linesize[0], outp + y * row, row, row);
                }
            }
            ffmpeg.av_frame_unref(filtered);
            feed.Send(yuyv);
            if (++sent % 300 == 1) Log.Info($"camera: {sent} pictures sent");
        }
    }

    private void Build(AVFrame* frame)
    {
        Free();
        var turn = rotation switch
        {
            90 => "transpose=clock,",
            180 => "hflip,vflip,",
            270 => "transpose=cclock,",
            _ => "",
        };
        // Linux: yuyv422 (V4L2's YUYV) where Windows makes nv12.
        var chain = $"{turn}crop=w='min(iw,ih*16/9)':h='min(ih,iw*9/16)',scale={CameraFeed.Width}:{CameraFeed.Height},format=yuyv422";
        graph = ffmpeg.avfilter_graph_alloc();
        AVFilterContext* src, dst;
        var args = $"video_size={frame->width}x{frame->height}:pix_fmt={frame->format}:time_base=1/1000000:pixel_aspect=1/1";
        if (ffmpeg.avfilter_graph_create_filter(&src, ffmpeg.avfilter_get_by_name("buffer"), "in", args, null, graph) < 0
            || ffmpeg.avfilter_graph_create_filter(&dst, ffmpeg.avfilter_get_by_name("buffersink"), "out", null, null, graph) < 0)
        {
            Free();
            return;
        }
        var outputs = ffmpeg.avfilter_inout_alloc();
        var inputs = ffmpeg.avfilter_inout_alloc();
        outputs->name = ffmpeg.av_strdup("in");
        outputs->filter_ctx = src;
        inputs->name = ffmpeg.av_strdup("out");
        inputs->filter_ctx = dst;
        var ok = ffmpeg.avfilter_graph_parse_ptr(graph, chain, &inputs, &outputs, null) >= 0 && ffmpeg.avfilter_graph_config(graph, null) >= 0;
        ffmpeg.avfilter_inout_free(&inputs);
        ffmpeg.avfilter_inout_free(&outputs);
        if (!ok)
        {
            Log.Error("camera: the picture's filters couldn't be set up");
            Free();
            return;
        }
        source = src;
        sink = dst;
    }

    private void Free()
    {
        if (graph != null)
        {
            var g = graph;
            ffmpeg.avfilter_graph_free(&g);
        }
        graph = null;
        source = sink = null;
    }

    public void Dispose()
    {
        decoder.Dispose(); // waits for a decode underway (its lock), so the graph is free to go
        Free();
        var f = filtered;
        ffmpeg.av_frame_free(&f);
        filtered = null;
    }
}
