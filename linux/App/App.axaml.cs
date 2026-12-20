using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// The app lives in the tray: the icon opens the panel; nothing else shows unless asked for.
/// Setup opens by itself until the phone is paired.
public partial class App : Application
{
    private TrayIcon? tray;
    private PanelWindow? panel;
    private SetupWindow? setup;
    private SettingsWindow? settings;
    private Notifications? notifications;
    private CallCard? calls;
    private Video.CameraFeed? camera;
    private SystemMedia? media;
    private Dispatcher? queue;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        // Linux: Avalonia has no layout-cycle exception (#4 on Windows: WinUI's E_LAYOUTCYCLE, carried
        // on from there); its layout manager gives up on such a pass by itself and logs it.
        Dispatcher.UIThread.UnhandledException += (_, e) => Log.Error($"unhandled: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error($"unhandled: {e.ExceptionObject}");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnExplicitShutdown;
            // Linux: logging out or shutting down (the session manager asks every app to end) closes
            // the windows and ends the lifetime: quit as the tray's Quit does, not through the
            // runtime's exit (the crash at Quit).
            desktop.Exit += (_, _) => { Log.Info("quit: session ends"); Quit(); };
        }
        OnLaunched();
    }

    private void OnLaunched()
    {
        queue = Dispatcher.UIThread;
        panel = new PanelWindow();
        panel.SetupRequested += OpenSetup;
        LockedPrompt.Show = feature => panel?.ShowLocked(feature, tray!);
        panel.SetupPageRequested += OpenSetupAt;
        panel.SettingsRequested += OpenSettings;
        panel.PhoneRequested += OpenLauncher;
        panel.MessagesRequested += OpenMessages;
        panel.CallsRequested += OpenCalls;
        panel.PhotosRequested += OpenPhotos;
        panel.FilesRequested += OpenFiles;
        tray = new TrayIcon(onSelect: TogglePanel, onSettings: OpenSettings, onQuit: Quit) { OnHotKey = OpenLauncher };
        QuitOnSignals();
        if (Updates.Available) tray.OnCheckForUpdates = Updates.Check;
        tray.OnLink = OpenLink;
        tray.OnSendFiles = SendFiles;
        EngineHost.Changed += snapshot =>
        {
            tray.Update(snapshot);
            if (!snapshot.Connected) launcher?.Close(); // nothing of the phone's while it's out of reach
        };
        SingleInstance.OnShowRequested(() => queue.Post(() => panel.ShowNearTray(tray)));
        Log.Info($"started: version {Updates.Version}, build {(Updates.Build.Length > 0 ? Updates.Build : "dev")}, "
            + $"{Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "?"} session, {Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "?"}");

        var line = Arguments();
        if (DevTests.Run(line)) return; // Linux: --video-test, --sound-test (no phone needed)
        if (line.Contains("--demo"))
        {
            RunDemo(line);
            return;
        }
        notifications = new Notifications(queue);
        calls = new CallCard();
        arrival = new ArrivalCard();
        var apk = Path.Combine(AppContext.BaseDirectory, "phone-app.apk");
        try
        {
            EngineHost.Start(queue, File.Exists(apk) ? apk : null);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // Linux: a development build run before the engine was built (linux/: swift build).
            Log.Error($"the engine couldn't be loaded: {e.Message}");
            Console.Error.WriteLine($"Nearside: the engine (libNearsideBridge.so) couldn't be loaded: {e.Message}");
            Quit();
            return;
        }
        Video.VideoRouter.Install();
        Audio.SoundRouter.Install();
        Audio.MicRouter.Install();
        camera = new Video.CameraFeed(queue) { TestPattern = line.Contains("--camera-test") };
        if (AppSettings.Webcam) camera.Start(); // Settings → Phone apps → Phone camera
        media = new SystemMedia(queue);
        Updates.Start(queue, Quit);
        EngineHost.Event += (name, e) =>
        {
            if (name == "session") PhoneWindow.Route(e);
            else if (name == "openApp")
            {
                Log.Info("link: opening it");
                _ = PhoneWindow.OpenAsync(e.GetProperty("package").GetString(), e.GetProperty("activity").GetString(), e.GetProperty("label").GetString());
            }
            else if (name == "openInWindow")
            {
                _ = PhoneWindow.OpenAsync(e.GetProperty("package").GetString(), null, e.GetProperty("app").GetString(), e.GetProperty("key").GetString());
            }
            else if (name == "openLink" && e.GetProperty("url").GetString() is { } link
                     && Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                // A link shared from the phone, in the default browser (the engine checked it's a
                // web link; checked again, as it's handed to the shell).
                Log.Info("a link shared from the phone: opening it");
                Desktop.Open(uri.AbsoluteUri);
            }
        };
        PhoneAppShortcuts.Start();
        SendToPhone.Install();
        if (LinkArgument() is { } startLink) OpenLink(startLink);
        if (SendToPhone.Arguments() is { Length: > 0 } startFiles) SendFiles(startFiles);
        if (EngineHost.Current.NeedsSetup) OpenSetup();
        // --open-phone: the phone window opens once connected (for testing).
        if (line.Contains("--open-phone"))
        {
            void OpenOnce(Snapshot s)
            {
                if (!s.Connected || !s.AppLinked) return;
                EngineHost.Changed -= OpenOnce;
                if (line.Contains("--launcher")) OpenLauncher();
                else _ = PhoneWindow.OpenAsync();
            }
            EngineHost.Changed += OpenOnce;
        }
    }

    /// --demo [--setup <page> | --settings] [--muted] [--shot <file.png>]: made-up content in the panel (or a
    /// setup page, or settings);
    /// --shot saves the window as drawn, then quits. For screenshots: nothing personal shows.
    private void RunDemo(string[] line)
    {
        string? Value(string flag) => Array.IndexOf(line, flag) is var i and > 0 && i + 1 < line.Length ? line[i + 1] : null;
        var page = Value("--setup");
        // Linux: --shortcuts writes the demo's apps as desktop entries (with the setting on; point
        // XDG_DATA_HOME and XDG_CONFIG_HOME at a scratch folder to test it).
        if (line.Contains("--shortcuts")) PhoneAppShortcuts.Start();
        if (line.Contains("--shortcuts-off")) PhoneAppShortcuts.SetOn(false); // as Settings' switch: removes them all
        EngineHost.StartDemo(setup: page != null, muted: line.Contains("--muted"), away: line.Contains("--away"), photos: line.Contains("--photos"));
        // Linux: --media puts a made-up track in the desktop's media controls (MPRIS), until quit.
        if (line.Contains("--media"))
        {
            media = new SystemMedia(queue!);
            media.Update(EngineHost.Current with { Media = new NowPlaying { App = "Music", Title = "Northern Lights", Artist = "The Demo Band", Playing = true, Duration = 215, Position = 42, Can = ["next", "prev", "seek"] } });
        }
        Task saved = Task.CompletedTask;
        var shot = Value("--shot");
        if (line.Contains("--call"))
        {
            calls = new CallCard();
            EngineHost.StartDemo(setup: false); // the card shows itself on the snapshot
            if (shot != null && calls.Window is { } card) saved = Shots.SaveAsync(card, card.Content, shot);
        }
        else if (line.Contains("--arrival"))
        {
            arrival = new ArrivalCard();
            arrival.Show(EngineHost.Current.History.First(c => c.FromPhone), EngineHost.Current.PhoneName);
            if (shot != null && arrival.Window is { } card) saved = Shots.SaveAsync(card, card.Content, shot);
        }
        else if (line.Contains("--update"))
        {
            // The update window, with sample notes (nothing is fetched or installed).
            UpdateWindow.Show(new Updates.Release("0.3.3", 999, [
                "Each phone app gets its own taskbar button with its own icon, and can be pinned there.",
                "Opening an app on the phone keeps its window, with Bring Back.",
                "Typing in a phone app's window always reaches the app.",
            ]));
            if (shot != null && UpdateWindow.Current is { } update) saved = Shots.SaveAsync(update, update.Content, shot);
        }
        else if (line.Contains("--app-window"))
        {
            var window = PhoneWindow.ShowDemo("com.whatsapp", "WhatsApp");
            if (shot != null) saved = Shots.SaveAsync(window, window.Content, shot);
        }
        else if (line.Contains("--messages"))
        {
            OpenMessages();
            if (shot != null) saved = Shots.SaveAsync(messages!, messages!.Content, shot);
        }
        else if (line.Contains("--launcher"))
        {
            OpenLauncher();
            // Its apps and icons arrive just after it opens.
            if (shot != null)
            {
                saved = Task.Delay(1500).ContinueWith(_ =>
                {
                    var done = new TaskCompletionSource();
                    queue!.Post(async () =>
                    {
                        await Shots.SaveAsync(launcher!, launcher!.Content, shot);
                        done.SetResult();
                    });
                    return done.Task;
                }).Unwrap();
            }
        }
        else if (line.Contains("--settings"))
        {
            OpenSettings();
            if (shot != null) saved = Shots.SaveAsync(settings!, settings!.Content, shot);
        }
        else if (page != null)
        {
            OpenSetup();
            setup!.ShowPage(page);
            if (shot != null) saved = Shots.SaveAsync(setup, setup.Content, shot);
        }
        else
        {
            panel!.ShowNearTray(tray!);
            if (shot != null) saved = Shots.SaveAsync(panel, panel.Content, shot);
        }
        if (shot != null) saved.ContinueWith(_ => queue!.Post(Quit));
    }

    private void OpenSetup()
    {
        panel?.HidePanel();
        if (setup == null)
        {
            setup = new SetupWindow();
            setup.Closed += (_, _) => setup = null;
        }
        setup.ShowCentered();
    }

    /// Moving between the setups: the setup window at that page.
    private void OpenSetupAt(string page)
    {
        OpenSetup();
        setup!.ShowFrom(page);
    }

    private LauncherWindow? launcher;
    private MessagesWindow? messages;

    /// Windows Hello first, as for phone apps: texts, calls, photos and files work while the phone
    /// is locked. `open`: that window is open already (asked again only after a lock).
    /// Linux: the password through polkit (AuthGate), with no owner window.
    private static Task<bool> UnlockAsync(string reason, bool open) => AuthGate.AuthenticateAsync(null, opening: !open, reason);

    private async void OpenMessages()
    {
        if (!await UnlockAsync("Show your texts", messages != null)) return;
        if (messages == null)
        {
            messages = new MessagesWindow();
            LockCover.Attach(messages, "Show your texts");
            messages.Closed += (_, _) => messages = null;
        }
        messages.ShowCentered();
    }

    private CallsWindow? callsWindow;

    private async void OpenCalls()
    {
        if (!await UnlockAsync("Show your calls and contacts", callsWindow != null)) return;
        if (callsWindow == null)
        {
            callsWindow = new CallsWindow();
            LockCover.Attach(callsWindow, "Show your calls and contacts");
            callsWindow.SetupPageRequested += OpenSetupAt;
            callsWindow.Closed += (_, _) => callsWindow = null;
        }
        callsWindow.ShowCentered();
    }

    private PhotosWindow? photos;
    private FilesWindow? files;

    private async void OpenFiles()
    {
        if (!await UnlockAsync("Show your phone's files", files != null)) return;
        if (files == null)
        {
            files = new FilesWindow();
            LockCover.Attach(files, "Show your phone's files");
            files.SettingsRequested += OpenSettings;
            files.Closed += (_, _) => files = null;
        }
        files.ShowCentered();
    }

    private async void OpenPhotos()
    {
        if (!await UnlockAsync("Show your photos", photos != null)) return;
        if (photos == null)
        {
            photos = new PhotosWindow();
            LockCover.Attach(photos, "Show your photos");
            photos.Closed += (_, _) => photos = null;
        }
        photos.ShowCentered();
    }

    private void OpenLauncher()
    {
        if (!EngineHost.Current.Connected) return;
        if (!AppSettings.PhoneAppsAvailable) { LockedPrompt.Show?.Invoke("Phone apps in windows"); return; }
        if (launcher == null)
        {
            launcher = new LauncherWindow();
            launcher.Closed += (_, _) => launcher = null;
        }
        launcher.ShowCentered();
    }

    private void OpenSettings()
    {
        panel?.HidePanel();
        if (settings == null)
        {
            settings = new SettingsWindow();
            settings.SetupRequested += OpenSetup;
            settings.SetupPageRequested += OpenSetupAt;
            settings.Closed += (_, _) => settings = null;
        }
        settings.ShowCentered();
    }

    private ArrivalCard? arrival;

    /// The `nearside:` link Nearside was started with (`Nearside --link <link>`: a phone-app
    /// shortcut, or the desktop for a link), if any. Nothing else on such a command line counts.
    public static string? LinkArgument()
    {
        var args = Environment.GetCommandLineArgs();
        return args.Length == 3 && args[1] == "--link" && args[2].StartsWith("nearside:", StringComparison.OrdinalIgnoreCase) ? args[2] : null;
    }

    /// The command line's switches (--demo, --open-phone...), none when started for a link or
    /// for Send to: those come from elsewhere, and must not be able to carry switches.
    private static string[] Arguments()
    {
        var args = Environment.GetCommandLineArgs();
        return args.Length > 1 && (args[1] == "--link" || args[1] == SendToPhone.Switch) ? [] : args;
    }

    private string[]? pendingFiles;

    /// Files from Explorer's Send to: to the phone, as if dropped on the panel (which opens to
    /// show them go). Waits for the phone if it isn't connected yet, as Nearside just started.
    /// Linux: from the file manager's "Send to your phone" (SendToPhone).
    private void SendFiles(string[] paths)
    {
        if (paths.Length == 0) return;
        Log.Info($"Send to: {paths.Length} file(s) for the phone");
        if (EngineHost.Current.Connected)
        {
            EngineHost.Command("sendFiles", new { paths });
            if (tray != null) panel?.ShowNearTray(tray);
            return;
        }
        var first = pendingFiles == null;
        pendingFiles = [.. pendingFiles ?? [], .. paths];
        if (!first) return;
        void WhenConnected(Snapshot s)
        {
            if (!s.Connected || pendingFiles == null) return;
            EngineHost.Changed -= WhenConnected;
            EngineHost.Command("sendFiles", new { paths = pendingFiles });
            pendingFiles = null;
            if (tray != null) panel?.ShowNearTray(tray);
        }
        EngineHost.Changed += WhenConnected;
    }

    private string? pendingPackage;

    /// nearside://open?package=<package>: that phone app in a window, once connected (the bridge
    /// opens it only if it's one of the phone's apps).
    private void OpenLink(string link)
    {
        if (PhoneAppShortcuts.PackageFrom(link) is not { } package)
        {
            Log.Info("link: not a phone-app link; ignored");
            return;
        }
        Log.Info("link: a phone app"); // which one stays out of the log
        if (EngineHost.Current.Connected && !AppSettings.PhoneAppsAvailable) { LockedPrompt.Show?.Invoke("Phone apps in windows"); return; }
        if (EngineHost.Current.Connected && EngineHost.Current.AppLinked)
        {
            EngineHost.Command("openPackage", new { package });
            return;
        }
        var first = pendingPackage == null;
        pendingPackage = package;
        if (!first) return;
        void WhenConnected(Snapshot s)
        {
            if (!s.Connected || !s.AppLinked || pendingPackage == null) return;
            EngineHost.Changed -= WhenConnected;
            EngineHost.Command("openPackage", new { package = pendingPackage });
            pendingPackage = null;
        }
        EngineHost.Changed += WhenConnected;
    }

    private void TogglePanel()
    {
        if (panel!.IsShown) panel.HidePanel();
        else panel.ShowNearTray(tray!);
    }

    private void Quit()
    {
        tray?.Dispose();
        notifications?.Unregister();
        camera?.Dispose(); // the camera goes with the app
        Updates.Stop();
        Log.Info("quit");
        // The engine's threads (network, sound) don't end by themselves: the process does, now.
        // Linux: with _exit, not Environment.Exit. exit() runs the C library's exit handlers and
        // the Swift runtime's destructors while libdispatch's threads still run, and one of them
        // then called into torn-down code (a crash on every quit). Nothing is left to save: the
        // log is written line by line, and the engine saves its settings as they change.
        Exit(0);
    }

    /// A window close that comes from the app ending (logging out, shutting down). The reused
    /// windows hide instead of closing, but must not cancel this one: a cancelled close cancels the
    /// whole logout (KDE: "shutdown blocked", with no app named).
    public static bool EndsApp(WindowClosingEventArgs e) =>
        e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
    private static extern void Exit(int status);

    /// Linux: a stop signal (SIGTERM from logging out or `kill`, SIGINT, SIGHUP) quits as the
    /// tray's Quit does, on the UI thread, instead of the runtime's default exit (the crash above).
    private void QuitOnSignals()
    {
        foreach (var signal in new[] { System.Runtime.InteropServices.PosixSignal.SIGTERM,
                     System.Runtime.InteropServices.PosixSignal.SIGINT, System.Runtime.InteropServices.PosixSignal.SIGHUP })
        {
            signals.Add(System.Runtime.InteropServices.PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                Log.Info($"quit: {context.Signal}");
                Avalonia.Threading.Dispatcher.UIThread.Post(Quit);
            }));
        }
    }
    private readonly List<System.Runtime.InteropServices.PosixSignalRegistration> signals = [];
}
