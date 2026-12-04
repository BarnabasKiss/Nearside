using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using FFmpeg.AutoGen;

namespace Nearside.Video;

/// Draws pictures into a panel, scaled to fit it (keeping their shape).
/// Linux: with OpenGL instead of Direct3D 11. Decoded frames (NV12 from VA-API, YUV 4:2:0 from the
/// processor) are uploaded as one texture per plane and turned into colours by a shader (BT.709 or
/// BT.601, limited or full range, as the frame says), so nothing is converted on the processor.
/// Where OpenGL isn't there (or NEARSIDE_VIDEO_BITMAP=1), pictures are converted to BGRA by the
/// decoder and copied into a bitmap instead (Show(Picture)). Pictures come from the decoding
/// thread and are drawn on the UI thread, where Avalonia draws OpenGL controls; both under one lock.
public sealed unsafe class VideoView : IDisposable
{
    private readonly Panel panel;
    private readonly object gate = new();
    private int videoWidth, videoHeight;
    /// Rows at the top and bottom of each picture not shown (the phone's status and gesture bars).
    private int cropTop, cropBottom;
    private double panelWidth, panelHeight;
    private readonly GlVideo? gl;
    private Image? image;
    private WriteableBitmap? bitmap;
    /// The frame waiting to be drawn (a reference to the decoder's), and a BGRA picture's copy.
    private AVFrame* pending;
    private byte[]? pendingBgra;
    private int pendingBgraWidth, pendingBgraHeight;
    private bool hasPending, pendingIsPicture, disposed;
    private int drawRequested;
    /// Frames handed in, drawn and replaced before they were drawn; time spent drawing (ticks).
    private int drawn, dropped;
    private long drawTicks;

    /// Whether the last frame shown was all black (an app blocking capture).
    public bool LastBlack { get; private set; }

    /// True when pictures go through Show(Picture) (no OpenGL): the caller converts them.
    public bool WantsPictures => gl == null || gl.Failed;

    public VideoView(Panel panel)
    {
        this.panel = panel;
        if (!Decoder.Ready || Environment.GetEnvironmentVariable("NEARSIDE_VIDEO_BITMAP") == "1") UseBitmap();
        else
        {
            pending = ffmpeg.av_frame_alloc();
            gl = new GlVideo(this);
            panel.Children.Add(gl);
        }
        panel.SizeChanged += (_, e) => Layout(e.NewSize.Width, e.NewSize.Height);
    }

    public void SetCrop(int top, int bottom)
    {
        lock (gate)
        {
            cropTop = Math.Max(0, top);
            cropBottom = Math.Max(0, bottom);
        }
        RequestDraw();
    }

    /// Where the picture is within the panel (DIPs): for mapping the pointer onto it.
    public (double X, double Y, double Width, double Height) PictureRect
    {
        get
        {
            lock (gate) return Fit(videoWidth, videoHeight - cropTop - cropBottom);
        }
    }

    /// Frames drawn, replaced before they were drawn, and the average time to draw one (ms),
    /// since the last call.
    public (int Drawn, int Dropped, double DrawMs) TakeStats()
    {
        lock (gate)
        {
            var result = (drawn, dropped, drawn > 0 ? drawTicks * 1000.0 / Stopwatch.Frequency / drawn : 0);
            drawn = dropped = 0;
            drawTicks = 0;
            return result;
        }
    }

    /// A decoded frame in memory (NV12 or YUV 4:2:0), drawn on the UI thread's next frame. False
    /// if this view can't draw it (no OpenGL, another format): the caller converts it instead.
    public bool ShowFrame(AVFrame* frame)
    {
        if (gl == null || gl.Failed || !GlVideo.Supports((AVPixelFormat)frame->format)) return false;
        lock (gate)
        {
            if (disposed) return true;
            if (hasPending) dropped++;
            ffmpeg.av_frame_unref(pending);
            if (ffmpeg.av_frame_ref(pending, frame) < 0) return true;
            hasPending = true;
            pendingIsPicture = false;
            videoWidth = frame->width;
            videoHeight = frame->height;
        }
        LastBlack = IsBlack(frame);
        RequestDraw();
        return true;
    }

