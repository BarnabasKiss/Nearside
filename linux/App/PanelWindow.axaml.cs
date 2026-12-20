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
    public event Action? SettingsRequested;
    public event Action? PhoneRequested;
    public event Action? MessagesRequested;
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
            if (name == "photoFetched") PhotoFetched(e);
        };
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
        Render(EngineHost.Current);
        var rendered = started.ElapsedMilliseconds;
        EngineHost.Command("panelOpen", new { open = true }); // the phone's recent photos, while it's open
        Show();
        Activate();
        IsShown = true;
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
        // Not connected: only Settings (full width) of the four.
        SendFilesButton.IsVisible = PhoneButton.IsVisible = s.Connected;
        // Messages only while text messages are on (Settings → Features): Send takes its place.
        MessagesButton.IsVisible = s.Connected && s.Settings.TextMessages;
        Grid.SetColumnSpan(SendFilesButton, s.Settings.TextMessages ? 1 : 2);
        Grid.SetColumn(SendFilesButton, s.Settings.TextMessages ? 2 : 1);
        Grid.SetColumn(SettingsButton, s.Connected ? 3 : 0);
        Grid.SetColumnSpan(SettingsButton, s.Connected ? 1 : 4);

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
        if (!notesOn && !clipsOn)
        {
            EmptyHistory.IsVisible = true;
            EmptyTitle.Text = "Notifications and the clipboard are off";
            EmptyText.Text = "Turn them on in Settings → Features.";
            return;
        }
        if (!onClipboard) EmptyHistory.IsVisible = false;
        notificationList.Render(s);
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
            : $"Copy text on this PC or on your {phone} and it shows up here, ready on both.";
        var count = s.History.Count;
        FooterText.Text = count == 0 ? "" : $"{Items(count)}  ·  Click to copy to both devices";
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
    private static readonly HashSet<string> ImageTypes = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".avif", ".tif", ".tiff"];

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
        // Hover dims the picture slightly.
        var picture = new Border
        {
            Width = 64, Height = 64, CornerRadius = new CornerRadius(8),
            Background = thumbnails.TryGetValue(photo.Id, out var image)
                ? new ImageBrush(image) { Stretch = Stretch.UniformToFill }
                : Blocks.Subtle,
        };
        // Not a Button: a button keeps the pointer, so it can't be dragged out.
        var tile = new ContentControl { Width = 64, Height = 64, Content = picture, Focusable = true, Cursor = new Cursor(StandardCursorType.Hand) };
        tile.PointerEntered += (_, _) => picture.Opacity = 0.85;
        tile.PointerExited += (_, _) => picture.Opacity = 1;
        var description = $"{(photo.IsScreenshot ? "Screenshot" : "Photo")}, {DateTimeOffset.FromUnixTimeMilliseconds(photo.Date).LocalDateTime:g}";
        Blocks.Describe(tile, description);
        void Open() => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "open" });
        tile.Tapped += (_, _) => Open();
        tile.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            Open();
            e.Handled = true;
        };
        // TODO(phase: panel polish): dragging a photo out to a folder or a chat (Windows promises
        // the file through a data provider, pulled with photoFetch for "drag"; FetchForDrag below
        // is ready for it). Avalonia's DragDrop.DoDragDropAsync needs the file up front.
        MenuItem Item(string text, string glyph, string purpose)
        {
            var item = new MenuItem { Header = text, Icon = new FontIcon { Glyph = glyph, FontSize = 14 } };
            item.Click += (_, _) => EngineHost.Command("photoFetch", new { id = photo.Id, @for = purpose });
            return item;
        }
        var menu = new MenuFlyout();
        menu.Items.Add(Item("Open", "", "open"));
        menu.Items.Add(Item("Save to Desktop", "", "desktop"));
        menu.Items.Add(Item("Save to Downloads", "", "save"));
        tile.ContextFlyout = menu;
        return tile;
    }

    /// Photos being pulled for a drag (or pulled: the file stays in the cache until Nearside quits).
    private readonly Dictionary<long, TaskCompletionSource<string?>> dragFetches = [];

    private Task<string?> FetchForDrag(long id)
    {
        if (dragFetches.TryGetValue(id, out var running) && (!running.Task.IsCompleted || running.Task.Result is { } done && File.Exists(done)))
        {
            return running.Task;
        }
        var fetch = new TaskCompletionSource<string?>();
        dragFetches[id] = fetch;
        EngineHost.Command("photoFetch", new { id, @for = "drag" });
        return fetch.Task;
    }

    /// A photo pulled from the phone (marked as downloaded): opened in its app, kept in Downloads,
    /// or handed to a drag.
    private void PhotoFetched(System.Text.Json.JsonElement e)
    {
        string? fetched = e.TryGetProperty("path", out var given) && given.GetString() is { } file && File.Exists(file) ? file : null;
        if (e.GetProperty("for").GetString() == "drag")
        {
            if (dragFetches.TryGetValue(e.GetProperty("id").GetInt64(), out var waiting)) waiting.TrySetResult(fetched);
            return;
        }
        if (fetched is not { } path) return;
        HidePanel(); // out of the way of the window that's about to open
        var purpose = e.GetProperty("for").GetString();
        if (purpose is "save" or "desktop")
        {
            var folder = Desktop.Folder(purpose == "desktop" ? "DESKTOP" : "DOWNLOAD");
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, Path.GetFileName(path));
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
            }
            File.Copy(path, target);
            if (purpose == "save") Desktop.Reveal(target); // the desktop shows it already
        }
        else if (ImageTypes.Contains(Path.GetExtension(path).ToLowerInvariant()))
        {
            // Only pictures open directly (the name comes from the phone): anything else is shown in its folder.
            Desktop.Open(path);
        }
        else
        {
            Desktop.Reveal(path);
        }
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

    private void OnPhone(object? sender, RoutedEventArgs e)
    {
        HidePanel();
        PhoneRequested?.Invoke();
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
        if (path != null && File.Exists(path)) Desktop.Reveal(path);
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
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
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
        $"{(clip.FromPhone ? phone : "This PC")}  ·  {Relative(clip.When)}",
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
            ("done", true) => "Sent  ·  in Download/Nearside on the phone",
            ("done", false) => "Saved to Downloads",
            _ => t.Message ?? "Failed",
        },
        t.ToPhone ? "" : "",
        t.Status == "inProgress",
        t.Status == "done" && t.Path != null,
        t.Status != "inProgress")
    { }
}
