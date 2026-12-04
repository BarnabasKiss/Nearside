using Avalonia.Threading;

namespace Nearside.Video;

/// The phone's camera as a webcam on this PC.
/// TODO(phase: camera): port windows/App/Video/CameraFeed.cs on v4l2loopback ("Nearside Camera").
/// Stub until then: the setting is kept, nothing is started.
public sealed class CameraFeed : IDisposable
{
    public const int Width = 1920, Height = 1080;
    private const string FrontKey = "WebcamFront";

    /// The phone's front camera (else the back one, the better one).
    public static bool Front
    {
        get => AppSettings.Get(FrontKey) == "1";
        set => AppSettings.Set(FrontKey, value ? "1" : "0");
    }

    /// --camera-test: a generated picture instead of the phone's camera.
    public bool TestPattern { get; init; }

    public CameraFeed(Dispatcher ui)
    {
    }

    public void Start()
    {
    }

    public void Dispose()
    {
    }
}
