namespace Nearside.Video;

/// Where the engine's video goes: each stream (a phone window, the camera) by its id.
/// TODO(phase: video): port windows/App/Video/VideoRouter.cs (Native.SetVideoHandler and the
/// decoder, Decoder.cs, on FFmpeg/VA-API) and VideoView.cs. Stub until then: nothing is installed,
/// so the engine's frames have nowhere to go.
public static class VideoRouter
{
    public static void Install()
    {
    }
}