    /// A BGRA picture (the decoder's conversion; its memory is reused, so it's copied here).
    public void Show(Picture picture)
    {
        lock (gate)
        {
            if (disposed) return;
            if (hasPending) dropped++;
            if (pendingBgra?.Length != picture.Bgra.Length) pendingBgra = new byte[picture.Bgra.Length];
            picture.Bgra.CopyTo(pendingBgra, 0);
            pendingBgraWidth = picture.Width;
            pendingBgraHeight = picture.Height;
            if (pending != null) ffmpeg.av_frame_unref(pending);
            hasPending = true;
            pendingIsPicture = true;
            videoWidth = picture.Width;
            videoHeight = picture.Height;
        }
        RequestDraw();
    }

    /// 64 points of the brightness plane, all near black (as Picture.IsBlack samples them).
    private static bool IsBlack(AVFrame* frame)
    {
        // Limited range: black is 16; 24 in RGB is about 37.
        var limit = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 24 : 37;
        int width = frame->width, height = frame->height, stride = frame->linesize[0];
        var luma = frame->data[0];
        for (var i = 0; i < 8; i++)
        {
            for (var j = 0; j < 8; j++)
            {
                int x = width * (2 * i + 1) / 16, y = height * (2 * j + 1) / 16;
                if (luma[y * stride + x] >= limit) return false;
            }
        }
        return true;
    }

    /// From any thread: the UI thread draws the pending frame once (requests don't pile up).
    private void RequestDraw()
    {
        if (Interlocked.Exchange(ref drawRequested, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref drawRequested, 0);
            if (disposed) return;
            if (gl != null && !gl.Failed) gl.RequestNextFrameRendering();
            else DrawBitmap();
        }, DispatcherPriority.Render);
    }

    /// OpenGL couldn't start here: bitmaps from now on.
    private void UseBitmap()
    {
        if (image != null) return;
        image = new Image { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.MediumQuality);
        panel.Children.Insert(0, image);
        Log.Info("video: drawing pictures as bitmaps (no OpenGL)");
    }

    internal void GlFailed()
    {
        if (gl != null) panel.Children.Remove(gl);
        UseBitmap();
    }

    /// The UI thread: the pending BGRA picture into the bitmap, the rows between the bars only.
    private void DrawBitmap()
    {
        if (image == null) return;
        var started = Stopwatch.GetTimestamp();
        lock (gate)
        {
            if (!hasPending || pendingBgra == null) return;
            hasPending = false;
            int width = pendingBgraWidth, shown = pendingBgraHeight - cropTop - cropBottom;
            if (shown <= 0) return;
            if (bitmap == null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != shown)
            {
                bitmap?.Dispose();
                bitmap = new WriteableBitmap(new PixelSize(width, shown), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                image.Source = bitmap;
            }
            using (var buffer = bitmap.Lock())
            {
                fixed (byte* source = pendingBgra)
                {
                    for (var y = 0; y < shown; y++)
                    {
                        Buffer.MemoryCopy(source + (y + cropTop) * width * 4, (byte*)buffer.Address + y * buffer.RowBytes, width * 4, width * 4);
                    }
                }
            }
            LayoutImage();
            drawn++;
            drawTicks += Stopwatch.GetTimestamp() - started;
        }
        image.InvalidateVisual();
    }

    private void LayoutImage()
    {
        if (image == null) return;
        var (x, y, w, h) = Fit(videoWidth, videoHeight - cropTop - cropBottom);
        image.Width = w;
        image.Height = h;
        image.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        image.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        image.Margin = new Thickness(x, y, 0, 0);
    }

    /// GlVideo, on the UI thread: hands over the pending frame (moved into `into`), or uploads the
    /// pending BGRA picture through `upload`, under the lock. False if nothing new.
    internal bool TakePending(AVFrame* into, Action<byte[], int, int> upload, out int top, out int bottom)
    {
        lock (gate)
        {
            top = cropTop;
            bottom = cropBottom;
            if (!hasPending) return false;
            hasPending = false;
            if (pendingIsPicture)
            {
                if (pendingBgra == null) return false;
                ffmpeg.av_frame_unref(into);
                upload(pendingBgra, pendingBgraWidth, pendingBgraHeight);
                return true;
            }
            if (pending->data[0] == null) return false;
            ffmpeg.av_frame_unref(into);
            ffmpeg.av_frame_move_ref(into, pending);
            return true;
        }
    }

    internal (int Top, int Bottom) Crop
    {
        get
        {
            lock (gate) return (cropTop, cropBottom);
        }
    }

    internal void Drew(long ticks)
    {
        lock (gate)
        {
            drawn++;
            drawTicks += ticks;
        }
    }

    private void Layout(double width, double height)
    {
        lock (gate)
        {
            panelWidth = width;
            panelHeight = height;
            LayoutImage();
        }
        gl?.RequestNextFrameRendering();
    }

    internal (double X, double Y, double Width, double Height) Fit(int width, int height)
    {
        if (width <= 0 || height <= 0 || panelWidth <= 0 || panelHeight <= 0) return (0, 0, panelWidth, panelHeight);
        var scale = Math.Min(panelWidth / width, panelHeight / height);
        double w = width * scale, h = height * scale;
        return ((panelWidth - w) / 2, (panelHeight - h) / 2, w, h);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            var p = pending;
            if (p != null) ffmpeg.av_frame_free(&p);
            pending = null;
            hasPending = false;
        }
        bitmap?.Dispose();
        bitmap = null;
    }
}

