using Windows.Security.Credentials.UI;

namespace Nearside;

/// Windows Hello before the phone's things show here: its apps, texts, calls and contacts, photos
/// and files. They all work while the phone is locked, so this PC has to be the lock: by default
/// once after each wake or unlock of the PC, and one unlock covers them all. Where Hello can't ask
/// (not set up), it asks for the Windows password (WindowsPassword), as the Mac does without Touch ID.
internal static class AuthGate
{
    public enum Mode { Never, AfterWake, EveryOpen }

    private const string Key = "PhoneAppsAuthentication";
    private static bool unlocked;
    private static (string Reason, Task<bool> Task)? asking;

    /// Windows' lock notifications couldn't be had: without them "after a wake or unlock" can't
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
    /// window is about to open.
    public static async Task<bool> AuthenticateAsync(nint window, bool opening, string reason = "Show your phone's apps")
    {
        switch (Current)
        {
            case Mode.Never: return true;
            case Mode.AfterWake when unlocked && !NoLockSignal: return true;
            case Mode.EveryOpen when unlocked && !opening: return true;
        }
        var ok = await AskAsync(window, reason);
        if (ok) unlocked = true;
        return ok;
    }

    /// Always asks: for turning the protection down in settings.
    public static Task<bool> ConfirmAsync(nint window, string reason) => AskAsync(window, reason);

    /// One prompt at a time: the same question shares the prompt up; another waits for it, then asks.
    private static async Task<bool> AskAsync(nint window, string reason)
    {
        while (asking is { } pending && !pending.Task.IsCompleted)
        {
            if (pending.Reason == reason) return await pending.Task;
            await pending.Task;
        }
        var task = Ask(window, reason);
        asking = (reason, task);
        return await task;
    }

    private static async Task<bool> Ask(nint window, string reason)
    {
        var availability = await UserConsentVerifier.CheckAvailabilityAsync();
        // The prompt belongs to a window: ours, else whatever is in front.
        var owner = window != 0 ? window : Win32.GetForegroundWindow();
        if (availability != UserConsentVerifierAvailability.Available)
        {
            // No Hello here (or it's off or busy): the Windows password instead, as the Mac asks
            // for its password without Touch ID. Only an account with no password lets you in.
            var outcome = await Task.Run(() => WindowsPassword.Ask(owner, reason));
            Log.Info($"Windows Hello can't ask ({availability}); Windows password: {outcome}");
            return outcome != WindowsPassword.Outcome.Cancelled;
        }
        var result = await UserConsentVerifierInterop.RequestVerificationForWindowAsync(owner, reason);
        return result == UserConsentVerificationResult.Verified;
    }
}

/// Covers a window of the phone's things (texts, calls, photos, files) while this PC is locked
/// for them: nothing shows until Windows Hello says it's you. Wraps the window's content.
internal static class LockCover
{
    public static void Attach(Microsoft.UI.Xaml.Window window, string reason)
    {
        var content = (Microsoft.UI.Xaml.UIElement)window.Content;
        var show = new Microsoft.UI.Xaml.Controls.Button
        {
            Content = "Show", HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
            Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"],
        };
        var cover = new Microsoft.UI.Xaml.Controls.Grid
        {
            Background = (Microsoft.UI.Xaml.Media.Brush)Microsoft.UI.Xaml.Application.Current.Resources["SolidBackgroundFillColorBaseBrush"],
            Visibility = Microsoft.UI.Xaml.Visibility.Collapsed,
            Children =
            {
                new Microsoft.UI.Xaml.Controls.StackPanel
                {
                    Spacing = 10, VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
                    HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center,
                    Children =
                    {
                        new Microsoft.UI.Xaml.Controls.TextBlock { Text = "Locked", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center },
                        new Microsoft.UI.Xaml.Controls.TextBlock { Text = "This PC locked or slept since this was open.", FontSize = 12,
                            Foreground = Blocks.Secondary, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Center },
                        show,
                    },
                },
            },
        };
        window.Content = new Microsoft.UI.Xaml.Controls.Grid { Children = { content, cover } };
        show.Click += async (_, _) =>
        {
            var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(window.AppWindow.Id);
            if (await AuthGate.AuthenticateAsync(hwnd, opening: false, reason)) cover.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        };
        void Lock() => cover.Visibility = AuthGate.IsLocked ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
        AuthGate.Locked += Lock;
        window.Closed += (_, _) => AuthGate.Locked -= Lock;
    }
}
