using Avalonia.Controls;

namespace Nearside;

/// Windows Hello before phone apps show. Phone apps work while the phone is locked, and their
/// display is always unlocked, so this PC has to be the lock: by default once after each wake or
/// unlock of the PC. Where Hello can't ask (not set up), it allows, as the Mac does without Touch ID.
/// TODO(phase: lock gate): Linux has no Windows Hello. Ask through polkit (or the session's own
/// unlock), and lock on logind's Lock/PrepareForSleep signals (TrayIcon hooks them up). Until
/// then this is a stub that keeps Windows' setting and API but always allows.
internal static class AuthGate
{
    public enum Mode { Never, AfterWake, EveryOpen }

    private const string Key = "PhoneAppsAuthentication";
    private static bool unlocked;

    /// The session's lock signals couldn't be had: without them "after a wake or unlock" can't
    /// be told, so it asks every time.
    public static bool NoLockSignal { get; set; }

    /// The PC locked or went to sleep: open windows cover themselves.
    public static event Action? Locked;

    public static Mode Current
    {
        get => Enum.TryParse<Mode>(AppSettings.Get(Key), out var mode) ? mode : Mode.AfterWake;
        set => AppSettings.Set(Key, value.ToString());
    }

    public static bool IsLocked => Current != Mode.Never && !unlocked;

    public static void Lock()
    {
        unlocked = false;
        if (Current != Mode.Never) Locked?.Invoke();
    }

    /// True once the person has shown it's them (or nothing is asked). `opening`: a new app
    /// window is about to open. Stub: always true (see the TODO above).
    public static Task<bool> AuthenticateAsync(Window? window, bool opening)
    {
        unlocked = true;
        return Task.FromResult(true);
    }

    /// Asks for a change that lowers protection. Stub: always true.
    public static Task<bool> ConfirmAsync(Window? window, string reason) => Task.FromResult(true);
}