/// The OpenGL part of VideoView: Y and UV (or U and V) planes as textures, a shader for colours.
/// Works with desktop OpenGL (legacy or core) and OpenGL ES 2/3, whichever Avalonia has.
internal sealed unsafe class GlVideo(VideoView view) : OpenGlControlBase
{
    private const int GL_TEXTURE_2D = 0x0DE1, GL_TEXTURE0 = 0x84C0, GL_TEXTURE_MIN_FILTER = 0x2801, GL_TEXTURE_MAG_FILTER = 0x2800,
        GL_LINEAR = 0x2601, GL_TEXTURE_WRAP_S = 0x2802, GL_TEXTURE_WRAP_T = 0x2803, GL_CLAMP_TO_EDGE = 0x812F,
        GL_ARRAY_BUFFER = 0x8892, GL_DYNAMIC_DRAW = 0x88E8, GL_FLOAT = 0x1406, GL_TRIANGLE_STRIP = 5, GL_COLOR_BUFFER_BIT = 0x4000,
        GL_FRAMEBUFFER = 0x8D40, GL_VERTEX_SHADER = 0x8B31, GL_FRAGMENT_SHADER = 0x8B30, GL_UNSIGNED_BYTE = 0x1401,
        GL_UNPACK_ALIGNMENT = 0x0CF5, GL_UNPACK_ROW_LENGTH = 0x0CF2,
        GL_RED = 0x1903, GL_RG = 0x8227, GL_R8 = 0x8229, GL_RG8 = 0x822B, GL_RGBA = 0x1908, GL_RGBA8 = 0x8058,
        GL_LUMINANCE = 0x1909, GL_LUMINANCE_ALPHA = 0x190A;

    private int program, buffer, vertexArray;
    private readonly int[] textures = new int[3];
    private readonly (int W, int H, int Format)[] sizes = new (int, int, int)[3];
    private int yLocation, uLocation, vLocation, modeLocation, matrixLocation, offsetLocation;
    /// GL 3+ or GLES 3: one- and two-channel textures (R8, RG8) and row lengths; else luminance.
    private bool modern, rowLength;
    private delegate* unmanaged<int, int, int, int, int, int, int, int, nint, void> texSubImage2D;
    private delegate* unmanaged<int, int, void> pixelStorei;
    private delegate* unmanaged<int, int, byte, float*, void> uniformMatrix3fv;
    private delegate* unmanaged<int, float, float, float, void> uniform3f;
    /// The frame drawn last (kept to draw again on a resize), and its kind: 0 NV12, 1 planar, 2 BGRA.
    private AVFrame* current = ffmpeg.av_frame_alloc();
    private int mode = -1, videoW, videoH;
    private GlInterface? glNow;
    private byte[]? staging;
    private bool loggedInfo, initialized;

    /// OpenGL didn't start (VideoView then draws bitmaps).
    public bool Failed { get; private set; }

