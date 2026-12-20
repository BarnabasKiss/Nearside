using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// The panel the tray icon opens (the Mac's menu-bar panel). It hides when it loses focus, as the
/// system's own flyouts do.
public sealed partial class PanelWindow : Window
{
    private const int WidthDips = 400, HeightDips = 560;

    public event Action? SetupRequested;
    /// Moving to Wireless debugging from a locked feature: the setup window at "phone".
    public event Action<string>? SetupPageRequested;
    public event Action? SettingsRequested;
    public event Action? PhoneRequested;
    public event Action? MessagesRequested;
    public event Action? CallsRequested;
    public event Action? PhotosRequested;
    public event Action? FilesRequested;
    public bool IsShown { get; private set; }

    private readonly ObservableCollection<ClipRow> clips = [];
    private readonly ObservableCollection<TransferRow> transfers = [];
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(30) };
    /// Phone clips unseen when the panel opened: tagged "New" while it stays open.
    private HashSet<string> highlighted = [];
    /// A dialog of ours (the file picker) is up: losing focus to it doesn't close the panel.
    private bool keepOpen;
    /// Its parts exist: the list's events while the axaml loads (WinUI raises none then) are ignored.
    private bool built;

    public PanelWindow()
    {
        InitializeComponent();
        built = true;
        Title = "Nearside";
        LogoImage.Source = new Bitmap(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png"));
        HistoryList.ItemsSource = clips;
        TransferList.ItemsSource = transfers;
        NotificationsHost.Children.Add(notificationList.Root);
        // "Open on PC": the panel goes at once, not when the app's window takes focus later.
        notificationList.OpenHere = note =>
        {
            HidePanel();
            EngineHost.Command("phoneNotifOpen", new { key = note.Key, here = true });
        };
        tab = AppSettings.Get("Panel.tab") == "clipboard" ? "clipboard" : "notifications";
        Tabs.SelectedItem = tab == "clipboard" ? ClipboardTab : NotificationsTab;

        // Linux: a borderless, always-on-top window outside the task switcher (the axaml), in
        // place of WinUI's OverlappedPresenter.
        Closing += (_, e) =>
        {
            if (App.EndsApp(e)) return; // logging out or shutting down: let it go
            e.Cancel = true; // the panel is reused: closing it only hides it
            HidePanel();
        };
        Deactivated += (_, _) =>
        {
            // TODO(phase: panel polish): Windows stays open when the press outside picks up a file
            // to drop here (it waits for the button's release, and stays if that's over the panel).
            // Under XWayland the mouse button's state over other apps' (Wayland) windows can't be
            // read, so a press outside closes the panel as before; drop files on it while it's open.
            if (!keepOpen) HidePanel();
        };
        // ListView's ItemClick: a click on a clipboard row.
        HistoryList.Tapped += (_, e) =>
        {
            if ((e.Source as Control)?.DataContext is ClipRow row) EngineHost.Command("use", new { id = row.Id });
        };
        Root.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        Root.AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        Root.AddHandler(DragDrop.DropEvent, OnDrop);
        clock.Tick += (_, _) => Render(EngineHost.Current);
        EngineHost.Changed += Render;
        EngineHost.Event += (name, e) =>
        {
            if (name == "photoFetched") PhotoTiles.Fetched(e);
        };
        PhotoTiles.Opening += HidePanel; // out of the way of the window that's about to open
        Render(EngineHost.Current);
    }

    internal void ShowNearTray(TrayIcon tray)
    {
        Width = WidthDips;
        Height = HeightDips;
        // Next to the icon, inside the screen's work area. A StatusNotifierItem doesn't say where
        // it is (tray.Bounds is null): the corner of the screen the system's panel is on, found
        // from where the work area is cut short.
        var screen = Screens.ScreenFromPoint(tray.Bounds?.Center ?? default) ?? Screens.Primary;
        if (screen != null)
        {
            var scale = screen.Scaling;
            int width = (int)(WidthDips * scale), height = (int)(HeightDips * scale), margin = (int)(12 * scale);
            var work = screen.WorkingArea;
            var full = screen.Bounds;
            var top = work.Y > full.Y; // the system's panel is at the top
            if (tray.Bounds is { } icon)
            {
                var c = icon.Center;
                Position = new PixelPoint(Math.Clamp(c.X - width / 2, work.X + margin, work.Right - width - margin),
                    Math.Clamp(c.Y - height / 2, work.Y + margin, work.Bottom - height - margin));
            }
            else
            {
                Position = new PixelPoint(work.Right - width - margin, top ? work.Y + margin : work.Bottom - height - margin);
            }
        }

        var started = System.Diagnostics.Stopwatch.StartNew();
        highlighted = [.. EngineHost.Current.Unseen];
        EngineHost.Command("markAllSeen");
        IsShown = true; // before drawing: the notification cards are drawn only while it's shown
        Render(EngineHost.Current);
        var rendered = started.ElapsedMilliseconds;
        EngineHost.Command("panelOpen", new { open = true }); // the phone's recent photos, while it's open
        Show();
        Activate();
        clock.Start();
        Log.Info($"panel shown in {started.ElapsedMilliseconds} ms (drawing its contents: {rendered} ms)");
    }

    public void HidePanel()
    {
        if (IsShown) EngineHost.Command("panelOpen", new { open = false });
        Hide();
        IsShown = false;
        clock.Stop();
        DropOverlay.IsVisible = false;
    }

    /// The phone's signal and battery, as its own status bar shows them (red when low and not
    /// charging, as on the Mac); the pill's tooltip and name say it in words.
    private void ShowPhoneStatus(PhoneStatus? status, bool overUSB, string phone)
    {
        StatusIcons.IsVisible = status != null;
        if (status == null)
        {
            Blocks.Describe(StatusPill, null);
            Avalonia.Automation.AutomationProperties.SetName(StatusPill, StatusText.Text ?? "");
            return;
        }
        UsbIcon.IsVisible = overUSB;
        SignalGroup.IsVisible = status.Signal != null;
        NetworkText.Text = status.Network ?? "";
        // Segoe Fluent's SignalBars1-5 (no bars to all 4).
        if (status.Signal is { } bars) SignalIcon.Glyph = ((char)(0xE86C + Math.Clamp(bars, 0, 4))).ToString();
        // Battery0-9 are E850-E859; Battery10 is E83F.
        var tenths = (int)Math.Round(Math.Clamp(status.Battery, 0, 100) / 10.0);
        BatteryIcon.Glyph = (tenths == 10 ? '' : (char)(0xE850 + tenths)).ToString();
        var low = status.Battery <= LowBattery && !status.Charging;
        BatteryIcon.Foreground = low ? Brushes.Red : Blocks.Secondary;
        BoltIcon.IsVisible = status.Charging;
        BatteryText.Text = $"{status.Battery}%";
        var words = $"{phone}{(overUSB ? ", connected by USB" : "")}. Battery {status.Battery}%{(status.Charging ? ", charging" : "")}."
            + (status.Signal is { } b ? $" {(status.Network != null ? status.Network + ", " : "")}{b} of 4 bars." : "")
            + (status.Wifi ? " On Wi-Fi." : "");
        Blocks.Describe(StatusPill, words);
    }

    /// PhoneStatus.LowBatteryAlert.threshold in the engine.
    private const int LowBattery = 20;

    private void Render(Snapshot s)
    {
        var phone = s.PhoneName.Length > 0 ? s.PhoneName : "your phone";
        // The status pill.
        (Color color, string text) = s.State switch
        {
            "connected" => (Colors.LimeGreen, s.OverUSB ? $"{phone} (USB)" : phone),
            "searching" when s.InUseOn != null => (Colors.Gray, $"In use on {s.InUseOn}"),
            "searching" => (Colors.Orange, $"Looking for {phone}…"),
            _ => (Colors.Gray, "Not set up"),
        };
        StatusDot.Fill = new SolidColorBrush(color);
        StatusText.Text = text;
        ShowPhoneStatus(s.Connected ? s.PhoneStatus : null, s.OverUSB, phone);
        if (s.Connected && s.PhoneStatus != null) StatusText.Text = phone; // the icons say USB
        // Not connected: only Settings (full width). Messages only while text messages are on
        // (Settings → Features). The buttons shown share the row equally.
        SendFilesButton.IsVisible = PhoneButton.IsVisible = FilesButton.IsVisible = CallsButton.IsVisible = s.Connected;
        MessagesButton.IsVisible = s.Connected && s.Settings.TextMessages;
        // Not in the simple setup: a lock, and a click says why.
        // Locked looks disabled, but a click still says what it needs and how to get it.
        PhoneButton.Opacity = s.Locked.Contains("phoneApps") ? 0.45 : 1;
        FilesButton.Opacity = s.Locked.Contains("files") ? 0.45 : 1;
        Blocks.Describe(PhoneButton, "Open a phone app on this PC" + (s.Locked.Contains("phoneApps") ? " (needs Wireless debugging)" : ""));
        Blocks.Describe(FilesButton, "Your phone's Download and Documents folders" + (s.Locked.Contains("files") ? " (needs Wireless debugging)" : ""));
        // Connected, every button is only its icon (as on the Mac); the ones shown share the row
        // equally. Not connected, Settings is alone, with its name.
        var alone = !s.Connected;
        SettingsLabel.IsVisible = alone;
        Blocks.Describe(SettingsButton, "Settings");
        var row = new Control[] { PhoneButton, MessagesButton, CallsButton, FilesButton, SendFilesButton, SettingsButton }
            .Where(b => b.IsVisible).ToList();
        if (ButtonRow.ColumnDefinitions.Count != row.Count)
        {
            ButtonRow.ColumnDefinitions.Clear();
            foreach (var _ in row) ButtonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < row.Count; i++) Grid.SetColumn(row[i], i);

        SetupPrompt.IsVisible = s.NeedsSetup;
        Main.IsVisible = !s.NeedsSetup;
        AwayView.IsVisible = !s.NeedsSetup && !s.Connected;
        if (s.NeedsSetup) return;

        // Away: where the phone is, and Connect when another computer has it. Otherwise why it
        // can't be reached, Try again, and setting it up again when nothing else helps.
        var inUse = s.InUseOn != null;
        var away = s.Away;
        var needsSetup = !inUse && away?.NeedsSetup == true;
        AwayIcon.Glyph = inUse ? "" : "";
        AwayTitle.Text = inUse ? $"{phone} is in use on {s.InUseOn}" : away?.Title ?? $"Looking for {phone}…";
        AwayText.Text = inUse ? "Connect to use it on this PC instead." : away?.Detail ?? "";
        ConnectButton.IsVisible = inUse;
        RetryButton.IsVisible = !inUse && !needsSetup;
        RetryButton.IsEnabled = away?.Trying != true;
        RetryBusy.IsActive = away?.Trying == true;
        RetryText.Text = away?.Trying == true ? "Trying…" : "Try again";
        SetUpNowButton.IsVisible = needsSetup;
        TroubleView.IsVisible = !inUse && !needsSetup;
        if (!TroubleConfirm.IsVisible) TroubleText.Text = $"Having trouble finding your {phone}? You can set it up again.";
        foreach (var part in new Control[] { TransferList, MediaRow, PhotoScroller, Tabs, NotificationsHost, SearchRow, HistoryList, EmptyHistory, HistoryFooter })
        {
            if (!s.Connected) part.IsVisible = false;
        }

        MuteButton.IsVisible = s.Settings.MirrorNotifications && s.Connected;
        MuteIcon.Glyph = s.Muted ? "" : ""; // the moon, as Windows' do not disturb; else a bell
        var muteWords = s.Muted ? "Notifications from your phone are muted" : "Mute notifications from your phone";
        Blocks.Describe(MuteButton, muteWords);
        UnmuteItem.IsVisible = UnmuteSeparator.IsVisible = s.Muted;
        MutedBar.IsOpen = s.Muted && s.Connected;
        MutedBar.Message = MutedWords(s);
        UsbBar.IsOpen = s.UsbInUse && s.Connected;
        ProblemBar.IsOpen = s.PhoneAppProblem != null;
        Banners.IsVisible = MutedBar.IsOpen || UsbBar.IsOpen || ProblemBar.IsOpen;
        if (s.PhoneAppProblem is { } problem)
        {
            ProblemBar.Title = $"Nearside on {phone} needs updating";
            ProblemBar.Message = problem.Kind == "otherSignature"
                ? "The installed phone app is from another build, so it can't be updated in place."
                : problem.Message ?? "";
            ReinstallButton.IsVisible = problem.Kind == "otherSignature";
            ReinstallButton.IsEnabled = !s.ReinstallingPhoneApp;
        }

        if (!s.Connected) return;
        Sync(transfers, s.Transfers.Select(t => new TransferRow(t, phone)).ToList());
        TransferList.IsVisible = transfers.Count > 0;

        RenderMedia(s);
        RenderPhotos(s);

        // Notifications | Clipboard: only the features that are on (Settings → Features), tabs when both are.
        bool notesOn = s.Settings.MirrorNotifications, clipsOn = s.Settings.ClipboardSync;
        Tabs.IsVisible = notesOn && clipsOn;
        NotificationsTab.Text = s.Notifications.Count > 0 ? $"Notifications ({s.Notifications.Count})" : "Notifications";
        ClipboardTab.Text = s.Unseen.Count > 0 ? $"Clipboard ({s.Unseen.Count} new)" : "Clipboard";
        var onClipboard = clipsOn && (!notesOn || tab == "clipboard");
        NotificationsHost.IsVisible = notesOn && !onClipboard;
        SearchRow.IsVisible = HistoryList.IsVisible = HistoryFooter.IsVisible = onClipboard;
        var simple = s.ConnectionMode == "direct";
        ClipLockNote.IsVisible = simple;
        if (!notesOn && !clipsOn)
        {
            EmptyHistory.IsVisible = true;
            EmptyTitle.Text = "Notifications and the clipboard are off";
            EmptyText.Text = "Turn them on in Settings → Features.";
            return;
        }
        if (!onClipboard) EmptyHistory.IsVisible = false;
        // Cards only while the panel is shown: a phone can send a hundred notifications on
        // connecting (#4), and the hidden panel needn't lay them out.
        if (IsShown) notificationList.Render(s);
        if (!onClipboard) return;

        var query = (SearchBox.Text ?? "").Trim();
        var shown = s.History.Where(c => FilterBox.SelectedIndex switch
            {
                1 => !c.FromPhone,
                2 => c.FromPhone,
                _ => true,
            })
            .Where(c => query.Length == 0 || c.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Select(c => new ClipRow(c, phone, highlighted.Contains(c.Id)))
            .ToList();
        Sync(clips, shown);
        var filtering = query.Length > 0 || FilterBox.SelectedIndex != 0;
        EmptyHistory.IsVisible = shown.Count == 0;
        EmptyTitle.Text = filtering ? "Nothing matches" : "Nothing copied yet";
        EmptyText.Text = filtering ? "Try other words, or show everything."
            : simple ? $"Copy text on this PC and it shows up here, and on your {phone}'s clipboard."
            : $"Copy text on this PC or on your {phone} and it shows up here, ready on both.";
        var count = s.History.Count;
        FooterText.Text = count == 0 ? "" : $"{Items(count)}. Click to copy to both devices.";
        ClearButton.IsEnabled = count > 0;
        ClearQuestion.Text = $"Delete all {Items(count)}?";
    }

    // MARK: Now playing

    private string? mediaArtShown;

    /// What's playing on the phone, with play, pause and skip.
    private void RenderMedia(Snapshot s)
    {
        var now = s.Media;
        MediaRow.IsVisible = now != null;
        if (now == null) return;
        MediaTitle.Text = now.Title;
        MediaSubtitle.Text = string.Join(" – ", new[] { now.Artist, now.App }.Where(t => t.Length > 0));
        var open = now.App.Length > 0 ? $"Open {now.App} on this PC" : "Open on this PC";
        ToolTip.SetTip(MediaOpen, open);
        Avalonia.Automation.AutomationProperties.SetName(MediaOpen, $"{now.Title}. {open}");
        MediaPrev.IsVisible = now.Can.Contains("prev");
        MediaNext.IsVisible = now.Can.Contains("next");
        MediaPlayIcon.Glyph = now.Playing ? "" : "";
        Blocks.Describe(MediaPlay, now.Playing ? "Pause" : "Play");
        if (now.ArtId == mediaArtShown) return;
        mediaArtShown = now.ArtId;
        MediaArtImage.Source = MediaArt.For(now.ArtId) is { } jpeg ? Decode(jpeg, 72) : null;
    }

    private void OnMediaOpen(object? sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Media is not { } now || now.Package.Length == 0) return;
        HidePanel();
        EngineHost.Command("openPackage", new { package = now.Package });
    }

    private void OnMediaPlay(object? sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "toggle" });
    private void OnMediaPrev(object? sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "prev" });
    private void OnMediaNext(object? sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "next" });

    // MARK: Photos

    private readonly Dictionary<long, Bitmap> thumbnails = [];
    private List<long> shownPhotos = [];

    /// The phone's recent photos and screenshots (newest first): click one to open it here.
    private void RenderPhotos(Snapshot s)
    {
        var items = s.Connected ? s.Photos?.Items ?? [] : [];
        PhotoScroller.IsVisible = items.Count > 0;
        var ids = items.Select(p => p.Id).ToList();
        var missing = items.Where(p => p.Thumbnail && !thumbnails.ContainsKey(p.Id)).ToList();
        foreach (var photo in missing) LoadThumbnail(photo.Id);
        foreach (var gone in thumbnails.Keys.Except(ids).ToList()) thumbnails.Remove(gone);
        if (ids.SequenceEqual(shownPhotos) && missing.Count == 0) return;
        shownPhotos = ids;
        PhotoStrip.Children.Clear();
        foreach (var photo in items) PhotoStrip.Children.Add(PhotoTile(photo));
        PhotoStrip.Children.Add(SeeAllTile());
    }

    private unsafe void LoadThumbnail(long id)
    {
        var p = Native.PhotoThumbnail(id, out var length);
        if (p == null) return;
        byte[] jpeg;
        try
        {
            jpeg = new ReadOnlySpan<byte>(p, length).ToArray();
        }
        finally
        {
            Native.Free(p);
        }
        if (Decode(jpeg, 128) is { } image) thumbnails[id] = image;
    }

    /// A JPEG from the engine, decoded at the height it's shown at (BitmapImage.DecodePixelHeight).
    internal static Bitmap? Decode(byte[] jpeg, int height)
    {
        try
        {
            using var stream = new MemoryStream(jpeg);
            return Bitmap.DecodeToHeight(stream, height);
        }
        catch (Exception e)
        {
            Log.Info($"image: couldn't decode ({e.GetType().Name})");
            return null;
        }
    }

    private Control PhotoTile(PhonePhoto photo)
    {
        var picture = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(8),
            Background = thumbnails.TryGetValue(photo.Id, out var image)
                ? new ImageBrush(image) { Stretch = Stretch.UniformToFill }
                : Blocks.Subtle,
        };
        return PhotoTiles.Tile(photo, picture, () => thumbnails.GetValueOrDefault(photo.Id));
    }

    /// The last tile in the strip: all of the phone's photos, in their own window.
    private Control SeeAllTile()
    {
        var content = new StackPanel
        {
            Spacing = 2, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE8B9", FontSize = 16 },
                new TextBlock { Text = "See all", FontSize = 11, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center },
            },
        };
        var button = new Button
        {
            Width = 64, Height = 64, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), Content = content,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        button.Classes.Add("subtle");
        Blocks.Describe(button, "Browse all the photos on your phone");
        button.Click += (_, _) =>
        {
            HidePanel();
            PhotosRequested?.Invoke();
        };
        return button;
    }

    private static string Items(int count) => count == 1 ? "1 item" : $"{count} items";

    /// Updates a shown list in place (keeps the scroll position and unchanged rows).
    private static void Sync<T>(ObservableCollection<T> shown, List<T> wanted)
    {
        if (shown.SequenceEqual(wanted)) return;
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && Equals(shown[i], wanted[i])) continue;
            var existing = shown.IndexOf(wanted[i]);
            if (existing > i) shown.Move(existing, i);
            else if (i < shown.Count) shown[i] = wanted[i];
            else shown.Add(wanted[i]);
        }
        while (shown.Count > wanted.Count) shown.RemoveAt(shown.Count - 1);
    }

    private void OnSearch(object? sender, TextChangedEventArgs e)
    {
        if (built) Render(EngineHost.Current);
    }

    private void OnFilter(object? sender, SelectionChangedEventArgs e)
    {
        if (built) Render(EngineHost.Current);
    }

    private void OnUseClip(object? sender, RoutedEventArgs e) => EngineHost.Command("use", new { id = (string)((Control)sender!).Tag! });
    private void OnDeleteClip(object? sender, RoutedEventArgs e) => EngineHost.Command("delete", new { id = (string)((Control)sender!).Tag! });

    private void OnClearAll(object? sender, RoutedEventArgs e)
    {
        ClearButton.Flyout?.Hide();
        EngineHost.Command("clearHistory");
    }

    private void OnUseHere(object? sender, RoutedEventArgs e) => EngineHost.Command("useHere");

    private void OnRetry(object? sender, RoutedEventArgs e) => EngineHost.Command("retryNow");

    private void OnTrouble(object? sender, RoutedEventArgs e) => ShowTroubleConfirm(true);

    private void OnTroubleCancel(object? sender, RoutedEventArgs e) => ShowTroubleConfirm(false);

    /// "Set up again": forget the phone and open setup.
    private void OnSetUpAgain(object? sender, RoutedEventArgs e)
    {
        ShowTroubleConfirm(false);
        EngineHost.Command("resetSetup");
        SetupRequested?.Invoke();
    }

    private void ShowTroubleConfirm(bool confirm)
    {
        TroubleButton.IsVisible = !confirm;
        TroubleConfirm.IsVisible = confirm;
        TroubleText.Text = confirm ? $"Forget {EngineHost.Current.PhoneName} and set it up again?"
            : $"Having trouble finding your {EngineHost.Current.PhoneName}? You can set it up again.";
    }

    private readonly NotificationList notificationList = new();
    private string tab = "notifications";

    private void OnTab(object? sender, SelectionChangedEventArgs e)
    {
        if (!built || Tabs.SelectedItem is not SelectorBarItem { Tag: string chosen } || chosen == tab) return;
        tab = chosen;
        AppSettings.Set("Panel.tab", tab);
        Render(EngineHost.Current);
    }

    private void OnMute(object? sender, RoutedEventArgs e)
    {
        if (((Control)sender!).Tag is string tag && int.TryParse(tag, out var hours))
            EngineHost.Command("muteNotifications", new { hours });
        else
            EngineHost.Command("muteNotifications");
    }

    private void OnUnmute(object? sender, RoutedEventArgs e) => EngineHost.Command("unmuteNotifications");

    /// "Until 15:30. What arrives meanwhile shows then." (a weekday when it's not today).
    private static string MutedWords(Snapshot s)
    {
        if (s.MutedIndefinitely == true || s.MutedUntil is not { } ms) return "Until you turn them back on.";
        var until = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        var time = until.ToString(until.Date == DateTime.Today ? "t" : "ddd t");
        return $"Until {time}. What arrives meanwhile shows then.";
    }
    private void OnSetUp(object? sender, RoutedEventArgs e) => SetupRequested?.Invoke();
    private void OnSettings(object? sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnMessages(object? sender, RoutedEventArgs e)
    {
        HidePanel();
        MessagesRequested?.Invoke();
    }

    private void OnCalls(object? sender, RoutedEventArgs e)
    {
        HidePanel();
        CallsRequested?.Invoke();
    }

    private async void OnFiles(object? sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Locked.Contains("files")) { await ExplainLocked("Browsing the phone's files"); return; }
        HidePanel();
        FilesRequested?.Invoke();
    }

    private async void OnPhone(object? sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Locked.Contains("phoneApps")) { await ExplainLocked("Phone apps in windows"); return; }
        HidePanel();
        PhoneRequested?.Invoke();
    }

    /// The clipboard's one-line note: the full explanation, with the way to the full setup.
    private async void OnClipGetMore(object? sender, RoutedEventArgs e) =>
        await ExplainLocked("Picking up what you copy on the phone");

    /// From outside the panel (a shortcut, a link, a notification): the panel opens to say it.
    internal async void ShowLocked(string feature, TrayIcon tray)
    {
        ShowNearTray(tray);
        await Task.Delay(150); // shown before its dialog
        await ExplainLocked(feature);
    }

    /// A feature the simple setup doesn't have: what it needs, and the way to get it.
    private async Task ExplainLocked(string feature)
    {
        var dialog = new ContentDialog
        {
            Owner = this,
            Title = $"{feature} needs Wireless debugging",
            Content = LockedFeatures.Explanation,
            PrimaryButtonText = "Get More Features…",
            CloseButtonText = "Not Now",
        };
        // Linux: the dialog is its own window; the panel stays while it's up (as for Reinstall).
        keepOpen = true;
        ContentDialogResult answer;
        try
        {
            answer = await dialog.ShowAsync();
        }
        finally
        {
            keepOpen = false;
        }
        if (answer != ContentDialogResult.Primary) return;
        EngineHost.Command("useWirelessDebugging");
        HidePanel();
        SetupPageRequested?.Invoke("phone");
    }

    private async void OnReinstall(object? sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Owner = this,
            Title = "Reinstall the phone app?",
            Content = "The phone app is removed and installed again. Its permissions are set up again automatically; nothing on this PC changes.",
            PrimaryButtonText = "Reinstall",
            CloseButtonText = "Cancel",
        };
        keepOpen = true;
        try
        {
            if (await dialog.ShowAsync() == ContentDialogResult.Primary) EngineHost.Command("reinstallPhoneApp");
        }
        finally
        {
            keepOpen = false;
        }
    }

    private void OnShowTransfer(object? sender, RoutedEventArgs e)
    {
        var id = (string)((Control)sender!).Tag!;
        var path = EngineHost.Current.Transfers.FirstOrDefault(t => t.Id == id)?.Path;
        if (path == null) return;
        // Linux: the engine's "/" paths are this system's already (Windows turns them into "\" for
        // Explorer's /select); made absolute for the file manager.
        path = Path.GetFullPath(path);
        if (File.Exists(path)) Desktop.Reveal(path);
    }

    private void OnDismissTransfer(object? sender, RoutedEventArgs e) =>
        EngineHost.Command("dismissTransfer", new { id = (string)((Control)sender!).Tag! });

    private async void OnSendFiles(object? sender, RoutedEventArgs e)
    {
        keepOpen = true;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = "Send to your phone" });
            var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths.Length > 0) EngineHost.Command("sendFiles", new { paths });
        }
        finally
        {
            keepOpen = false;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File) || PhotoTiles.IsOurs(e.DataTransfer)) return; // a phone photo isn't sent back
        var connected = EngineHost.Current.Connected;
        e.DragEffects = connected ? DragDropEffects.Copy : DragDropEffects.None;
        var phone = EngineHost.Current.PhoneName;
        DropTitle.Text = connected ? $"Drop to send to your {phone}" : $"{phone} isn't connected";
        DropText.IsVisible = connected;
        var brush = connected ? Brushes.LimeGreen : Blocks.Secondary;
        DropBorder.Stroke = brush;
        DropIcon.Foreground = brush;
        DropOverlay.IsVisible = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => DropOverlay.IsVisible = false;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        if (!EngineHost.Current.Connected || e.DataTransfer.TryGetFiles() is not { } items) return;
        var paths = items.OfType<IStorageFile>().Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => p.Length > 0).ToArray();
        if (paths.Length > 0) EngineHost.Command("sendFiles", new { paths });
    }
}

