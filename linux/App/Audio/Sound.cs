namespace Nearside.Audio;

/// The phone's sound (a phone window's, a call's) played on this PC.
/// TODO(phase: audio): port windows/App/Audio/Sound.cs (Native.SetAudioHandler → Opus decode →
/// PipeWire/PulseAudio). Stub until then: nothing is installed.
public static class SoundRouter
{
    public static void Install()
    {
    }
}