    public static bool Supports(AVPixelFormat format) => format is AVPixelFormat.AV_PIX_FMT_NV12 or AVPixelFormat.AV_PIX_FMT_YUV420P or AVPixelFormat.AV_PIX_FMT_YUVJ420P;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // OpenGL starts once attached; if it hasn't by then, it won't.
        DispatcherTimer.RunOnce(() =>
        {
            if (initialized || Failed) return;
            Failed = true;
            Log.Info("video: OpenGL didn't start");
            view.GlFailed();
        }, TimeSpan.FromSeconds(2));
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        initialized = true;
        try
        {
            var version = GlVersion;
            var es = version.Type == GlProfileType.OpenGLES;
            modern = version.Major >= 3;
            rowLength = modern;
            texSubImage2D = (delegate* unmanaged<int, int, int, int, int, int, int, int, nint, void>)gl.GetProcAddress("glTexSubImage2D");
            pixelStorei = (delegate* unmanaged<int, int, void>)gl.GetProcAddress("glPixelStorei");
            uniformMatrix3fv = (delegate* unmanaged<int, int, byte, float*, void>)gl.GetProcAddress("glUniformMatrix3fv");
            uniform3f = (delegate* unmanaged<int, float, float, float, void>)gl.GetProcAddress("glUniform3f");
            if (texSubImage2D == null || pixelStorei == null || uniformMatrix3fv == null || uniform3f == null) throw new InvalidOperationException("missing GL functions");

            string header, vertexIn, vertexOut, fragmentIn, fragmentOut, sample;
            if (es && modern) (header, vertexIn, vertexOut, fragmentIn, fragmentOut, sample) = ("#version 300 es\nprecision highp float;\n", "in", "out", "in", "out vec4 fragColor;\n", "texture");
            else if (es) (header, vertexIn, vertexOut, fragmentIn, fragmentOut, sample) = ("#version 100\nprecision highp float;\n", "attribute", "varying", "varying", "", "texture2D");
            else if (modern) (header, vertexIn, vertexOut, fragmentIn, fragmentOut, sample) = ("#version 150\n", "in", "out", "in", "out vec4 fragColor;\n", "texture");
            else (header, vertexIn, vertexOut, fragmentIn, fragmentOut, sample) = ("#version 120\n", "attribute", "varying", "varying", "", "texture2D");
            var color = fragmentOut.Length > 0 ? "fragColor" : "gl_FragColor";
            var chroma = modern ? "rg" : "ra";
            var vertex = $$"""
                {{header}}{{vertexIn}} vec2 aPos;
                {{vertexIn}} vec2 aTex;
                {{vertexOut}} vec2 vTex;
                void main() { vTex = aTex; gl_Position = vec4(aPos, 0.0, 1.0); }
                """;
            var fragment = $$"""
                {{header}}{{fragmentIn}} vec2 vTex;
                {{fragmentOut}}uniform sampler2D uY;
                uniform sampler2D uU;
                uniform sampler2D uV;
                uniform int uMode;
                uniform mat3 uMatrix;
                uniform vec3 uOffset;
                void main()
                {
                    if (uMode == 2) { {{color}} = vec4({{sample}}(uY, vTex).bgr, 1.0); return; }
                    vec2 uv = uMode == 0 ? {{sample}}(uU, vTex).{{chroma}} : vec2({{sample}}(uU, vTex).r, {{sample}}(uV, vTex).r);
                    vec3 yuv = vec3({{sample}}(uY, vTex).r, uv) - uOffset;
                    {{color}} = vec4(clamp(uMatrix * yuv, 0.0, 1.0), 1.0);
                }
                """;
            var vs = gl.CreateShader(GL_VERTEX_SHADER);
            if (gl.CompileShaderAndGetError(vs, vertex) is { } vsError) throw new InvalidOperationException($"vertex shader: {vsError}");
            var fs = gl.CreateShader(GL_FRAGMENT_SHADER);
            if (gl.CompileShaderAndGetError(fs, fragment) is { } fsError) throw new InvalidOperationException($"fragment shader: {fsError}");
            program = gl.CreateProgram();
            gl.AttachShader(program, vs);
            gl.AttachShader(program, fs);
            gl.BindAttribLocationString(program, 0, "aPos");
            gl.BindAttribLocationString(program, 1, "aTex");
            if (gl.LinkProgramAndGetError(program) is { } linkError) throw new InvalidOperationException($"link: {linkError}");
            gl.DeleteShader(vs);
            gl.DeleteShader(fs);
            yLocation = gl.GetUniformLocationString(program, "uY");
            uLocation = gl.GetUniformLocationString(program, "uU");
            vLocation = gl.GetUniformLocationString(program, "uV");
            modeLocation = gl.GetUniformLocationString(program, "uMode");
            matrixLocation = gl.GetUniformLocationString(program, "uMatrix");
            offsetLocation = gl.GetUniformLocationString(program, "uOffset");

            buffer = gl.GenBuffer();
            if (gl.IsGenVertexArraysAvailable)
            {
                vertexArray = gl.GenVertexArray();
                gl.BindVertexArray(vertexArray);
            }
            gl.BindBuffer(GL_ARRAY_BUFFER, buffer);
            gl.VertexAttribPointer(0, 2, GL_FLOAT, 0, 16, 0);
            gl.VertexAttribPointer(1, 2, GL_FLOAT, 0, 16, 8);
            gl.EnableVertexAttribArray(0);
            gl.EnableVertexAttribArray(1);
            for (var i = 0; i < 3; i++)
            {
                textures[i] = gl.GenTexture();
                gl.BindTexture(GL_TEXTURE_2D, textures[i]);
                gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
                gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
                gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
                gl.TexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
                sizes[i] = default;
            }
            if (!loggedInfo)
            {
                loggedInfo = true;
                Log.Info($"video: drawing with OpenGL{(es ? " ES" : "")} {version.Major}.{version.Minor} ({gl.Renderer})");
            }
        }
        catch (Exception e)
        {
            Log.Error($"video: OpenGL setup failed ({e.Message})");
            Failed = true;
            Dispatcher.UIThread.Post(view.GlFailed);
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        if (program != 0) gl.DeleteProgram(program);
        if (buffer != 0) gl.DeleteBuffer(buffer);
        if (vertexArray != 0 && gl.IsDeleteVertexArraysAvailable) gl.DeleteVertexArray(vertexArray);
        foreach (var texture in textures) if (texture != 0) gl.DeleteTexture(texture);
        program = buffer = vertexArray = 0;
        Array.Clear(textures);
        mode = -1;
    }