/// A clipboard history row.
public sealed record ClipRow(string Id, string Preview, string Meta, string Glyph, bool NewVisibility)
{
    public ClipRow(Clip clip, string phone, bool isNew) : this(
        clip.Id,
        clip.Text.Length > 400 ? clip.Text[..400] : clip.Text,
        $"{(clip.FromPhone ? phone : "This PC")}, {Relative(clip.When)}",
        clip.FromPhone ? "" : "",
        isNew)
    { }

    private static string Relative(DateTimeOffset when)
    {
        var ago = DateTimeOffset.Now - when;
        if (ago.TotalMinutes < 1) return "Just now";
        if (ago.TotalHours < 1) return $"{(int)ago.TotalMinutes} min ago";
        if (ago.TotalDays < 1) return $"{(int)ago.TotalHours} h ago";
        return when.LocalDateTime.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : when.LocalDateTime.ToString("d MMM");
    }
}

/// A file going to or coming from the phone.
public sealed record TransferRow(string Id, string Name, string Status, string Glyph,
    bool InProgressVisibility, bool ShowVisibility, bool DismissVisibility)
{
    public TransferRow(Transfer t, string phone) : this(
        t.Id, t.Name,
        (t.Status, t.ToPhone) switch
        {
            ("inProgress", true) => $"Sending to your {phone}…",
            ("inProgress", false) => $"Receiving from your {phone}…",
            ("done", true) => "Sent to Download/Nearside on the phone",
            ("done", false) => "Saved to Downloads",
            _ => t.Message ?? "Failed",
        },
        t.ToPhone ? "" : "",
        t.Status == "inProgress",
        t.Status == "done" && t.Path != null,
        t.Status != "inProgress")
    { }
}
