using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Nearside.Engine;

namespace Nearside;

/// Nearside's settings, in sections. Only what works on Windows so far is here (the Linux twin keeps Windows' rows): settings for calls,
/// text messages, photos and phone apps arrive with those features.
public sealed class SettingsWindow : Window
{
    // Features: each one's own switch (what the panel shows and Nearside does).
    private readonly Choice clipboard = new()
    {
        Title = "Clipboard",
        Text = "Copy on one device, paste on the other, with a history in the panel.",
    };
    private readonly Choice mirror = new()
    {
        Title = "Notifications",
        Text = "Your phone's notifications on this PC and in the panel. Clearing one here dismisses it on the phone.",
    };
    private readonly Choice texts = new()
    {
        Title = "Text messages",
        Text = "Read and send SMS in the Messages window. RCS chats stay in Google Messages.",
    };
    private readonly Choice calls = new()
    {
        Title = "Calls",
        Text = "Answer or decline phone and app calls here.",
    };
    private readonly Choice ring = new()
    {
        Title = "Ring on this PC",
        Text = "A soft ring while a call comes in.",
    };
    private readonly Choice nowPlaying = new()
    {
        Title = "Now playing",
        Text = "What's playing on the phone, in the panel, with play, pause and skip.",
    };
    private readonly Choice mediaKeys = new()
    {
        Title = "Use this PC's media keys and media controls",
        // Linux: the desktop's media controls (MPRIS), where Windows has its own.
        Text = "While your phone plays, the play and skip keys and the desktop's media controls control it. A minute after it stops, they're this PC's again.",
    };
    private readonly Choice screenshots = new()
    {
        Title = "New phone screenshots go to this PC",
        Text = "Each one lands in Downloads.",
    };
    private readonly Choice recentPhotos = new()
    {
        Title = "Photos",
        Text = "The phone's newest photos in the panel, while it's open. Click one to open it here.",
    };
    private readonly Choice screenshotsToPhone = new()
    {
        Title = "PC screenshots go to the phone",
        Text = "Into Pictures/Nearside, where the phone's gallery shows them.",
    };
    private readonly ComboBox historyLimit = new() { MinWidth = 130 };
    private readonly ComboBox hello = new() { MinWidth = 220 };
    private readonly ComboBox frameRate = new() { MinWidth = 130 };
    private readonly ComboBox quality = new() { MinWidth = 130 };
    private readonly ComboBox fileDrags = new() { MinWidth = 220 };
    /// What may drag out of the Files window, and what each choice risks.
    private static readonly (string Value, string Title, string Detail)[] FileDragChoices =
    [
        // Linux: Linux has no downloaded-file mark (Windows' Mark of the Web), so the risks are said plainly.
        ("safe", "Pictures, music, video, text", "Other files are saved with right-click."),
        ("documents", "Also PDFs and Office files", "Not as safe: a harmful document opens with no warning that it came from your phone."),
        ("all", "All files", "Not safe: dragged installers, scripts and archives can be run straight away, with no warning that they came from your phone."),
    ];
    /// PhoneQuality's choices, names and what each does (as the Mac says it).
    private static readonly (string Value, string Title, string Detail)[] Qualities =
    [
        ("auto", "Automatic", "Detail follows your Wi-Fi."),
        ("sharper", "Sharper", "More detail at half the frame rate. For reading and photos."),
        ("smoother", "Smoother", "Less detail, so fewer stalls. Best on busy Wi-Fi."),
    ];
    private readonly NotificationApps notificationApps;
    private Control? settingsPage;
    /// The tab shown, kept between openings.
    private const string TabKey = "SettingsTab";
    private static readonly int[] FrameRates = [60, 90, 120];
    private readonly ComboBox cameraSide = new() { MinWidth = 130, ItemsSource = new[] { "Back", "Front" } };
    private readonly ComboBox motion = new() { MinWidth = 130, ItemsSource = new[] { "Smooth", "Responsive" } };
    private readonly ComboBox sound = new() { MinWidth = 150, ItemsSource = new[] { "On this PC", "On your phone" } };
    private readonly ComboBox keyboardLayout = new() { MinWidth = 180 };
    private readonly ComboBox returnAfter = new() { MinWidth = 150 };
    private static readonly int[] ReturnMinutes = [0, 5, 15, 30, 60];
    private readonly Button launcherShortcut = new() { MinWidth = 110 };
    private readonly Choice microphone = new()
    {
        Title = "Use this PC's microphone",
        Text = "While an app in a window records, for a call or a voice message. Off: it records from your phone.",
    };
    private readonly Choice webcam = new()
    {
        Title = "Use your phone as a webcam",
        // Linux: no Camera app; Linux's video apps and browsers list it the same way.
        Text = "\u201CNearside Camera\u201D in Zoom, OBS, video call apps and browsers. The phone's camera is on only while an app uses it.",
    };
    private readonly Choice automaticUpdates = new()
    {
        Title = "Check for updates automatically",
        Text = "A minute after Nearside starts, then once a day. You choose when to install.",
    };
    private readonly ComboBox notificationClick = new() { MinWidth = 150, ItemsSource = new[] { "On this PC", "On your phone" } };
    private static readonly string[] HelloModes = ["Never", "After this PC wakes or unlocks", "Every time a window opens"];
    private readonly Choice startup = new()
    {
        Title = "Start at sign-in",
        Text = "Start Nearside when you sign in, so syncing is always on.",
    };
    private readonly Choice arrival = new()
    {
        Title = "Show a card when a clip arrives",
        Text = "A small card in the screen's corner for a few seconds, with the start of what was copied on your phone.",
    };
    private readonly Choice startMenu = new()
    {
        // Linux: the desktop's application menu (.desktop files), where Windows has the Start menu.
        Title = "Phone apps in the application menu",
        Text = "A shortcut for each app on your phone, in \u201CNearside Phone Apps\u201D: search for an app in the menu to open it in a window.",
    };
    private readonly Choice enterSends = new()
    {
        Title = "Enter sends messages",
        Text = "In chat apps like WhatsApp and Messenger, Enter taps the app's Send button; Shift+Enter makes a new line. Your phone looks at the box you're typing in to find the button, and nothing else.",
    };
    private readonly Choice toast = new()
    {
        Title = "Hide “pasted from your clipboard” on the phone",
        Text = "Android's own phone-wide switch: with it off, you also won't see when other apps read your clipboard.",
    };
    private readonly Choice sharedPhone = new()
    {
        Title = "Use this phone on several computers at once (experimental)",
        Text = "Applies to every computer paired with this phone, and to all their windows and sessions. Off, the phone works with one computer at a time. While it's on, Nearside logs more about it, so problems can be found.",
    };
    private readonly TextBlock alsoConnected = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private Border? alsoConnectedRow;
    private readonly Choice battery = new()
    {
        Title = "Notify when the battery is low",
        Text = "Once, at 20%, unless it's charging.",
    };
    private readonly TextBlock pairedWith = new() { FontSize = 13 };
    private readonly TextBlock appLinked = new() { FontSize = 13 };
    private readonly Button forget = new() { Content = "Set up a phone again…" };
    private static readonly int[] Limits = [50, 200, 500];