    protected override void OnOpenGlLost()
    {
        base.OnOpenGlLost();
        mode = -1;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        var c = current;
        ffmpeg.av_frame_free(&c);
        current = null;
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (Failed || program == 0 || current == null) return;
        var started = Stopwatch.GetTimestamp();
        glNow = gl;
        var fresh = view.TakePending(current, UploadPicture, out var top, out var bottom);
        if (fresh && current->data[0] != null) Upload(gl);

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int width = Math.Max(1, (int)(Bounds.Width * scaling)), height = Math.Max(1, (int)(Bounds.Height * scaling));
        gl.BindFramebuffer(GL_FRAMEBUFFER, fb);
        gl.Viewport(0, 0, width, height);
        gl.ClearColor(0, 0, 0, 1);
        gl.Clear(GL_COLOR_BUFFER_BIT);
        if (mode < 0 || videoW <= 0)
        {
            if (fresh) view.Drew(Stopwatch.GetTimestamp() - started);
            return;
        }
        var shownH = videoH - top - bottom;
        if (shownH <= 0) return;
        // The picture's place in the control (as PictureRect), in normalised device coordinates.
        var (x, y, w, h) = view.Fit(videoW, shownH);
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        float left = (float)(x / Bounds.Width * 2 - 1), right = (float)((x + w) / Bounds.Width * 2 - 1);
        float upper = (float)(1 - y / Bounds.Height * 2), lower = (float)(1 - (y + h) / Bounds.Height * 2);
        float t0 = (float)top / videoH, t1 = (float)(videoH - bottom) / videoH;
        var quad = stackalloc float[] { left, upper, 0, t0, right, upper, 1, t0, left, lower, 0, t1, right, lower, 1, t1 };

        gl.UseProgram(program);
        if (vertexArray != 0) gl.BindVertexArray(vertexArray);
        gl.BindBuffer(GL_ARRAY_BUFFER, buffer);
        gl.BufferData(GL_ARRAY_BUFFER, 16 * sizeof(float), (nint)quad, GL_DYNAMIC_DRAW);
        if (vertexArray == 0)
        {
            gl.VertexAttribPointer(0, 2, GL_FLOAT, 0, 16, 0);
            gl.VertexAttribPointer(1, 2, GL_FLOAT, 0, 16, 8);
            gl.EnableVertexAttribArray(0);
            gl.EnableVertexAttribArray(1);
        }
        for (var i = 0; i < 3; i++)
        {
            gl.ActiveTexture(GL_TEXTURE0 + i);
            gl.BindTexture(GL_TEXTURE_2D, textures[i]);
        }
        gl.Uniform1i(yLocation, 0);
        gl.Uniform1i(uLocation, 1);
        gl.Uniform1i(vLocation, 2);
        gl.Uniform1i(modeLocation, mode);
        if (mode != 2) SetColors(current);
        gl.DrawArrays(GL_TRIANGLE_STRIP, 0, 4);
        gl.ActiveTexture(GL_TEXTURE0);
        if (fresh) view.Drew(Stopwatch.GetTimestamp() - started);
    }

