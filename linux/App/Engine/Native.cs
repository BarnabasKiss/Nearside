using System.Runtime.InteropServices;

namespace Nearside.Engine;

/// The engine's C API (libNearsideBridge.so, windows/Sources/NearsideBridge, built by linux/Package.swift).
/// Call it on the UI thread only: it is the engine's main thread.
internal static unsafe partial class Native
{
    /// libNearsideBridge.so next to the app (.NET adds the "lib" prefix and ".so" on Linux).
    private const string Dll = "NearsideBridge";

    /// Starts the engine. `onEvent` gets each event as UTF-8 JSON, on the UI thread.
    [LibraryImport(Dll, EntryPoint = "nearside_start", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void Start(string? apkPath, delegate* unmanaged<byte*, void> onEvent);

    /// Signalled when the engine has work queued for the UI thread. Windows only (null on Linux:
    /// see LinuxWakeFd).
    [LibraryImport(Dll, EntryPoint = "nearside_wake_handle")]
    public static partial nint WakeHandle();

    /// Linux only: libdispatch's main-queue eventfd, readable when the main queue has work.
    [LibraryImport(Dll, EntryPoint = "nearside_linux_wake_fd")]
    public static partial int LinuxWakeFd();

    /// Linux only: runs what's queued on the main dispatch queue (and clears the eventfd).
    [LibraryImport(Dll, EntryPoint = "nearside_linux_drain")]
    public static partial void LinuxDrain();

    /// Runs the engine's due work, without waiting.
    [LibraryImport(Dll, EntryPoint = "nearside_pump")]
    public static partial void Pump();

    [LibraryImport(Dll, EntryPoint = "nearside_snapshot")]
    public static partial byte* SnapshotJson();

    /// The top of a log saved for a bug report (free with Free).
    [LibraryImport(Dll, EntryPoint = "nearside_diagnostics", StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte* Diagnostics(string app);

    /// One slice of the snapshot (named by a "changed" event), with its own top-level keys.
    [LibraryImport(Dll, EntryPoint = "nearside_snapshot_slice", StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte* SnapshotSlice(string name);

    /// Phone windows' video: (session, kind, codec, data, length, gen, pts, received) → 1 if usable.
    [LibraryImport(Dll, EntryPoint = "nearside_set_video")]
    public static partial void SetVideo(delegate* unmanaged<long, int, int, byte*, int, uint, long, long, int> video);

    /// Windows' sound: (session, kind, data, length, rate, channels, out, capacity) → samples decoded.
    [LibraryImport(Dll, EntryPoint = "nearside_set_audio")]
    public static partial void SetAudio(delegate* unmanaged<long, int, byte*, int, int, int, float*, int, int> audio);

    /// The next `frames` frames of a session's sound, interleaved.
    [LibraryImport(Dll, EntryPoint = "nearside_audio_read")]
    public static partial void AudioRead(long session, float* output, int frames, int channels);

    /// The engine's microphones: (id, kind 0 start / 1 stop) → 1 if it worked.
    [LibraryImport(Dll, EntryPoint = "nearside_set_mic")]
    public static partial void SetMic(delegate* unmanaged<long, int, int> mic);

    [LibraryImport(Dll, EntryPoint = "nearside_mic_chunk")]
    public static partial void MicChunk(long id, short* samples, int count);

    [LibraryImport(Dll, EntryPoint = "nearside_session_open", StringMarshalling = StringMarshalling.Utf8)]
    public static partial byte* SessionOpen(string json);

    [LibraryImport(Dll, EntryPoint = "nearside_session_command", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void SessionCommand(long id, string json);

    /// 0: text (send its characters); 1: handled; 2: Ctrl+V (paste this PC's clipboard).
    [LibraryImport(Dll, EntryPoint = "nearside_session_key")]
    public static partial int SessionKey(long id, ushort virtualKey, byte modifiers);

    [LibraryImport(Dll, EntryPoint = "nearside_session_frame")]
    public static partial void SessionFrame(long id, uint gen, long pts, long received, int black);

    /// A recent photo's thumbnail (JPEG bytes, free with Free), or null.
    [LibraryImport(Dll, EntryPoint = "nearside_photo_thumbnail")]
    public static partial byte* PhotoThumbnail(long id, out int length);

    /// The Photos window's photos from that index on (JSON, free with Free).
    [LibraryImport(Dll, EntryPoint = "nearside_library_items")]
    public static partial byte* LibraryItems(int from);

    /// A Photos window thumbnail (JPEG bytes, free with Free), or null.
    [LibraryImport(Dll, EntryPoint = "nearside_library_thumbnail")]
    public static partial byte* LibraryThumbnail(long id, out int length);

    /// A text message picture's preview (JPEG bytes, free with Free), or null.
    [LibraryImport(Dll, EntryPoint = "nearside_sms_image")]
    public static partial byte* SmsImage(long part, out int length);

    /// A contact's picture for the Calls window (JPEG bytes, free with Free), or null.
    [LibraryImport(Dll, EntryPoint = "nearside_contact_photo")]
    public static partial byte* ContactPhoto(long id, out int length);

    /// The cover of what's playing on the phone (JPEG bytes, free with Free), or null.
    [LibraryImport(Dll, EntryPoint = "nearside_media_art")]
    public static partial byte* MediaArt(out int length);

    [LibraryImport(Dll, EntryPoint = "nearside_debug")]
    public static partial byte* Debug();

    [LibraryImport(Dll, EntryPoint = "nearside_free")]
    public static partial void Free(byte* text);

    [LibraryImport(Dll, EntryPoint = "nearside_command", StringMarshalling = StringMarshalling.Utf8)]
    public static partial void Command(string json);
}
