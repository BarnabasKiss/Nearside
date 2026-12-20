using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearside.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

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

    public PanelWindow()
    {
        InitializeComponent();
        Title = "Nearside";
        SystemBackdrop = new DesktopAcrylicBackdrop();
        LogoImage.Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")));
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

        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) =>
        {
            e.Cancel = true; // the panel is reused: closing it only hides it
            HidePanel();
        };
        Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) { dragWatch?.Stop(); return; }
            if (keepOpen) return;
            // Pressed outside: maybe picking up a file to drop here. Wait for the release, and
            // stay if it ends over the panel (dropped on it); otherwise go as usual.
            if (Win32.LeftButtonDown()) WatchForDrop(); else HidePanel();
        };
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
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = Win32.GetDpiForWindow(hwnd) / 96.0;
        int width = (int)(WidthDips * scale), height = (int)(HeightDips * scale), margin = (int)(12 * scale);
        // Next to the icon, inside the screen's work area (whichever edge the taskbar is on).
        var icon = tray.Bounds ?? default;
        int cx = (icon.left + icon.right) / 2, cy = (icon.top + icon.bottom) / 2;
        var work = Win32.WorkArea(cx, cy);
        var x = Math.Clamp(cx - width / 2, work.left + margin, work.right - width - margin);
        var y = Math.Clamp(cy - height / 2, work.top + margin, work.bottom - height - margin);
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(x, y, width, height));

        var started = System.Diagnostics.Stopwatch.StartNew();
        highlighted = [.. EngineHost.Current.Unseen];
        EngineHost.Command("markAllSeen");
        IsShown = true; // before drawing: the notification cards are drawn only while it's shown
        Render(EngineHost.Current);
        var rendered = started.ElapsedMilliseconds;
        EngineHost.Command("panelOpen", new { open = true }); // the phone's recent photos, while it's open
        AppWindow.Show();
        Activate();
        Win32.SetForegroundWindow(hwnd);
        clock.Start();
        Log.Info($"panel shown in {started.ElapsedMilliseconds} ms (drawing its contents: {rendered} ms)");
    }

    private DispatcherTimer? dragWatch;

    private void WatchForDrop()
    {
        dragWatch ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        dragWatch.Tick -= OnDragWatch;
        dragWatch.Tick += OnDragWatch;
        dragWatch.Start();
    }

    private void OnDragWatch(object? sender, object e)
    {
        if (Win32.LeftButtonDown()) return;
        dragWatch?.Stop();
        Win32.GetCursorPos(out var at);
        var p = AppWindow.Position; var size = AppWindow.Size;
        var over = at.X >= p.X && at.X < p.X + size.Width && at.Y >= p.Y && at.Y < p.Y + size.Height;
        if (!over) HidePanel();
        else Activate(); // focused again, so the next click elsewhere closes it as usual
    }

    public void HidePanel()
    {
        if (IsShown) EngineHost.Command("panelOpen", new { open = false });
        AppWindow.Hide();
        IsShown = false;
        clock.Stop();
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    /// The phone's signal and battery, as its own status bar shows them (red when low and not
    /// charging, as on the Mac); the pill's tooltip and name say it in words.
    private void ShowPhoneStatus(PhoneStatus? status, bool overUSB, string phone)
    {
        StatusIcons.Visibility = status != null ? Visibility.Visible : Visibility.Collapsed;
        if (status == null)
        {
            ToolTipService.SetToolTip(StatusPill, null);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusPill, StatusText.Text);
            return;
        }
        UsbIcon.Visibility = overUSB ? Visibility.Visible : Visibility.Collapsed;
        SignalGroup.Visibility = status.Signal != null ? Visibility.Visible : Visibility.Collapsed;
        NetworkText.Text = status.Network ?? "";
        // Segoe Fluent's SignalBars1-5 (no bars to all 4).
        if (status.Signal is { } bars) SignalIcon.Glyph = ((char)(0xE86C + Math.Clamp(bars, 0, 4))).ToString();
        // Battery0-9 are E850-E859; Battery10 is E83F.
        var tenths = (int)Math.Round(Math.Clamp(status.Battery, 0, 100) / 10.0);
        BatteryIcon.Glyph = (tenths == 10 ? '\uE83F' : (char)(0xE850 + tenths)).ToString();
        var low = status.Battery <= LowBattery && !status.Charging;
        BatteryIcon.Foreground = low ? new SolidColorBrush(Colors.Red) : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        BoltIcon.Visibility = status.Charging ? Visibility.Visible : Visibility.Collapsed;
        BatteryText.Text = $"{status.Battery}%";
        var words = $"{phone}{(overUSB ? ", connected by USB" : "")}. Battery {status.Battery}%{(status.Charging ? ", charging" : "")}."
            + (status.Signal is { } b ? $" {(status.Network != null ? status.Network + ", " : "")}{b} of 4 bars." : "")
            + (status.Wifi ? " On Wi-Fi." : "");
        ToolTipService.SetToolTip(StatusPill, words);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusPill, words);
    }

    /// PhoneStatus.LowBatteryAlert.threshold in the engine.
    private const int LowBattery = 20;

    private void Render(Snapshot s)
    {
        var phone = s.PhoneName.Length > 0 ? s.PhoneName : "your phone";
        // The status pill.
        (Windows.UI.Color color, string text) = s.State switch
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
        var connectedOnly = s.Connected ? Visibility.Visible : Visibility.Collapsed;
        SendFilesButton.Visibility = PhoneButton.Visibility = FilesButton.Visibility = CallsButton.Visibility = connectedOnly;
        MessagesButton.Visibility = s.Connected && s.Settings.TextMessages ? Visibility.Visible : Visibility.Collapsed;
        // Not in the simple setup: a lock, and a click says why.
        // Locked looks disabled, but a click still says what it needs and how to get it.
        PhoneButton.Opacity = s.Locked.Contains("phoneApps") ? 0.45 : 1;
        FilesButton.Opacity = s.Locked.Contains("files") ? 0.45 : 1;
        ToolTipService.SetToolTip(PhoneButton, "Open a phone app on this PC" + (s.Locked.Contains("phoneApps") ? " (needs Wireless debugging)" : ""));
        ToolTipService.SetToolTip(FilesButton, "Your phone's Download and Documents folders" + (s.Locked.Contains("files") ? " (needs Wireless debugging)" : ""));
        // Connected, every button is only its icon (as on the Mac); the ones shown share the row
        // equally. Not connected, Settings is alone, with its name.
        var alone = !s.Connected;
        SettingsLabel.Visibility = alone ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(SettingsButton, "Settings");
        var row = new FrameworkElement[] { PhoneButton, MessagesButton, CallsButton, FilesButton, SendFilesButton, SettingsButton }
            .Where(b => b.Visibility == Visibility.Visible).ToList();
        if (ButtonRow.ColumnDefinitions.Count != row.Count)
        {
            ButtonRow.ColumnDefinitions.Clear();
            foreach (var _ in row) ButtonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }
        for (var i = 0; i < row.Count; i++) Grid.SetColumn(row[i], i);

        SetupPrompt.Visibility = s.NeedsSetup ? Visibility.Visible : Visibility.Collapsed;
        Main.Visibility = s.NeedsSetup ? Visibility.Collapsed : Visibility.Visible;
        AwayView.Visibility = !s.NeedsSetup && !s.Connected ? Visibility.Visible : Visibility.Collapsed;
        if (s.NeedsSetup) return;

        // Away: where the phone is, and Connect when another computer has it. Otherwise why it
        // can't be reached, Try again, and setting it up again when nothing else helps.
        var inUse = s.InUseOn != null;
        var away = s.Away;
        var needsSetup = !inUse && away?.NeedsSetup == true;
        AwayIcon.Glyph = inUse ? "" : "";
        AwayTitle.Text = inUse ? $"{phone} is in use on {s.InUseOn}" : away?.Title ?? $"Looking for {phone}…";
        AwayText.Text = inUse ? "Connect to use it on this PC instead." : away?.Detail ?? "";
        ConnectButton.Visibility = inUse ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = !inUse && !needsSetup ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.IsEnabled = away?.Trying != true;
        RetryBusy.IsActive = away?.Trying == true;
        RetryText.Text = away?.Trying == true ? "Trying…" : "Try again";
        SetUpNowButton.Visibility = needsSetup ? Visibility.Visible : Visibility.Collapsed;
        TroubleView.Visibility = !inUse && !needsSetup ? Visibility.Visible : Visibility.Collapsed;
        if (TroubleConfirm.Visibility != Visibility.Visible) TroubleText.Text = $"Having trouble finding your {phone}? You can set it up again.";
        foreach (var part in new FrameworkElement[] { TransferList, MediaRow, PhotoScroller, Tabs, NotificationsHost, SearchRow, HistoryList, EmptyHistory, HistoryFooter })
        {
            if (!s.Connected) part.Visibility = Visibility.Collapsed;
        }

        MuteButton.Visibility = s.Settings.MirrorNotifications && s.Connected ? Visibility.Visible : Visibility.Collapsed;
        MuteIcon.Glyph = s.Muted ? "\uE708" : "\uEA8F"; // the moon, as Windows' do not disturb; else a bell
        var muteWords = s.Muted ? "Notifications from your phone are muted" : "Mute notifications from your phone";
        ToolTipService.SetToolTip(MuteButton, muteWords);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MuteButton, muteWords);
        UnmuteItem.Visibility = UnmuteSeparator.Visibility = s.Muted ? Visibility.Visible : Visibility.Collapsed;
        MutedBar.IsOpen = s.Muted && s.Connected;
        MutedBar.Message = MutedWords(s);
        UsbBar.IsOpen = s.UsbInUse && s.Connected;
        ProblemBar.IsOpen = s.PhoneAppProblem != null;
        Banners.Visibility = MutedBar.IsOpen || UsbBar.IsOpen || ProblemBar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        if (s.PhoneAppProblem is { } problem)
        {
            ProblemBar.Title = $"Nearside on {phone} needs updating";
            ProblemBar.Message = problem.Kind == "otherSignature"
                ? "The installed phone app is from another build, so it can't be updated in place."
                : problem.Message ?? "";
            ReinstallButton.Visibility = problem.Kind == "otherSignature" ? Visibility.Visible : Visibility.Collapsed;
            ReinstallButton.IsEnabled = !s.ReinstallingPhoneApp;
        }

        if (!s.Connected) return;
        Sync(transfers, s.Transfers.Select(t => new TransferRow(t, phone)).ToList());
        TransferList.Visibility = transfers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        RenderMedia(s);
        RenderPhotos(s);

        // Notifications | Clipboard: only the features that are on (Settings → Features), tabs when both are.
        bool notesOn = s.Settings.MirrorNotifications, clipsOn = s.Settings.ClipboardSync;
        Tabs.Visibility = notesOn && clipsOn ? Visibility.Visible : Visibility.Collapsed;
        NotificationsTab.Text = s.Notifications.Count > 0 ? $"Notifications ({s.Notifications.Count})" : "Notifications";
        ClipboardTab.Text = s.Unseen.Count > 0 ? $"Clipboard ({s.Unseen.Count} new)" : "Clipboard";
        var onClipboard = clipsOn && (!notesOn || tab == "clipboard");
        NotificationsHost.Visibility = notesOn && !onClipboard ? Visibility.Visible : Visibility.Collapsed;
        SearchRow.Visibility = HistoryList.Visibility = HistoryFooter.Visibility = onClipboard ? Visibility.Visible : Visibility.Collapsed;
        var simple = s.ConnectionMode == "direct";
        ClipLockNote.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
        if (!notesOn && !clipsOn)
        {
            EmptyHistory.Visibility = Visibility.Visible;
            EmptyTitle.Text = "Notifications and the clipboard are off";
            EmptyText.Text = "Turn them on in Settings → Features.";
            return;
        }
        if (!onClipboard) EmptyHistory.Visibility = Visibility.Collapsed;
        // Cards only while the panel is shown: a phone can send a hundred notifications on
        // connecting (#4), and the hidden panel needn't lay them out.
        if (IsShown) notificationList.Render(s);
        if (!onClipboard) return;

        var query = SearchBox.Text.Trim();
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
        EmptyHistory.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
        MediaRow.Visibility = now != null ? Visibility.Visible : Visibility.Collapsed;
        if (now == null) return;
        MediaTitle.Text = now.Title;
        MediaSubtitle.Text = string.Join(" – ", new[] { now.Artist, now.App }.Where(t => t.Length > 0));
        var open = now.App.Length > 0 ? $"Open {now.App} on this PC" : "Open on this PC";
        ToolTipService.SetToolTip(MediaOpen, open);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MediaOpen, $"{now.Title}. {open}");
        MediaPrev.Visibility = now.Can.Contains("prev") ? Visibility.Visible : Visibility.Collapsed;
        MediaNext.Visibility = now.Can.Contains("next") ? Visibility.Visible : Visibility.Collapsed;
        MediaPlayIcon.Glyph = now.Playing ? "" : "";
        var play = now.Playing ? "Pause" : "Play";
        ToolTipService.SetToolTip(MediaPlay, play);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(MediaPlay, play);
        if (now.ArtId == mediaArtShown) return;
        mediaArtShown = now.ArtId;
        if (MediaArt.For(now.ArtId) is { } jpeg)
        {
            var image = new BitmapImage { DecodePixelHeight = 72 };
            MediaArtImage.Source = image;
            _ = SetSourceAsync(image, jpeg);
        }
        else
        {
            MediaArtImage.Source = null;
        }
    }

    private void OnMediaOpen(object sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Media is not { } now || now.Package.Length == 0) return;
        HidePanel();
        EngineHost.Command("openPackage", new { package = now.Package });
    }

    private void OnMediaPlay(object sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "toggle" });
    private void OnMediaPrev(object sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "prev" });
    private void OnMediaNext(object sender, RoutedEventArgs e) => EngineHost.Command("media", new { @do = "next" });

    // MARK: Photos

    private readonly Dictionary<long, BitmapImage> thumbnails = [];
    private List<long> shownPhotos = [];

    /// The phone's recent photos and screenshots (newest first): click one to open it here.
    private void RenderPhotos(Snapshot s)
    {
        var items = s.Connected ? s.Photos?.Items ?? [] : [];
        PhotoScroller.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        var image = new BitmapImage { DecodePixelHeight = 128 };
        thumbnails[id] = image;
        _ = SetSourceAsync(image, jpeg);
    }

    internal static async Task SetSourceAsync(BitmapImage image, byte[] jpeg)
    {
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(jpeg));
        stream.Seek(0);
        await image.SetSourceAsync(stream);
    }

    private UIElement PhotoTile(PhonePhoto photo)
    {
        var picture = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(8),
            Background = thumbnails.TryGetValue(photo.Id, out var image)
                ? new ImageBrush { ImageSource = image, Stretch = Stretch.UniformToFill }
                : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
        };
        return PhotoTiles.Tile(photo, picture, () => thumbnails.GetValueOrDefault(photo.Id));
    }

    /// The last tile in the strip: all of the phone's photos, in their own window.
    private UIElement SeeAllTile()
    {
        var content = new StackPanel
        {
            Spacing = 2, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new FontIcon { Glyph = "\uE8B9", FontSize = 16 },
                new TextBlock { Text = "See all", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center },
            },
        };
        var button = new Button
        {
            Width = 64, Height = 64, Padding = new Thickness(0), CornerRadius = new CornerRadius(8), Content = content,
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
        };
        ToolTipService.SetToolTip(button, "Browse all the photos on your phone");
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

    private void OnSearch(object sender, TextChangedEventArgs e) => Render(EngineHost.Current);
    private void OnFilter(object sender, SelectionChangedEventArgs e) => Render(EngineHost.Current);

    private void OnClipClick(object sender, ItemClickEventArgs e) => EngineHost.Command("use", new { id = ((ClipRow)e.ClickedItem).Id });
    private void OnUseClip(object sender, RoutedEventArgs e) => EngineHost.Command("use", new { id = (string)((FrameworkElement)sender).Tag });
    private void OnDeleteClip(object sender, RoutedEventArgs e) => EngineHost.Command("delete", new { id = (string)((FrameworkElement)sender).Tag });

    private void OnClearAll(object sender, RoutedEventArgs e)
    {
        ClearFlyout.Hide();
        EngineHost.Command("clearHistory");
    }

    private void OnUseHere(object sender, RoutedEventArgs e) => EngineHost.Command("useHere");

    private void OnRetry(object sender, RoutedEventArgs e) => EngineHost.Command("retryNow");

    private void OnTrouble(object sender, RoutedEventArgs e) => ShowTroubleConfirm(true);

    private void OnTroubleCancel(object sender, RoutedEventArgs e) => ShowTroubleConfirm(false);

    /// "Set up again": forget the phone and open setup.
    private void OnSetUpAgain(object sender, RoutedEventArgs e)
    {
        ShowTroubleConfirm(false);
        EngineHost.Command("resetSetup");
        SetupRequested?.Invoke();
    }

    private void ShowTroubleConfirm(bool confirm)
    {
        TroubleButton.Visibility = confirm ? Visibility.Collapsed : Visibility.Visible;
        TroubleConfirm.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
        TroubleText.Text = confirm ? $"Forget {EngineHost.Current.PhoneName} and set it up again?"
            : $"Having trouble finding your {EngineHost.Current.PhoneName}? You can set it up again.";
    }

    private readonly NotificationList notificationList = new();
    private string tab = "notifications";

    private void OnTab(SelectorBar sender, SelectorBarSelectionChangedEventArgs e)
    {
        if (sender.SelectedItem?.Tag is not string chosen || chosen == tab) return;
        tab = chosen;
        AppSettings.Set("Panel.tab", tab);
        Render(EngineHost.Current);
    }

    private void OnMute(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).Tag is string tag && int.TryParse(tag, out var hours))
            EngineHost.Command("muteNotifications", new { hours });
        else
            EngineHost.Command("muteNotifications");
    }

    private void OnUnmute(object sender, RoutedEventArgs e) => EngineHost.Command("unmuteNotifications");

    /// "Until 15:30. What arrives meanwhile shows then." (a weekday when it's not today).
    private static string MutedWords(Snapshot s)
    {
        if (s.MutedIndefinitely == true || s.MutedUntil is not { } ms) return "Until you turn them back on.";
        var until = DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        var time = until.ToString(until.Date == DateTime.Today ? "t" : "ddd t");
        return $"Until {time}. What arrives meanwhile shows then.";
    }
    private void OnSetUp(object sender, RoutedEventArgs e) => SetupRequested?.Invoke();
    private void OnSettings(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void OnMessages(object sender, RoutedEventArgs e)
    {
        HidePanel();
        MessagesRequested?.Invoke();
    }

    private void OnCalls(object sender, RoutedEventArgs e)
    {
        HidePanel();
        CallsRequested?.Invoke();
    }

    private async void OnFiles(object sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Locked.Contains("files")) { await ExplainLocked("Browsing the phone's files"); return; }
        HidePanel();
        FilesRequested?.Invoke();
    }

    private async void OnPhone(object sender, RoutedEventArgs e)
    {
        if (EngineHost.Current.Locked.Contains("phoneApps")) { await ExplainLocked("Phone apps in windows"); return; }
        HidePanel();
        PhoneRequested?.Invoke();
    }

    /// The clipboard's one-line note: the full explanation, with the way to the full setup.
    private async void OnClipGetMore(object sender, RoutedEventArgs e) =>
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
            XamlRoot = Content.XamlRoot,
            Title = $"{feature} needs Wireless debugging",
            Content = new TextBlock { Text = LockedFeatures.Explanation, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Get More Features…",
            CloseButtonText = "Not Now",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        EngineHost.Command("useWirelessDebugging");
        HidePanel();
        SetupPageRequested?.Invoke("phone");
    }

    private async void OnReinstall(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Reinstall the phone app?",
            Content = "The phone app is removed and installed again. Its permissions are set up again automatically; nothing on this PC changes.",
            PrimaryButtonText = "Reinstall",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) EngineHost.Command("reinstallPhoneApp");
    }

    private void OnShowTransfer(object sender, RoutedEventArgs e)
    {
        var id = (string)((FrameworkElement)sender).Tag;
        var path = EngineHost.Current.Transfers.FirstOrDefault(t => t.Id == id)?.Path;
        if (path == null) return;
        // The engine's paths use "/"; Explorer's /select only takes "\" (else it opens its default folder).
        path = Path.GetFullPath(path.Replace('/', '\\'));
        // Explorer by its full path: never one found in the working directory.
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (File.Exists(path)) Process.Start(explorer, $"/select,\"{path}\"");
    }

    private void OnDismissTransfer(object sender, RoutedEventArgs e) =>
        EngineHost.Command("dismissTransfer", new { id = (string)((FrameworkElement)sender).Tag });

    private async void OnSendFiles(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        keepOpen = true;
        try
        {
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) EngineHost.Command("sendFiles", new { paths = files.Select(f => f.Path).ToArray() });
        }
        finally
        {
            keepOpen = false;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || PhotoTiles.IsOurs(e.DataView)) return; // a phone photo isn't sent back
        var connected = EngineHost.Current.Connected;
        e.AcceptedOperation = connected ? DataPackageOperation.Copy : DataPackageOperation.None;
        var phone = EngineHost.Current.PhoneName;
        DropTitle.Text = connected ? $"Drop to send to your {phone}" : $"{phone} isn't connected";
        DropText.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        var brush = connected ? new SolidColorBrush(Colors.LimeGreen) : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        DropBorder.Stroke = brush;
        DropIcon.Foreground = brush;
        DropOverlay.Visibility = Visibility.Visible;
    }

    private void OnDragLeave(object sender, DragEventArgs e) => DropOverlay.Visibility = Visibility.Collapsed;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!EngineHost.Current.Connected || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        var paths = items.OfType<StorageFile>().Select(f => f.Path).Where(p => p.Length > 0).ToArray();
        if (paths.Length > 0) EngineHost.Command("sendFiles", new { paths });
    }
}

/// A clipboard history row.
public sealed record ClipRow(string Id, string Preview, string Meta, string Glyph, Visibility NewVisibility)
{
    public ClipRow(Clip clip, string phone, bool isNew) : this(
        clip.Id,
        clip.Text.Length > 400 ? clip.Text[..400] : clip.Text,
        $"{(clip.FromPhone ? phone : "This PC")}, {Relative(clip.When)}",
        clip.FromPhone ? "\uE8EA" : "\uE7F4",
        isNew ? Visibility.Visible : Visibility.Collapsed)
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
    Visibility InProgressVisibility, Visibility ShowVisibility, Visibility DismissVisibility)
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
        t.ToPhone ? "\uE898" : "\uE896",
        t.Status == "inProgress" ? Visibility.Visible : Visibility.Collapsed,
        t.Status == "done" && t.Path != null ? Visibility.Visible : Visibility.Collapsed,
        t.Status == "inProgress" ? Visibility.Collapsed : Visibility.Visible)
    { }
}