    /// The user asked to set up a phone again (after forgetting this one).
    public event Action? SetupRequested;
    /// Moving between the setups: the setup window at "phone" (Get more features) or "simplePair".
    public event Action<string>? SetupPageRequested;
    /// Locked in the simple setup: shown with "Needs Wireless debugging" and their controls off.
    private readonly LockableSection phoneAppsSection, phoneFilesSection, cameraSection;
    private Border? simpleRow, fullRow, clickRow, clickLockedRow, simpleSharingRow;

    public SettingsWindow()
    {
        phoneAppsSection = new LockableSection("Phone apps", GetMoreFeatures);
        phoneFilesSection = new LockableSection("Files on your phone", GetMoreFeatures);
        cameraSection = new LockableSection("Phone camera", GetMoreFeatures);
        toast.UnlockRequested += GetMoreFeatures;
        notificationApps = new NotificationApps(open => Content = open ? notificationApps!.Page : settingsPage);
        Title = "Nearside settings";
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        mirror.Toggled += on => EngineHost.Command("set", new { key = "mirrorNotifications", value = on });
        clipboard.Toggled += on => EngineHost.Command("set", new { key = "clipboardSync", value = on });
        texts.Toggled += on => EngineHost.Command("set", new { key = "textMessages", value = on });
        calls.Toggled += on => EngineHost.Command("set", new { key = "showCalls", value = on });
        ring.Toggled += on => EngineHost.Command("set", new { key = "ringHere", value = on });
        nowPlaying.Toggled += on => EngineHost.Command("set", new { key = "mediaControls", value = on });
        mediaKeys.Toggled += on => EngineHost.Command("set", new { key = "mediaKeys", value = on });
        screenshots.Toggled += on => EngineHost.Command("set", new { key = "screenshotsToPC", value = on });
        recentPhotos.Toggled += on => EngineHost.Command("set", new { key = "recentPhotos", value = on });
        screenshotsToPhone.Toggled += on => EngineHost.Command("set", new { key = "screenshotsToPhone", value = on });
        startup.Toggled += on => Startup.IsOn = on;
        startMenu.IsOn = PhoneAppShortcuts.On;
        enterSends.IsOn = EngineHost.Current.Settings.EnterSends;
        enterSends.Toggled += on => EngineHost.Command("set", new { key = "enterSends", value = on });
        startMenu.Toggled += PhoneAppShortcuts.SetOn;
        arrival.IsOn = ArrivalCard.On;
        arrival.Toggled += on => ArrivalCard.On = on;
        toast.Toggled += on => EngineHost.Command("setClipboardToastHidden", new { hidden = on });
        battery.Toggled += on => EngineHost.Command("set", new { key = "lowBatteryAlert", value = on });
        sharedPhone.Toggled += on => { if (on != (EngineHost.Current.SharedPhone ?? false)) EngineHost.Command("setSharedPhone", new { on }); };
        foreach (var limit in Limits) historyLimit.Items.Add($"{limit} items");
        historyLimit.SelectionChanged += (_, _) =>
        {
            var limit = Limits[Math.Max(0, historyLimit.SelectedIndex)];
            if (limit != EngineHost.Current.Settings.HistoryLimit) EngineHost.Command("set", new { key = "historyLimit", value = limit });
        };
        foreach (var fps in FrameRates) frameRate.Items.Add($"{fps} fps");
        frameRate.SelectedIndex = Math.Max(0, Array.IndexOf(FrameRates, EngineHost.Current.Settings.FrameRate));
        frameRate.SelectionChanged += (_, _) =>
            EngineHost.Command("set", new { key = "frameRate", value = FrameRates[Math.Max(0, frameRate.SelectedIndex)] });
        foreach (var q in Qualities) quality.Items.Add(q.Title);
        quality.SelectedIndex = Math.Max(0, Array.FindIndex(Qualities, q => q.Value == EngineHost.Current.Settings.Quality));
        string QualityDetail() => Qualities[Math.Max(0, quality.SelectedIndex)].Detail + " For windows opened from now on.";
        var qualityRow = Row("Quality", QualityDetail(), quality);
        // The row's second line says what the chosen one does.
        var qualityDetail = (TextBlock)((StackPanel)((Grid)qualityRow.Child!).Children[0]).Children[1];
        quality.SelectionChanged += (_, _) =>
        {
            EngineHost.Command("set", new { key = "quality", value = Qualities[Math.Max(0, quality.SelectedIndex)].Value });
            qualityDetail.Text = QualityDetail();
        };
        foreach (var c in FileDragChoices) fileDrags.Items.Add(c.Title);
        fileDrags.SelectedIndex = Math.Max(0, Array.FindIndex(FileDragChoices, c => c.Value == AppSettings.FileDrags));
        string FileDragDetail() => FileDragChoices[Math.Max(0, fileDrags.SelectedIndex)].Detail;
        var fileDragsRow = Row("Files you can drag out", FileDragDetail(), fileDrags);
        var fileDragsDetail = (TextBlock)((StackPanel)((Grid)fileDragsRow.Child!).Children[0]).Children[1];
        fileDrags.SelectionChanged += (_, _) =>
        {
            AppSettings.FileDrags = FileDragChoices[Math.Max(0, fileDrags.SelectedIndex)].Value;
            fileDragsDetail.Text = FileDragDetail();
        };
        notificationClick.SelectedIndex = AppSettings.NotificationClickOpensHere ? 0 : 1;
        notificationClick.SelectionChanged += (_, _) => AppSettings.NotificationClickOpensHere = notificationClick.SelectedIndex != 1;
        cameraSide.SelectedIndex = Video.CameraFeed.Front ? 1 : 0;
        cameraSide.SelectionChanged += (_, _) => Video.CameraFeed.Front = cameraSide.SelectedIndex == 1;
        webcam.IsOn = AppSettings.Webcam;
        webcam.Toggled += Video.CameraFeed.SetOn;
        if (!Video.CameraFeed.Supported)
        {
            webcam.IsOn = false;
            webcam.CanChange = false;
            // Linux: the camera is a v4l2loopback device (linux/modprobe; see linux/PORTING.md).
            webcam.Text = "Needs the Nearside Camera device (v4l2loopback), installed once with sudo.";
            cameraSide.IsEnabled = false;
        }
        automaticUpdates.IsOn = AppSettings.AutomaticUpdates;
        automaticUpdates.Toggled += on => AppSettings.AutomaticUpdates = on;
        motion.SelectedIndex = AppSettings.Smooth ? 0 : 1;
        string MotionDetail() => motion.SelectedIndex == 1
            ? "Less delay; some frames are skipped when Wi-Fi is uneven."
            : "Frames shown evenly, with only as much delay as the connection needs. For windows opened from now on.";
        var motionRow = Row("Motion", MotionDetail(), motion);
        var motionDetail = (TextBlock)((StackPanel)((Grid)motionRow.Child!).Children[0]).Children[1];
        motion.SelectionChanged += (_, _) =>
        {
            AppSettings.Smooth = motion.SelectedIndex != 1;
            motionDetail.Text = MotionDetail();
        };
        sound.SelectedIndex = EngineHost.Current.Settings.SoundHere ? 0 : 1;
        sound.SelectionChanged += (_, _) =>
        {
            var here = sound.SelectedIndex != 1;
            if (here != EngineHost.Current.Settings.SoundHere) EngineHost.Command("set", new { key = "soundHere", value = here });
            microphone.CanChange = here;
        };
        microphone.IsOn = EngineHost.Current.Settings.Microphone;
        microphone.CanChange = EngineHost.Current.Settings.SoundHere;
        microphone.Toggled += on => EngineHost.Command("set", new { key = "microphone", value = on });
        // The phone's own layouts, once it answers; the chosen one stays listed meanwhile.
        keyboardLayout.Items.Add("Same as this PC");
        if (AppSettings.KeyboardLayout.Length > 0) keyboardLayout.Items.Add(AppSettings.KeyboardLayout);
        keyboardLayout.SelectedIndex = AppSettings.KeyboardLayout.Length > 0 ? 1 : 0;
        keyboardLayout.SelectionChanged += (_, _) =>
        {
            if (fillingLayouts || keyboardLayout.SelectedIndex < 0) return;
            var chosen = keyboardLayout.SelectedIndex == 0 ? "" : keyboardLayout.SelectedItem as string ?? "";
            if (chosen != AppSettings.KeyboardLayout) AppSettings.KeyboardLayout = chosen;
        };
        foreach (var minutes in ReturnMinutes) returnAfter.Items.Add(minutes == 0 ? "Never" : $"After {minutes} minutes");
        returnAfter.SelectedIndex = Math.Max(0, Array.IndexOf(ReturnMinutes, AppSettings.ReturnAfterMinutes));
        returnAfter.SelectionChanged += (_, _) => AppSettings.ReturnAfterMinutes = ReturnMinutes[Math.Max(0, returnAfter.SelectedIndex)];
        // The launcher's shortcut: click, then press the new one (Esc cancels).
        launcherShortcut.Content = LauncherShortcut.Current.Title;
        launcherShortcut.Click += (_, _) => { recording = !recording; launcherShortcut.Content = recording ? "Type a shortcut…" : LauncherShortcut.Current.Title; };
        launcherShortcut.LostFocus += (_, _) => { recording = false; launcherShortcut.Content = LauncherShortcut.Current.Title; };
        // Linux: a tunnelling KeyDown (WinUI's PreviewKeyDown), so Space doesn't click the button.
        launcherShortcut.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == Key.Escape) { recording = false; launcherShortcut.Content = LauncherShortcut.Current.Title; return; }
            if (LauncherShortcut.From(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Control), e.KeyModifiers.HasFlag(KeyModifiers.Alt),
                    e.KeyModifiers.HasFlag(KeyModifiers.Shift)) is not { } shortcut) return; // needs Ctrl or Alt with a key
            SetLauncherShortcut(shortcut);
        }, RoutingStrategies.Tunnel);
        var resetShortcut = new Button { Content = new FontIcon { Glyph = "\uE7A7", FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6) };
        ToolTip.SetTip(resetShortcut, "Back to Ctrl+Alt+N");
        resetShortcut.Click += (_, _) => SetLauncherShortcut(LauncherShortcut.Default);
        // Linux: kglobalaccel holds the shortcut; without it (not KDE), the desktop's own settings do.
        launcherShortcut.IsEnabled = resetShortcut.IsEnabled = GlobalShortcut.Available;
        launcherControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { launcherShortcut, resetShortcut } };
        launcherDetail = new TextBlock();
        foreach (var mode in HelloModes) hello.Items.Add(mode);
        hello.SelectedIndex = (int)AuthGate.Current;
        hello.SelectionChanged += async (_, _) =>
        {
            var wanted = (AuthGate.Mode)Math.Max(0, hello.SelectedIndex);
            if (wanted == AuthGate.Current) return;
            // Less protection only with Hello's say-so.
            if (wanted < AuthGate.Current
                && !await AuthGate.ConfirmAsync(this, "Change when Nearside asks for your password"))
            {
                hello.SelectedIndex = (int)AuthGate.Current;
                return;
            }
            AuthGate.Current = wanted;
        };
        forget.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Owner = this,
                Title = $"Forget {EngineHost.Current.PhoneName}?",
                Content = "This PC stops syncing with it until you set it up again.",
                PrimaryButtonText = "Forget",
                CloseButtonText = "Cancel",
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            EngineHost.Command("resetSetup");
            Close();
            SetupRequested?.Invoke();
        };

        // Tabs, the same as the Mac's (SettingsTab in SettingsView.swift): one short page each.
        StackPanel Page() => new() { Spacing = 8, Margin = new Thickness(28, 8, 28, 28), MaxWidth = 720 };
        var general = Page();
        var notifications = Page();
        var sharing = Page();
        var phoneApps = Page();
        var phone = Page();
        var help = Page();
        var page = general;
        page.Children.Add(Header("Features"));
        page.Children.Add(clipboard);
        page.Children.Add(mirror);
        page.Children.Add(recentPhotos);
        page.Children.Add(texts);
        page.Children.Add(calls);
        page.Children.Add(nowPlaying);
        page.Children.Add(new TextBlock
        {
            Text = "Turned off, a feature leaves the panel and nothing of it crosses between your devices.",
            FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 0),
        });
        page = notifications;
        page.Children.Add(Header("Notifications"));
        page.Children.Add(notificationApps.Entry);
        clickRow = Row("Clicking a notification opens it", "Either way, “Open on PC” in a notification opens it in a window here.", notificationClick);
        page.Children.Add(clickRow);
        var clickMore = new Button { Content = "Get More Features…" };
        clickMore.Click += (_, _) => GetMoreFeatures();
        clickLockedRow = Row("Clicking a notification opens it on your phone", "Opening it here, in a window, needs Wireless debugging.", clickMore);
        page.Children.Add(clickLockedRow);
        page.Children.Add(Header("Calls"));
        page.Children.Add(ring);
        page.Children.Add(Header("Now playing"));
        page.Children.Add(mediaKeys);
        page = sharing;
        page.Children.Add(Header("Screenshots"));
        page.Children.Add(screenshots);
        page.Children.Add(screenshotsToPhone);
        phoneAppsSection.Body.Children.Add(startMenu);
        phoneAppsSection.Body.Children.Add(enterSends);
        phoneAppsSection.Body.Children.Add(motionRow);
        phoneAppsSection.Body.Children.Add(qualityRow);
        phoneAppsSection.Body.Children.Add(Row("Frame rate", "Above 60, scrolling is smoother on a fast screen; it needs good Wi-Fi and Android 14 or later. For windows opened from now on.", frameRate));
        phoneAppsSection.Body.Children.Add(Row("Play sound", "For windows opened from now on.", sound));
        phoneAppsSection.Body.Children.Add(microphone);
        phoneAppsSection.Body.Children.Add(Row("Keyboard layout", "The layout phone apps use for what you type here.", keyboardLayout));
        phoneAppsSection.Body.Children.Add(Row("Return hidden apps to the phone", "When a window stays minimised that long, its app goes back to your phone.", returnAfter));
        var launcherRow = Row("Open the launcher", LauncherHint, launcherControls);
        launcherDetail = (TextBlock)((StackPanel)((Grid)launcherRow.Child!).Children[0]).Children[1];
        phoneAppsSection.Body.Children.Add(launcherRow);
        page = general;
        // Every setup: texts, calls, photos and files show here as phone apps do.
        page.Children.Add(Header("Privacy"));
        // Linux: polkit asks for the user's password, where Windows has Windows Hello.
        page.Children.Add(Row("Ask for your password", "Your texts, calls, photos, files and phone apps work while your phone is locked, so this PC asks before showing them.", hello));
        page = phoneApps;
        page.Children.Add(phoneAppsSection.Panel);
        phoneFilesSection.Body.Children.Add(fileDragsRow);
        page = sharing;
        page.Children.Add(phoneFilesSection.Panel);
        cameraSection.Body.Children.Add(webcam);
        cameraSection.Body.Children.Add(Row("Camera", "Apps on this PC can use your phone as a webcam: choose \u201CNearside Camera\u201D. The back camera is the better one; this takes effect the next time an app starts it.", cameraSide));
        page = phoneApps;
        page.Children.Add(cameraSection.Panel);
        page = sharing;
        page.Children.Add(Header("Clipboard"));
        page.Children.Add(Row("Keep in history", "Older items are removed as new ones arrive.", historyLimit));
        page.Children.Add(arrival);
        page.Children.Add(toast);
        page = phone;
        page.Children.Add(Header("Phone"));
        page.Children.Add(Row("Paired with", null, pairedWith));
        page.Children.Add(Row("Phone app", null, appLinked));
        var getMore = new Button { Content = "Get More Features…" };
        getMore.Click += (_, _) => GetMoreFeatures();
        simpleRow = Row("Without Wireless debugging", LockedFeatures.Explanation, getMore);
        page.Children.Add(simpleRow);
        var useSimple = new Button { Content = "Use Without Wireless Debugging…" };
        useSimple.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                Owner = this,
                Title = "Use fewer features, without Wireless debugging?",
                Content = "Without Wireless debugging, Nearside needs no developer options, but leaves out phone apps in windows, call sound on this PC, the phone's files and the webcam."
                    + (EngineHost.Current.HasDirectPairing ? "" : " Your phone scans a code to pair for it."),
                PrimaryButtonText = "Switch",
                CloseButtonText = "Cancel",
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (EngineHost.Current.HasDirectPairing) { EngineHost.Command("useSimpleSetup"); return; }
            Close();
            SetupPageRequested?.Invoke("simplePair");
        };
        fullRow = Row("With Wireless debugging", "Without it, Nearside needs no developer options, but leaves out phone apps in windows, call sound on this PC, the phone's files and the webcam.", useSimple);
        page.Children.Add(fullRow);
        page.Children.Add(battery);
        page.Children.Add(sharedPhone);
        simpleSharingRow = Row("Several computers", "Every computer paired this way can use the phone at once.", new TextBlock());
        page.Children.Add(simpleSharingRow);
        alsoConnectedRow = Row("Also connected", null, alsoConnected);
        page.Children.Add(alsoConnectedRow);
        page.Children.Add(Row("Use another phone, or pair again", null, forget));
        page = help;
        // Short guides on the website: setup on some phones, and fixing common problems.
        page.Children.Add(Header("Guides"));
        foreach (var guide in EngineHost.Current.Guides)
        {
            var open = new Button { Content = "Open" };
            ToolTip.SetTip(open, "Opens in your browser");
            open.Click += (_, _) => Desktop.Open(guide.Url);
            page.Children.Add(Row(guide.Title, guide.Summary, open));
        }
        page = general;
        page.Children.Add(Header("General"));
        page.Children.Add(startup);
        // The version, and checking for a newer one now (as the tray menu's Check for updates).
        var checkUpdates = new Button { Content = "Check for Updates", IsEnabled = Updates.Available };
        checkUpdates.Click += (_, _) => Updates.Check();
        page.Children.Add(Row($"Nearside {(Updates.Build.Length > 0 ? Updates.Version : "(development build)")}",
            // Linux: no installing in place yet (Updates.Install opens the release's page).
            Updates.Available ? "New versions are offered with a link to download them." : "Development builds don't update themselves.", checkUpdates));
        if (Updates.Available) page.Children.Add(automaticUpdates);
        page = help;
        page.Children.Add(Header("Bug reports"));
        var saveLogs = new Button { Content = "Save Logs" };
        saveLogs.Click += async (_, _) =>
        {
            saveLogs.IsEnabled = false;
            saveLogs.Content = "Saving…";
            try { await SaveLogsAsync(); }
            finally { saveLogs.Content = "Save Logs"; saveLogs.IsEnabled = true; }
        };
        page.Children.Add(Row("Logs for a bug report",
            "What Nearside did recently on this PC and the phone: connection steps, app and device names. Never your messages, notifications or clipboard. Attach the file to your GitHub issue.", saveLogs));
        // The clipboard first, then screenshots and files, as on the Mac.
        var shots = sharing.Children.Take(4).ToList();
        foreach (var shot in shots) sharing.Children.Remove(shot);
        foreach (var shot in shots) sharing.Children.Add(shot);
        var pages = new (string Title, string Glyph, StackPanel Page)[]
        {
            ("General", "\uE713", general), ("Notifications", "\uEA8F", notifications), ("Sharing", "\uE8C8", sharing),
            ("Phone apps", "\uF0E2", phoneApps), ("Phone", "\uE8EA", phone), ("Help", "\uE897", help),
        };
        var scroller = new ScrollViewer();
        var tabs = new SelectorBar { Margin = new Thickness(20, 12, 20, 4) };
        // Linux: SelectorBarItem has no Icon; the glyph goes before the title.
        foreach (var (title, glyph, _) in pages)
            tabs.Items.Add(new SelectorBarItem
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new FontIcon { Glyph = glyph, FontSize = 16, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } },
                },
            });
        var shown = int.TryParse(AppSettings.Get(TabKey), out var saved) && saved >= 0 && saved < pages.Length ? saved : 0;
        tabs.SelectedIndex = shown;
        scroller.Content = pages[shown].Page;
        tabs.SelectionChanged += (_, _) =>
        {
            var index = Math.Max(0, tabs.SelectedIndex);
            scroller.Content = pages[index].Page;
            scroller.Offset = default;
            AppSettings.Set(TabKey, index.ToString());
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(tabs);
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);
        settingsPage = root;
        Content = settingsPage;
        if (EngineHost.IsDemo && Environment.GetCommandLineArgs().Contains("--apps")) notificationApps.Open(); // its screenshot

        EngineHost.Changed += Render;
        EngineHost.Event += OnEvent;
        Closed += (_, _) => { EngineHost.Changed -= Render; EngineHost.Event -= OnEvent; notificationApps.Detach(); };
        Render(EngineHost.Current);
    }

    private bool recording, layoutsAsked, fillingLayouts;
    private readonly StackPanel launcherControls;
    private TextBlock launcherDetail;
    /// Linux: without kglobalaccel, the desktop's own shortcut settings bind `Nearside --launcher`.
    private static string LauncherHint => GlobalShortcut.Available
        ? "From anywhere. Use Ctrl or Alt with a key. It's also in System Settings, Shortcuts."
        : "Not on this desktop: bind the command \u201CNearside --launcher\u201D to a key in its shortcut settings.";

    /// Linux: through KDE's kglobalaccel (GlobalShortcut), where Windows has TrayIcon.RegisterLauncherShortcut.
    private async void SetLauncherShortcut(LauncherShortcut shortcut)
    {
        var previous = LauncherShortcut.Current;
        LauncherShortcut.Current = shortcut;
        recording = false;
        launcherShortcut.Content = shortcut.Title;
        if (!await GlobalShortcut.ChangeAsync(shortcut))
        {
            // Another app has it: keep the one that works.
            LauncherShortcut.Current = previous;
            await GlobalShortcut.ChangeAsync(previous);
            launcherDetail.Text = $"{shortcut.Title} is taken by another app. Try another.";
        }
        else launcherDetail.Text = LauncherHint;
        launcherShortcut.Content = LauncherShortcut.Current.Title;
    }

    /// The phone's keyboard layouts arrived: the choice lists them.
    private void OnEvent(string name, System.Text.Json.JsonElement e)
    {
        if (name != "keyboardLayouts" || !e.TryGetProperty("layouts", out var list)) return;
        var layouts = list.EnumerateArray().Select(l => l.GetString() ?? "").Where(l => l.Length > 0).ToList();
        var chosen = AppSettings.KeyboardLayout;
        if (chosen.Length > 0 && !layouts.Contains(chosen)) layouts.Insert(0, chosen);
        fillingLayouts = true;
        keyboardLayout.Items.Clear();
        keyboardLayout.Items.Add("Same as this PC");
        foreach (var layout in layouts) keyboardLayout.Items.Add(layout);
        keyboardLayout.SelectedIndex = chosen.Length > 0 ? keyboardLayout.Items.IndexOf(chosen) : 0;
        fillingLayouts = false;
    }

    public void ShowCentered()
    {
        Width = 780;
        Height = 740;
        Show();
        Activate();
    }

    private void Render(Snapshot s)
    {
        mirror.IsOn = s.Settings.MirrorNotifications;
        clipboard.IsOn = s.Settings.ClipboardSync;
        texts.IsOn = s.Settings.TextMessages;
        calls.IsOn = s.Settings.ShowCalls;
        calls.CanChange = s.Settings.MirrorNotifications; // calls come from the phone's call notification
        ring.IsOn = s.Settings.RingHere;
        ring.CanChange = s.Settings.MirrorNotifications && s.Settings.ShowCalls;
        historyLimit.IsEnabled = arrival.CanChange = s.Settings.ClipboardSync;
        notificationApps.Render(s);
        notificationClick.IsEnabled = s.Settings.MirrorNotifications;
        screenshots.IsOn = s.Settings.ScreenshotsToPC;
        recentPhotos.IsOn = s.Settings.RecentPhotos;
        screenshotsToPhone.IsOn = s.Settings.ScreenshotsToPhone;
        battery.IsOn = s.Settings.LowBatteryAlert;
        nowPlaying.IsOn = s.Settings.MediaControls;
        mediaKeys.IsOn = s.Settings.MediaKeys;
        mediaKeys.CanChange = s.Settings.MediaControls;
        startup.IsOn = Startup.IsOn;
        microphone.IsOn = s.Settings.Microphone;
        if (s.Connected && !layoutsAsked && !s.Locked.Contains("phoneApps"))
        {
            layoutsAsked = true;
            EngineHost.Command("keyboardLayouts");
        }
        var limit = Array.IndexOf(Limits, s.Settings.HistoryLimit);
        if (limit >= 0 && historyLimit.SelectedIndex != limit) historyLimit.SelectedIndex = limit;
        // The phone's own switch: shown once the connected phone has said how it's set.
        var simple = s.ConnectionMode == "direct";
        toast.IsVisible = s.Connected && (s.ClipboardToastHidden != null || simple);
        toast.Locked = simple;
        clipboard.Text = simple
            ? "Copy here, paste on your phone. From the phone, share text to Nearside; picking up what you copy there needs Wireless debugging."
            : "Copy on one device, paste on the other, with a history in the panel.";
        toast.IsOn = s.ClipboardToastHidden ?? false;
        pairedWith.Text = s.NeedsSetup ? "Nothing yet" : s.PhoneName;
        if (simpleRow != null) simpleRow.IsVisible = !s.NeedsSetup && simple;
        if (fullRow != null) fullRow.IsVisible = !s.NeedsSetup && !simple;
        phoneAppsSection.SetLocked(s.Locked.Contains("phoneApps"));
        phoneFilesSection.SetLocked(s.Locked.Contains("files"));
        cameraSection.SetLocked(s.Locked.Contains("webcam"));
        appLinked.Text = !s.Connected ? "Not connected" : s.AppLinked ? "Linked" : "Not linked";
        forget.IsEnabled = !s.NeedsSetup;
        // Kept on the phone: the same switch shows on every computer paired with it.
        sharedPhone.IsOn = s.SharedPhone ?? false;
        sharedPhone.CanChange = s.Connected && s.SharedPhone != null;
        sharedPhone.IsVisible = !(s.NeedsSetup || s.ConnectionMode == "direct");
        if (simpleSharingRow != null) simpleSharingRow.IsVisible = !s.NeedsSetup && s.ConnectionMode == "direct";
        var phoneApps = !s.Locked.Contains("phoneApps");
        if (clickRow != null) clickRow.IsVisible = phoneApps;
        if (clickLockedRow != null) clickLockedRow.IsVisible = !phoneApps;
        alsoConnected.Text = string.Join(", ", s.OtherComputers);
        if (alsoConnectedRow != null)
            alsoConnectedRow.IsVisible = s.SharedPhone == true && s.OtherComputers.Count > 0;
    }

    /// The app's log, headed by how it's set up and connected now, into a file the user picks.
    /// Linux: Avalonia's save dialog (the desktop's own through its portal); where there is none,
    /// straight into Documents.
    private async Task SaveLogsAsync()
    {
        var name = $"Nearside logs {DateTime.Now:yyyy-MM-dd}";
        string? path;
        if (StorageProvider.CanSave)
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                SuggestedFileName = name,
                DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType("Text") { Patterns = ["*.txt"] }],
            });
            if (file == null) return;
            path = file.TryGetLocalPath();
            file.Dispose();
        }
        else path = null;
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), name + ".txt");
        string header;
        unsafe
        {
            var p = Native.Diagnostics($"Nearside {(Updates.Build.Length > 0 ? Updates.Version : "(development build)")} for Linux");
            try { header = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)p) ?? ""; }
            finally { Native.Free(p); }
        }
        var text = header + Environment.NewLine + Environment.NewLine + "== This PC ==" + Environment.NewLine + await Task.Run(Log.ReadAll);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"logs: couldn't save ({e.GetType().Name}: {e.Message})");
            return;
        }
        // The phone's logs come after (up to 30 seconds): the bridge appends them, then says so.
        var done = new TaskCompletionSource();
        void OnEvent(string name, System.Text.Json.JsonElement e)
        {
            if (name == "logsSaved" && e.TryGetProperty("path", out var p) && p.GetString() == path) done.TrySetResult();
        }
        EngineHost.Event += OnEvent;
        try
        {
            EngineHost.Command("appendPhoneLogs", new { path });
            await Task.WhenAny(done.Task, Task.Delay(40_000));
        }
        finally { EngineHost.Event -= OnEvent; }
        Log.Info("logs saved for a bug report");
        Desktop.Reveal(path);
    }

    /// To the Wireless debugging steps (the phone stays paired).
    private void GetMoreFeatures()
    {
        EngineHost.Command("useWirelessDebugging");
        Close();
        SetupPageRequested?.Invoke("phone");
    }

    /// A section that the simple setup doesn't have: its header, a lock row while locked, and
    /// its controls (off while locked).
    private sealed class LockableSection
    {
        public readonly StackPanel Panel = new() { Spacing = 8 };
        public readonly StackPanel Body = new() { Spacing = 8 };
        private readonly Border lockRow;
        private readonly ContentControl holder;

        public LockableSection(string header, Action getMore)
        {
            var button = new Button { Content = "Get More Features…" };
            button.Click += (_, _) => getMore();
            lockRow = Row("Needs Wireless debugging",
                "Needs Wireless debugging. Turning it on takes about two minutes; your phone stays paired.", button);
            holder = new ContentControl { Content = Body, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
            Panel.Children.Add(Header(header));
            Panel.Children.Add(lockRow);
            Panel.Children.Add(holder);
        }

        public void SetLocked(bool locked)
        {
            lockRow.IsVisible = locked;
            holder.IsEnabled = !locked;
            holder.Opacity = locked ? 0.55 : 1;
        }
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text, FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Thickness(2, 14, 0, 2),
    };

    /// A card with a label (and a line of explanation) and a control on the right.
    private static Border Row(string title, string? text, Control control)
    {
        var words = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (text != null) words.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap });
        var grid = new Grid { ColumnSpacing = 14, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        grid.Children.Add(words);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(10),
            Background = Blocks.Subtle,
            Child = grid,
        };
    }
}

/// What the simple setup leaves out, said the same way wherever it's offered.
internal static class LockedFeatures
{
    public const string Explanation = "Without Wireless debugging, Nearside connects to its phone app only. With it, Nearside also opens phone apps in windows here, plays calls through this PC, shows the phone's files and uses its camera as a webcam. Turning it on takes about two minutes, and your phone stays paired.";
}

/// A feature the simple setup doesn't have, reached from outside the panel: set by the app to
/// open the panel and say what it needs, with the way to the full setup.
internal static class LockedPrompt
{
    public static Action<string>? Show;
}