    /// The frame's colours as the phone's encoder marked them; BT.709 when it didn't say.
    private void SetColors(AVFrame* frame)
    {
        var sd = frame->colorspace is AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M;
        var full = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG || frame->format == (int)AVPixelFormat.AV_PIX_FMT_YUVJ420P;
        float kr = sd ? 0.299f : 0.2126f, kb = sd ? 0.114f : 0.0722f, kg = 1 - kr - kb;
        float ys = full ? 1 : 255f / 219, cs = full ? 1 : 255f / 224;
        // Columns: what Y, Cb and Cr each add to R, G and B.
        var matrix = stackalloc float[]
        {
            ys, ys, ys,
            0, -2 * (1 - kb) * kb / kg * cs, 2 * (1 - kb) * cs,
            2 * (1 - kr) * cs, -2 * (1 - kr) * kr / kg * cs, 0,
        };
        uniformMatrix3fv(matrixLocation, 1, 0, matrix);
        uniform3f(offsetLocation, full ? 0 : 16f / 255, 128f / 255, 128f / 255);
    }

    /// The current frame's planes into the textures.
    private void Upload(GlInterface gl)
    {
        if (current->format == (int)AVPixelFormat.AV_PIX_FMT_NONE || current->data[0] == null)
        {
            mode = -1;
            return;
        }
        int w = current->width, h = current->height, cw = (w + 1) / 2, ch = (h + 1) / 2;
        (videoW, videoH) = (w, h);
        pixelStorei(GL_UNPACK_ALIGNMENT, 1);
        if (current->format == (int)AVPixelFormat.AV_PIX_FMT_NV12)
        {
            mode = 0;
            Plane(gl, 0, current->data[0], current->linesize[0], w, h, 1);
            Plane(gl, 1, current->data[1], current->linesize[1], cw, ch, 2);
        }
        else
        {
            mode = 1;
            Plane(gl, 0, current->data[0], current->linesize[0], w, h, 1);
            Plane(gl, 1, current->data[1], current->linesize[1], cw, ch, 1);
            Plane(gl, 2, current->data[2], current->linesize[2], cw, ch, 1);
        }
        if (rowLength) pixelStorei(GL_UNPACK_ROW_LENGTH, 0);
    }

    /// A BGRA picture (the decoder's conversion of a format the shader doesn't take), as RGBA
    /// bytes the shader swaps back.
    private void UploadPicture(byte[] bgra, int width, int height)
    {
        if (glNow is not { } gl) return;
        mode = 2;
        (videoW, videoH) = (width, height);
        pixelStorei(GL_UNPACK_ALIGNMENT, 1);
        fixed (byte* data = bgra) Plane(gl, 0, data, width * 4, width, height, 4);
    }

    /// One plane (1, 2 or 4 bytes a pixel) into texture `index`, made again only when its size changes.
    private void Plane(GlInterface gl, int index, byte* data, int stride, int width, int height, int channels)
    {
        var format = channels == 4 ? GL_RGBA : modern ? (channels == 1 ? GL_RED : GL_RG) : (channels == 1 ? GL_LUMINANCE : GL_LUMINANCE_ALPHA);
        var internalFormat = channels == 4 ? (modern ? GL_RGBA8 : GL_RGBA) : modern ? (channels == 1 ? GL_R8 : GL_RG8) : format;
        gl.ActiveTexture(GL_TEXTURE0 + index);
        gl.BindTexture(GL_TEXTURE_2D, textures[index]);
        if (sizes[index] != (width, height, format))
        {
            gl.TexImage2D(GL_TEXTURE_2D, 0, internalFormat, width, height, 0, format, GL_UNSIGNED_BYTE, 0);
            sizes[index] = (width, height, format);
        }
        var rowBytes = width * channels;
        if (stride == rowBytes)
        {
            texSubImage2D(GL_TEXTURE_2D, 0, 0, 0, width, height, format, GL_UNSIGNED_BYTE, (nint)data);
        }
        else if (rowLength)
        {
            pixelStorei(GL_UNPACK_ROW_LENGTH, stride / channels);
            texSubImage2D(GL_TEXTURE_2D, 0, 0, 0, width, height, format, GL_UNSIGNED_BYTE, (nint)data);
        }
        else
        {
            // OpenGL ES 2: no row length, so the rows are packed first.
            if (staging == null || staging.Length < rowBytes * height) staging = new byte[rowBytes * height];
            fixed (byte* packed = staging)
            {
                for (var y = 0; y < height; y++) Buffer.MemoryCopy(data + y * stride, packed + y * rowBytes, rowBytes, rowBytes);
                texSubImage2D(GL_TEXTURE_2D, 0, 0, 0, width, height, format, GL_UNSIGNED_BYTE, (nint)packed);
            }
        }
    }
}
