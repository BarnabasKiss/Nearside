using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearside.Engine;

namespace Nearside;

/// Nearside's settings, in sections. Only what works on Windows so far is here: settings for calls,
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
        Text = "While your phone plays, the play and skip keys and Windows' media controls control it. A minute after it stops, they're this PC's again.",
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
        ("safe", "Pictures, music, video, text", "Other files are saved with right-click, which keeps Windows' protections for downloaded files."),
        ("documents", "Also PDFs and Office files", "Not as safe: dragged documents open without Protected View, so a harmful one gets fewer warnings."),
        ("all", "All files", "Not safe: dragged installers, scripts and archives lack the downloaded-file mark, so Windows won't warn before running them."),
    ];
    /// PhoneQuality's choices, names and what each does (as the Mac says it).
    private static readonly (string Value, string Title, string Detail)[] Qualities =
    [
        ("auto", "Automatic", "Detail follows your Wi-Fi."),
        ("sharper", "Sharper", "More detail at half the frame rate. For reading and photos."),
        ("smoother", "Smoother", "Less detail, so fewer stalls. Best on busy Wi-Fi."),
    ];
    private readonly NotificationApps notificationApps;
    private ScrollViewer? settingsPage;
    private static readonly int[] FrameRates = [60, 90, 120];
    private readonly ComboBox cameraSide = new() { MinWidth = 130, Items = { "Back", "Front" } };
    private readonly ComboBox notificationClick = new() { MinWidth = 150, Items = { "On this PC", "On your phone" } };
    private static readonly string[] HelloModes = ["Never", "After this PC wakes or unlocks", "Every time an app opens"];
    private readonly Choice startup = new()
    {
        Title = "Start at sign-in",
        Text = "Start Nearside when you sign in to Windows, so syncing is always on.",
    };
    private readonly Choice arrival = new()
    {
        Title = "Show a card when a clip arrives",
        Text = "A small card above the taskbar for a few seconds, with the start of what was copied on your phone.",
    };
    private readonly Choice startMenu = new()
    {
        Title = "Phone apps in the Start menu",
        Text = "A shortcut for each app on your phone, in \u201CNearside Phone Apps\u201D: search for an app in Start to open it in a window.",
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
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.ico"));
        SystemBackdrop = new MicaBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsMaximizable = false;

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
        var qualityDetail = (TextBlock)((StackPanel)((Grid)qualityRow.Child).Children[0]).Children[1];
        quality.SelectionChanged += (_, _) =>
        {
            EngineHost.Command("set", new { key = "quality", value = Qualities[Math.Max(0, quality.SelectedIndex)].Value });
            qualityDetail.Text = QualityDetail();
        };
        foreach (var c in FileDragChoices) fileDrags.Items.Add(c.Title);
        fileDrags.SelectedIndex = Math.Max(0, Array.FindIndex(FileDragChoices, c => c.Value == AppSettings.FileDrags));
        string FileDragDetail() => FileDragChoices[Math.Max(0, fileDrags.SelectedIndex)].Detail;
        var fileDragsRow = Row("Files you can drag out", FileDragDetail(), fileDrags);
        var fileDragsDetail = (TextBlock)((StackPanel)((Grid)fileDragsRow.Child).Children[0]).Children[1];
        fileDrags.SelectionChanged += (_, _) =>
        {
            AppSettings.FileDrags = FileDragChoices[Math.Max(0, fileDrags.SelectedIndex)].Value;
            fileDragsDetail.Text = FileDragDetail();
        };
        notificationClick.SelectedIndex = AppSettings.NotificationClickOpensHere ? 0 : 1;
        notificationClick.SelectionChanged += (_, _) => AppSettings.NotificationClickOpensHere = notificationClick.SelectedIndex != 1;
        cameraSide.SelectedIndex = Video.CameraFeed.Front ? 1 : 0;
        cameraSide.SelectionChanged += (_, _) => Video.CameraFeed.Front = cameraSide.SelectedIndex == 1;
        foreach (var mode in HelloModes) hello.Items.Add(mode);
        hello.SelectedIndex = (int)AuthGate.Current;
        hello.SelectionChanged += async (_, _) =>
        {
            var wanted = (AuthGate.Mode)Math.Max(0, hello.SelectedIndex);
            if (wanted == AuthGate.Current) return;
            // Less protection only with Hello's say-so.
            if (wanted < AuthGate.Current
                && !await AuthGate.ConfirmAsync(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id), "Change when Nearside asks for Windows Hello"))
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
                XamlRoot = Content.XamlRoot,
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

        var page = new StackPanel { Spacing = 8, Padding = new Thickness(28, 20, 28, 28), MaxWidth = 720 };
        page.Children.Add(new TextBlock { Text = "Settings", FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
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
        page.Children.Add(Header("Screenshots"));
        page.Children.Add(screenshots);
        page.Children.Add(screenshotsToPhone);
        phoneAppsSection.Body.Children.Add(Row("Ask for Windows Hello", "Phone apps work while your phone is locked, so this PC asks before showing them.", hello));
        phoneAppsSection.Body.Children.Add(Row("Open the launcher", "From anywhere: Ctrl+Alt+N.", new TextBlock()));
        phoneAppsSection.Body.Children.Add(startMenu);
        phoneAppsSection.Body.Children.Add(enterSends);
        phoneAppsSection.Body.Children.Add(qualityRow);
        phoneAppsSection.Body.Children.Add(Row("Frame rate", "Above 60, scrolling is smoother on a fast screen; it needs good Wi-Fi and Android 14 or later. For windows opened from now on.", frameRate));
        page.Children.Add(phoneAppsSection.Panel);
        phoneFilesSection.Body.Children.Add(fileDragsRow);
        page.Children.Add(phoneFilesSection.Panel);
        cameraSection.Body.Children.Add(Row("Camera", "Apps on this PC can use your phone as a webcam: choose \u201CNearside Camera\u201D. The back camera is the better one; this takes effect the next time an app starts it.", cameraSide));
        page.Children.Add(cameraSection.Panel);
        page.Children.Add(Header("Clipboard"));
        page.Children.Add(Row("Keep in history", "Older items are removed as new ones arrive.", historyLimit));
        page.Children.Add(arrival);
        page.Children.Add(toast);
        page.Children.Add(Header("Phone"));
        page.Children.Add(Row("Paired with", null, pairedWith));
        page.Children.Add(Row("Phone app", null, appLinked));
        var getMore = new Button { Content = "Get More Features…" };
        getMore.Click += (_, _) => GetMoreFeatures();
        simpleRow = Row("Simple setup", LockedFeatures.Explanation, getMore);
        page.Children.Add(simpleRow);
        var useSimple = new Button { Content = "Use Simple Setup…" };
        useSimple.Click += async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                Title = "Use fewer features, without Wireless debugging?",
                Content = "The simple setup works without developer options, but leaves out phone apps in windows, call sound on this PC, the phone's files and the webcam."
                    + (EngineHost.Current.HasDirectPairing ? "" : " Your phone scans a code to pair for it."),
                PrimaryButtonText = "Switch",
                CloseButtonText = "Cancel",
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            if (EngineHost.Current.HasDirectPairing) { EngineHost.Command("useSimpleSetup"); return; }
            Close();
            SetupPageRequested?.Invoke("simplePair");
        };
        fullRow = Row("Full setup, with Wireless debugging", "Every feature. The simple setup works without developer options, with fewer.", useSimple);
        page.Children.Add(fullRow);
        page.Children.Add(battery);
        page.Children.Add(sharedPhone);
        simpleSharingRow = Row("Several computers", "Every computer paired this way can use the phone at once.", new TextBlock());
        page.Children.Add(simpleSharingRow);
        alsoConnectedRow = Row("Also connected", null, alsoConnected);
        page.Children.Add(alsoConnectedRow);
        page.Children.Add(Row("Use another phone, or pair again", null, forget));
        page.Children.Add(Header("General"));
        page.Children.Add(startup);
        // The version, and checking for a newer one now (as the tray menu's Check for updates).
        var checkUpdates = new Button { Content = "Check for Updates", IsEnabled = Updates.Available };
        checkUpdates.Click += (_, _) => Updates.Check();
        page.Children.Add(Row($"Nearside {(Updates.Build.Length > 0 ? Updates.Version : "(development build)")}",
            Updates.Available ? "Checked once a day; you choose when to install." : "Development builds don't update themselves.", checkUpdates));
        settingsPage = new ScrollViewer { Content = page };
        Content = settingsPage;
        if (EngineHost.IsDemo && Environment.GetCommandLineArgs().Contains("--apps")) notificationApps.Open(); // its screenshot

        EngineHost.Changed += Render;
        Closed += (_, _) => { EngineHost.Changed -= Render; notificationApps.Detach(); };
        Render(EngineHost.Current);
    }

    public void ShowCentered()
    {
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = Win32.GetDpiForWindow(hwnd) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(640 * scale), (int)(720 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2,
                                                         area.Y + (area.Height - AppWindow.Size.Height) / 2));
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
        var limit = Array.IndexOf(Limits, s.Settings.HistoryLimit);
        if (limit >= 0 && historyLimit.SelectedIndex != limit) historyLimit.SelectedIndex = limit;
        // The phone's own switch: shown once the connected phone has said how it's set.
        var simple = s.ConnectionMode == "direct";
        toast.Visibility = s.Connected && (s.ClipboardToastHidden != null || simple) ? Visibility.Visible : Visibility.Collapsed;
        toast.Locked = simple;
        clipboard.Text = simple
            ? "Copy here, paste on your phone. From the phone, share text to Nearside; picking up what you copy there needs Wireless debugging."
            : "Copy on one device, paste on the other, with a history in the panel.";
        toast.IsOn = s.ClipboardToastHidden ?? false;
        pairedWith.Text = s.NeedsSetup ? "Nothing yet" : s.PhoneName;
        if (simpleRow != null) simpleRow.Visibility = !s.NeedsSetup && simple ? Visibility.Visible : Visibility.Collapsed;
        if (fullRow != null) fullRow.Visibility = !s.NeedsSetup && !simple ? Visibility.Visible : Visibility.Collapsed;
        phoneAppsSection.SetLocked(s.Locked.Contains("phoneApps"));
        phoneFilesSection.SetLocked(s.Locked.Contains("files"));
        cameraSection.SetLocked(s.Locked.Contains("webcam"));
        appLinked.Text = !s.Connected ? "Not connected" : s.AppLinked ? "Linked" : "Not linked";
        forget.IsEnabled = !s.NeedsSetup;
        // Kept on the phone: the same switch shows on every computer paired with it.
        sharedPhone.IsOn = s.SharedPhone ?? false;
        sharedPhone.CanChange = s.Connected && s.SharedPhone != null;
        sharedPhone.Visibility = s.NeedsSetup || s.ConnectionMode == "direct" ? Visibility.Collapsed : Visibility.Visible;
        if (simpleSharingRow != null) simpleSharingRow.Visibility = !s.NeedsSetup && s.ConnectionMode == "direct" ? Visibility.Visible : Visibility.Collapsed;
        var phoneApps = !s.Locked.Contains("phoneApps");
        if (clickRow != null) clickRow.Visibility = phoneApps ? Visibility.Visible : Visibility.Collapsed;
        if (clickLockedRow != null) clickLockedRow.Visibility = phoneApps ? Visibility.Collapsed : Visibility.Visible;
        alsoConnected.Text = string.Join(", ", s.OtherComputers);
        if (alsoConnectedRow != null)
            alsoConnectedRow.Visibility = s.SharedPhone == true && s.OtherComputers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
                "Not in the simple setup. The full setup adds it in about two minutes; your phone stays paired.", button);
            holder = new ContentControl { Content = Body, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch };
            Panel.Children.Add(Header(header));
            Panel.Children.Add(lockRow);
            Panel.Children.Add(holder);
        }

        public void SetLocked(bool locked)
        {
            lockRow.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            holder.IsEnabled = !locked;
            holder.Opacity = locked ? 0.55 : 1;
        }
    }

    private static TextBlock Header(string text) => new()
    {
        Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 14, 0, 2),
    };

    /// A card with a label (and a line of explanation) and a control on the right.
    private static Border Row(string title, string? text, FrameworkElement control)
    {
        var words = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (text != null) words.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap });
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(words);
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            Child = grid,
        };
    }
}

/// What the simple setup leaves out, said the same way wherever it's offered.
internal static class LockedFeatures
{
    public const string Explanation = "The simple setup connects to the Nearside app only. With Wireless debugging, Nearside also opens phone apps in windows here, plays calls through this PC, shows the phone's files and uses its camera as a webcam. Setup takes about two minutes, and your phone stays paired.";
}

/// A feature the simple setup doesn't have, reached from outside the panel: set by the app to
/// open the panel and say what it needs, with the way to the full setup.
internal static class LockedPrompt
{
    public static Action<string>? Show;
}
