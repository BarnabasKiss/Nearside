using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Nearside.Engine;
using Nearside.Video;

namespace Nearside;

/// A phone window: the phone's home screen, or one app, streamed from the phone. The mouse (or a
/// finger, or a pen) works as a finger; the wheel scrolls; typing goes to the app. As on the Mac:
/// a size (Phone, Foldable, Tablet) changes the display on the phone, so the app lays itself out
/// again; dragging the window's edge only zooms the picture (the window keeps the screen's shape),
/// remembered per size; the home screen has Recents (drawn here from the phone's list) and a dock.
public sealed class PhoneWindow : Window
{
    private static readonly Dictionary<long, PhoneWindow> Open = [];
    /// The toolbar's width: a strip on the window's right, beside the picture (as on the Mac).
    private const double ToolbarWidth = 44;
    private static readonly string[] Sizes = ["phone", "foldable", "tablet"];

    private readonly long id;
    /// The app in it; null for the phone window (its home screen).
    private readonly string? package;
    private readonly StackPanel toolbar;
    private readonly Dictionary<string, Button> sizeButtons = [];
    private string size;
    /// The screen shown (the display minus the phone's status bar), in dp.
    private double shownWidthDp = 400, shownHeightDp = 800;
    private readonly Recents recents;
    /// Linux: the picture's panel (VideoView puts its OpenGL control, or a bitmap, in it).
    private readonly Grid panel = new() { Background = Brushes.Black };
    private readonly Border keyTarget = new() { Focusable = true };
    private readonly VideoView view;
    private readonly Border overlay = new() { IsVisible = false };
    private readonly TextBlock overlayText = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280 };
    private readonly ProgressRing overlayRing = new() { IsActive = true, Width = 28, Height = 28 };
    /// Reopen (or Bring Back) | Close Window, under the words when the app was closed on the phone
    /// or moved to it (as on the Mac).
    private readonly Button reopenButton = new() { Content = "Reopen" };
    private readonly StackPanel overlayButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
    /// Go Back | Open on Phone, when the app hides the screen it's on (a profile photo): Back
    /// usually leaves that screen, and the rest of the app works here (as on the Mac).
    private readonly StackPanel secureButtons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    /// A few seconds' message over the picture (dropped files the app couldn't take).
    private readonly Border notice = new()
    {
        IsVisible = false, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(16, 0, 16, 24), Padding = new Thickness(14, 8, 14, 9), CornerRadius = new CornerRadius(16),
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x20, 0x20, 0x24)),
        Child = new TextBlock { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap },
    };
    private DispatcherTimer? noticeTimer;

    private void ShowNotice(string text)
    {
        ((TextBlock)notice.Child!).Text = text;
        notice.IsVisible = true;
        noticeTimer?.Stop();
        noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        noticeTimer.Tick += (_, _) => { noticeTimer?.Stop(); notice.IsVisible = false; };
        noticeTimer.Start();
    }
    /// Pointers down on the picture, as the phone's pointer numbers (0 for the mouse).
    private readonly Dictionary<int, byte> fingers = [];

    /// Opens the phone's home screen (no `app`) or an app; null if the phone isn't connected.
    /// Opens one after Windows Hello, if asked for (see AuthGate).
    public static async Task<PhoneWindow?> OpenAsync(string? package = null, string? activity = null, string? label = null, string? notification = null)
    {
        // The simple setup has no phone-app windows: every way in says so, with the way to get them.
        if (!AppSettings.PhoneAppsAvailable) { LockedPrompt.Show?.Invoke("Phone apps in windows"); return null; }
        var owner = Open.Values.FirstOrDefault();
        if (!await AuthGate.AuthenticateAsync(owner, opening: true)) return null;
        return OpenWindow(package, activity, label, notification);
    }

    /// With `notification`, the app opens at that notification (its call, its chat).
    private static PhoneWindow? OpenWindow(string? package = null, string? activity = null, string? label = null, string? notification = null)
    {
        var id = VideoRouter.NextId();
        var window = new PhoneWindow(id, label ?? "Phone", package);
        VideoRouter.Add(id, new PhoneStream(id, window.view));
        var request = JsonSerializer.Serialize(new { id, size = window.size, package, activity, label, notification });
        var reply = OpenSession(request);
        if (reply == null)
        {
            VideoRouter.Remove(id);
            window.Close();
            return null;
        }
        Open[id] = window;
        window.SendLayout();
        window.shownWidthDp = reply.Value.GetProperty("shownWidthDp").GetDouble();
        window.shownHeightDp = reply.Value.GetProperty("shownHeightDp").GetDouble();
        window.Place(keepTop: false);
        window.Show();
        window.Activate();
        return window;
    }

    /// Demo (--demo --app-window): an app's window with no phone behind it, to see its toolbar.
    public static PhoneWindow ShowDemo(string package, string label)
    {
        var window = new PhoneWindow(VideoRouter.NextId(), label, package);
        window.Place(keepTop: false);
        window.Show();
        window.Activate();
        return window;
    }

    /// Linux: --video-test <file.h264>: a window with no phone behind it, fed an H.264 Annex B
    /// file at 60 frames a second, as a session would (see VideoTest).
    internal static PhoneWindow ShowTest(string label)
    {
        var window = new PhoneWindow(VideoRouter.NextId(), label, null) { testing = true };
        window.shownWidthDp = 1080 / 2.625;
        window.shownHeightDp = 2400 / 2.625;
        window.Place(keepTop: false);
        window.Show();
        window.Activate();
        window.ShowOverlay("", busy: false);
        window.sessionState = null;
        window.Overlay();
        return window;
    }

    internal VideoView View => view;
    internal long Id => id;
    private bool testing;

    private static unsafe JsonElement? OpenSession(string request)
    {
        var p = Native.SessionOpen(request);
        if (p == null) return null;
        try
        {
            return JsonDocument.Parse(Marshal.PtrToStringUTF8((nint)p)!).RootElement.Clone();
        }
        finally
        {
            Native.Free(p);
        }
    }

    /// A session event (from EngineHost), for its window.
    public static void Route(JsonElement e)
    {
        if (Open.TryGetValue(e.GetProperty("id").GetInt64(), out var window)) window.Handle(e);
    }

    private PhoneWindow(long id, string title, string? package)
    {
        this.id = id;
        this.package = package;
        Title = title;
        // An app's window is that app on the taskbar (its own button and icon), not Nearside.
        if (package != null) WindowIdentity.Set(this, package);
        Icon = new WindowIcon((package != null ? WindowIdentity.ExistingIcon(package) : null)
                              ?? System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        view = new VideoView(panel);
        size = AppSettings.Get(SizeKey) is { } saved && Sizes.Contains(saved) ? saved : "phone";

        toolbar = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4, Margin = new Thickness(4, 8, 4, 8), Width = ToolbarWidth - 8 };
        // The phone window: the phone's own buttons, then sizes. An app's window: Back (on the
        // app's first screen it closes the app, as on the phone), sizes and moving it to the phone.
        if (package != null)
        {
            toolbar.Children.Add(ToolButton("", "Back (Esc)", () => Command("back")));
            toolbar.Children.Add(Separator());
        }
        else
        {
            toolbar.Children.Add(ToolButton("", "Back (Esc)", GoBack));
            toolbar.Children.Add(ToolButton("", "Home", () => { recents?.Hide(); Command("home"); }));
            toolbar.Children.Add(ToolButton("", "Recents", ToggleRecents));
            bellButton = ToolButton("", "Notifications", ToggleNotifications);
            toolbar.Children.Add(bellButton);
            toolbar.Children.Add(Separator());
        }
        foreach (var (name, glyph, tip) in new[] { ("phone", "", "Phone size"), ("foldable", "", "Foldable size"), ("tablet", "", "Tablet size") })
        {
            var button = ToolButton(glyph, tip, () => SetSize(name));
            sizeButtons[name] = button;
            toolbar.Children.Add(button);
        }
        if (package != null)
        {
            toolbar.Children.Add(Separator());
            toolbar.Children.Add(ToolButton("", "Open on the phone", () => Command("openOnPhone")));
        }
        ShowSize();

        overlay.Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush");
        overlay.Child = new StackPanel
        {
            Spacing = 12, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            Children = { overlayRing, overlayText, overlayButtons, secureButtons },
        };
        var back = new Button { Content = "Go Back" };
        back.Classes.Add("accent");
        back.Click += (_, _) => Command("back");
        var toPhone = new Button { Content = "Open on Phone" };
        toPhone.Click += (_, _) => Command("openOnPhone");
        secureButtons.Children.Add(back);
        secureButtons.Children.Add(toPhone);
        reopenButton.Classes.Add("accent");
        reopenButton.Click += (_, _) =>
        {
            Close();
            _ = OpenAsync(package, null, title);
        };
        var closeWindow = new Button { Content = "Close Window" };
        closeWindow.Click += (_, _) => Close();
        overlayButtons.Children.Add(reopenButton);
        overlayButtons.Children.Add(closeWindow);
        var stage = new Grid { Background = Brushes.Black };
        recents = new Recents(pick: task => { Command("front", new { task }); }, remove: task => Command("removeTask", new { task }),
                              home: () => Command("home"));
        stage.Children.Add(panel);
        stage.Children.Add(recents.Root);
        // The phone's notifications over the screen (the phone window's bell), as on the Mac.
        notes.OpenHere = note => { HideNotifications(); Command("openNotification", new { key = note.Key }); };
        notesLayer.Children.Add(new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Top,
            Padding = new Thickness(0, 12, 0, 0), Child = notesHeader,
        });
        notesLayer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        notesLayer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(notes.Root, 1);
        notesLayer.Children.Add(notes.Root);
        notesLayer.Tapped += (_, e) => { if (e.Source == notesLayer) HideNotifications(); };
        stage.Children.Add(notesLayer);
        stage.Children.Add(overlay);
        stage.Children.Add(notice);
        // Files dropped on the picture: shared with the app on screen (as on the Mac).
        DragDrop.SetAllowDrop(stage, true);
        stage.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            e.DragEffects = !covered && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
        });
        stage.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (covered || e.DataTransfer.TryGetFiles() is not { } items) return;
            var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().Where(p => p.Length > 0 && File.Exists(p)).ToList();
            if (paths.Count < items.Length) ShowNotice("Folders can't be shared yet");
            if (paths.Count > 0) Command("share", new { paths });
        });
        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The picture can't take keyboard focus, so it sits in a control that can: typing reaches
        // the phone whatever was focused before (a button that went away left keys going nowhere).
        keyTarget.Child = stage;
        root.Children.Add(keyTarget);
        Grid.SetColumn(toolbar, 1);
        root.Children.Add(toolbar);
        Content = root;
        ShowOverlay("Opening…", busy: true);

        panel.PointerPressed += OnPressed;
        panel.PointerMoved += OnMoved;
        panel.PointerReleased += OnReleased;
        panel.PointerCaptureLost += OnCanceled;
        panel.PointerExited += (_, e) => { if (e.Pointer.Type == PointerType.Mouse && !fingers.ContainsKey(e.Pointer.Id)) Mouse(1, e); };
        panel.PointerWheelChanged += OnWheel;
        // Linux: keys are taken on their way down (tunnelling), before any control, so Tab and the
        // arrows reach the phone rather than moving focus between the toolbar's buttons.
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(TextInputEvent, (_, e) =>
        {
            if (recents.Shown || covered || notesLayer.IsVisible || e.Text is not { Length: > 0 } text) return;
            if (text.All(c => c >= ' ' && c != '\u007f')) Command("text", new { text });
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        Activated += (_, _) =>
        {
            StopReturn();
            // Linux: no WM_INPUTLANGCHANGE reaches the window; the layout is told again each time
            // it's used, so a layout switched meanwhile counts.
            SendLayout();
            if (covered) _ = UncoverAsync();
            if (!covered) Command("visibility", new { v = 0 });
            FocusKeys();
        };
        Deactivated += (_, _) =>
        {
            if (!covered) Command("visibility", new { v = 2 });
        };
        AuthGate.Locked += Cover;
        PropertyChanged += (_, e) =>
        {
            // Minimised: no video until it's back (activating it again says so).
            if (e.Property == WindowStateProperty && WindowState == WindowState.Minimized)
            {
                Command("visibility", new { v = 1 });
                ScheduleReturn();
            }
        };
        AppSettings.KeyboardLayoutChanged += SendLayout;
        // Linux: there's no WM_SIZING to keep the window's shape while its edge is dragged, so it
        // is put back in shape once the drag stops (see KeepShape).
        Resized += (_, e) =>
        {
            if (e.Reason != WindowResizeReason.User) return;
            shapeTimer.Stop();
            shapeTimer.Start();
        };
        shapeTimer.Tick += (_, _) =>
        {
            shapeTimer.Stop();
            KeepShape();
        };
        // Frame rate and decode time in the log while open (no picture content).
        var statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        statsTimer.Tick += (_, _) =>
        {
            if (!testing && VideoRouter.Get(id)?.TakeStats() is { Frames: > 0 } stats)
            {
                var drawn = view.TakeStats();
                Log.Info($"phone window {id}: {stats.Frames / 5.0:0.#} fps, {stats.DecodeMs:0.0} ms to decode, {drawn.DrawMs:0.0} ms to draw, {drawn.Dropped} not drawn");
            }
        };
        statsTimer.Start();
        EngineHost.Changed += NotificationsChanged;
        NotificationsChanged(EngineHost.Current);
        Closed += (_, _) =>
        {
            StopReturn();
            AppSettings.KeyboardLayoutChanged -= SendLayout;
            EngineHost.Changed -= NotificationsChanged;
            AuthGate.Locked -= Cover;
            statsTimer.Stop();
            shapeTimer.Stop();
            if (!testing) Command("close"); // always (closing twice is harmless): the bridge forgets the window
            Open.Remove(id);
            VideoRouter.Remove(id);
            view.Dispose();
        };
    }

    // MARK: Size and zoom

    /// The size is per app (the phone window has its own), as on the Mac; the zoom per size.
    private string SizeKey => package == null ? "PhoneWindow.size" : $"PhoneApp.size.{package}";
    private string ZoomKey => $"{(package == null ? "PhoneWindow" : "PhoneApp")}.zoom.{size}";

    /// The screen the window is on (or the main one): its work area in DIPs, and its scale.
    private (PixelRect Area, double Scale) WorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        return screen != null ? (screen.WorkingArea, screen.Scaling) : (new PixelRect(0, 0, 1920, 1080), 1);
    }

    /// Window DIPs per dp: as saved for this size, else what fits the screen (at most 1).
    private double Zoom
    {
        get
        {
            if (double.TryParse(AppSettings.Get(ZoomKey), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var saved)
                && saved is >= 0.2 and <= 3) return saved;
            var (area, scale) = WorkArea();
            double screenW = area.Width / scale, screenH = area.Height / scale;
            var fit = Math.Min(1, Math.Min((screenW * 0.92 - ToolbarWidth) / shownWidthDp, screenH * 0.9 / shownHeightDp));
            return Math.Max(0.3, Math.Floor(fit * 20) / 20);
        }
    }

    /// The window at the zoom; with `keepTop`, where it is (a size change grows it downwards).
    private void Place(bool keepTop)
    {
        var zoom = Zoom;
        var position = Position;
        placing = true;
        Width = shownWidthDp * zoom + ToolbarWidth;
        Height = shownHeightDp * zoom;
        (lastPlacedWidth, lastPlacedHeight) = (Width, Height);
        placing = false;
        if (!keepTop) return;
        // Kept on the screen it's on.
        var (area, scale) = WorkArea();
        int outerW = (int)(Width * scale), outerH = (int)(Height * scale);
        int x = Math.Clamp(position.X, area.X, Math.Max(area.X, area.X + area.Width - outerW));
        int y = Math.Clamp(position.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - outerH));
        Position = new PixelPoint(x, y);
    }

    private bool placing;
    private readonly DispatcherTimer shapeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private void SetSize(string name)
    {
        if (name == size || covered) return;
        size = name;
        AppSettings.Set(SizeKey, name);
        ShowSize();
        recents.Hide();
        Command("resize", new { size = name }); // the "size" event fits the window
    }

    private void ShowSize()
    {
        foreach (var (name, button) in sizeButtons)
        {
            button.Background = name == size ? Blocks.Subtle : Brushes.Transparent;
        }
    }

    /// Dragging an edge: the window keeps the screen's shape (plus the toolbar), and the zoom it
    /// ends at is remembered for this size.
    /// Linux: once the drag has stopped for a moment; the width leads, unless only the height moved.
    private void KeepShape()
    {
        if (placing || WindowState != WindowState.Normal) return;
        double width = ClientSize.Width, height = ClientSize.Height;
        // The edge that moved more leads; the other follows.
        var zoom = Math.Abs(height - lastPlacedHeight) > Math.Abs(width - lastPlacedWidth)
            ? height / shownHeightDp
            : Math.Max(1, width - ToolbarWidth) / shownWidthDp;
        if (zoom is >= 0.2 and <= 3) AppSettings.Set(ZoomKey, zoom.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
        Place(keepTop: true);
    }

    private double lastPlacedWidth, lastPlacedHeight;

    private bool tested;
    private readonly List<DispatcherTimer> testTimers = []; // kept, or they're collected unfired

    /// Test hook: NEARSIDE_TEST_PHONE=recents (Recents, then how many apps and pictures came) or
    /// size:<phone|foldable|tablet> (that size, then the window's size), in the log; no pictures.
    private void TestIfAsked()
    {
        var mode = Environment.GetEnvironmentVariable("NEARSIDE_TEST_PHONE");
        if (mode == null || tested) return;
        tested = true;
        void After(double seconds, Action action)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) => { timer.Stop(); action(); };
            testTimers.Add(timer);
            timer.Start();
        }
        After(6, () =>
        {
            if (mode == "recents")
            {
                ToggleRecents();
                After(6, () => Log.Info($"test: recents shown {recents.Shown}, {recents.Counts.Apps} apps, {recents.Counts.Pictures} pictures"));
            }
            else if (mode.StartsWith("size:"))
            {
                var before = ClientSize;
                SetSize(mode[5..]);
                After(4, () => Log.Info($"test: size {size}, shown {shownWidthDp:0}x{shownHeightDp:0} dp, window {before.Width:0}x{before.Height:0} -> {ClientSize.Width:0}x{ClientSize.Height:0} DIPs"));
            }
        });
    }

    // MARK: Navigation and Recents

    private void GoBack()
    {
        if (notesLayer.IsVisible) HideNotifications();
        else if (recents.Shown) recents.Hide();
        else Command("back");
    }

    private Button? bellButton;
    private readonly NotificationList notes = new();
    /// Linux: the list's cards take the app's theme brushes (Blocks), so the layer follows the app's
    /// theme too (Windows: always dark).
    private readonly Grid notesLayer = new()
    {
        IsVisible = false,
        // Opaque: the phone's screen behind made the list hard to read.
        Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush"),
    };
    private readonly TextBlock notesHeader = new()
    {
        Text = "Notifications", FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(16, 0, 16, 6),
        Foreground = Blocks.Primary,
    };

    private void ToggleNotifications()
    {
        if (covered) return;
        if (notesLayer.IsVisible) { HideNotifications(); return; }
        recents.Hide();
        notes.Render(EngineHost.Current);
        notesLayer.IsVisible = true;
    }

    private void HideNotifications()
    {
        notesLayer.IsVisible = false;
        FocusKeys(); // back to the phone (the reply box had them)
    }

    /// The list follows the phone; the bell shows how many there are.
    private void NotificationsChanged(Snapshot s)
    {
        if (bellButton == null) return;
        var count = s.Connected ? s.Notifications.Count : 0;
        Blocks.Describe(bellButton, count > 0 ? $"Notifications ({count})" : "Notifications");
        bellButton.Content = count > 0
            ? new Grid { Children = { new FontIcon { Glyph = "", FontSize = 14 }, new Ellipse { Width = 7, Height = 7, Fill = Blocks.Brush("AccentFillColorDefaultBrush"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -3, 0) } } }
            : new FontIcon { Glyph = "", FontSize = 14 };
        if (notesLayer.IsVisible) notes.Render(s);
    }

    private void ToggleRecents()
    {
        if (covered) return;
        if (recents.Shown)
        {
            recents.Hide();
            return;
        }
        recents.Show();
        Command("recents"); // the "tasks" event lists them, then a "snapshot" each
    }

    private void Handle(JsonElement e)
    {
        switch (e.GetProperty("kind").GetString())
        {
            case "state":
                var state = e.GetProperty("state").GetString();
                Log.Info($"phone window {id}: {state}");
                switch (state)
                {
                    case "showing":
                        sessionState = null;
                        Overlay();
                        TestIfAsked();
                        break;
                    case "opening": ShowOverlay("Opening…", busy: true); break;
                    case "reconnecting": ShowOverlay("Reconnecting…", busy: true); break;
                    case "exited":
                        reopenButton.Content = "Reopen";
                        ShowOverlay($"{Title} was closed on your phone.", busy: false, reopen: package != null);
                        break;
                    case "movedToPhone":
                        // Opened on the phone: the window stays, to bring it back (as on the Mac).
                        reopenButton.Content = "Bring Back";
                        ShowOverlay($"{Title} moved to your phone.", busy: false, reopen: package != null);
                        break;
                    case "movedToComputer":
                        // Opened on another computer (the phone is shared): Bring Back takes it back.
                        reopenButton.Content = "Bring Back";
                        ShowOverlay($"{Title} moved to {(e.TryGetProperty("computer", out var c) ? c.GetString() : null) ?? "another computer"}.", busy: false, reopen: true);
                        break;
                    case "busy": ShowOverlay("Your phone can't show another window right now. Close one and try again.", busy: false); break;
                    case "failed": ShowOverlay(e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "Couldn't open.", busy: false); break;
                    case "closed":
                        Close();
                        break;
                }
                break;
            case "shareFailed":
                ShowNotice(e.GetProperty("accepts").GetBoolean() ? $"Couldn't share the files with {Title}" : $"{Title} can't open files like these");
                break;
            case "crop":
                view.SetCrop(e.GetProperty("top").GetInt32(), e.GetProperty("bottom").GetInt32());
                break;
            case "size":
                shownWidthDp = e.GetProperty("shownWidthDp").GetDouble();
                shownHeightDp = e.GetProperty("shownHeightDp").GetDouble();
                Place(keepTop: true);
                break;
            case "tasks":
                Log.Info($"phone window {id}: recents: {e.GetProperty("tasks").GetArrayLength()} apps");
                recents.SetTasks(e.GetProperty("tasks").EnumerateArray().Select(t => new Recents.Entry(
                    t.GetProperty("id").GetInt32(), t.GetProperty("package").GetString() ?? "",
                    t.TryGetProperty("label", out var l) ? l.GetString() : null,
                    t.TryGetProperty("icon", out var i) ? i.GetString() : null)).ToList());
                break;
            case "snapshot":
                _ = recents.SetSnapshotAsync(e.GetProperty("task").GetInt32(), Convert.FromBase64String(e.GetProperty("png").GetString() ?? ""));
                break;
            case "icon":
                if (package != null) SetAppIcon(e.GetProperty("path").GetString() ?? "", e.GetProperty("adaptive").GetBoolean());
                break;
            case "secure":
                secure = e.GetProperty("on").GetBoolean();
                Overlay();
                break;
        }
    }

    private void SetAppIcon(string png, bool adaptive)
    {
        if (package == null || png.Length == 0) return;
        if (WindowIdentity.Icon(package, png, adaptive) is { } icon && Open.ContainsKey(id)) Icon = new WindowIcon(icon);
    }

    private bool covered;
    /// What the session says (its overlay text and spinner; null while showing) and whether the
    /// app blocks capture: the overlay comes from these and `covered`, in Overlay().
    private (string Text, bool Busy, bool Reopen)? sessionState = ("Opening…", true, false);
    private bool secure;

    /// The PC locked: the window shows nothing, takes no input and gets no video until Windows
    /// Hello says it's you.
    private void Cover()
    {
        // Fingers down are lifted first (nothing reaches the phone once covered).
        foreach (var finger in fingers.Values) Command("touch", new { a = 3, p = finger, x = 0f, y = 0f });
        fingers.Clear();
        covered = true;
        recents.Hide();
        foreach (var button in toolbar.Children.OfType<Control>()) button.IsEnabled = false;
        Command("visibility", new { v = 1 });
        Overlay();
    }

    private async Task UncoverAsync()
    {
        if (!await AuthGate.AuthenticateAsync(this, opening: false)) return;
        covered = false;
        foreach (var button in toolbar.Children.OfType<Control>()) button.IsEnabled = true;
        Overlay();
        Command("visibility", new { v = 0 });
    }

    private void ShowOverlay(string text, bool busy, bool reopen = false)
    {
        sessionState = (text, busy, reopen);
        Overlay();
    }

    /// The one place the overlay is decided: the lock first, then a capture-blocking app, then the
    /// session's state.
    private void Overlay()
    {
        (string Text, bool Busy, bool Reopen)? shown = covered ? ("Locked. Click to show it again.", false, false)
            : secure ? ($"{Title} hides this screen from recordings and other displays. Go back to keep using it here, or open it on your phone.", false, false)
            : sessionState;
        overlay.IsVisible = shown != null;
        if (shown is { } s)
        {
            overlayText.Text = s.Text;
            overlayRing.IsVisible = s.Busy;
            overlayButtons.IsVisible = s.Reopen;
        }
        secureButtons.IsVisible = !covered && secure;
    }

    /// The keyboard layout for what's typed here (KeyboardLayout), so the phone types the same
    /// characters.
    private void SendLayout()
    {
        var hint = KeyboardLayout.Hint();
        if (hint.Length > 0) Command("layout", new { hint });
    }

    /// Settings → Phone apps: a window left minimised that long sends its app back to the phone.
    private DispatcherTimer? returnTimer;

    private void ScheduleReturn()
    {
        StopReturn();
        var minutes = AppSettings.ReturnAfterMinutes;
        if (minutes <= 0) return;
        returnTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        returnTimer.Tick += (_, _) =>
        {
            StopReturn(); // Linux: DispatcherTimer repeats; this one runs once
            Log.Info($"phone window {id}: minimised for {minutes} min, back to the phone");
            Close();
        };
        returnTimer.Start();
    }

    private void StopReturn()
    {
        returnTimer?.Stop();
        returnTimer = null;
    }

    private void Command(string name, object? fields = null)
    {
        // Covered: nothing reaches the phone but hiding it and closing it.
        if (covered && name is not ("visibility" or "close")) return;
        if (testing) return; // Linux: --video-test has no session
        var json = JsonSerializer.SerializeToNode(fields ?? new { })!.AsObject();
        json["c"] = name;
        Native.SessionCommand(id, json.ToJsonString());
    }

    /// A short rule between groups of buttons in the toolbar.
    private static Border Separator() => new()
    {
        Height = 1, Width = 24, Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center,
        Background = Blocks.Brush("DividerStrokeColorDefaultBrush"),
    };

    private static Button ToolButton(string glyph, string tip, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Width = 36, Height = 32, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            // Clicking doesn't take the keys from the phone (and a typed space can't press it).
            Focusable = false,
        };
        button.Classes.Add("subtle");
        Blocks.Describe(button, tip);
        button.Click += (_, _) => action();
        return button;
    }

    // MARK: Input

    /// The pointer within the picture, 0…1 (it may be outside while dragging).
    private (float X, float Y) Normalised(PointerEventArgs e)
    {
        var point = e.GetPosition(panel);
        var (x, y, w, h) = view.PictureRect;
        return ((float)((point.X - x) / w), (float)((point.Y - y) / h));
    }

    private static bool Inside((float X, float Y) p) => p.X is >= 0 and <= 1 && p.Y is >= 0 and <= 1;

    /// Keys to the phone, unless the notifications list (its reply box) is up.
    private void FocusKeys()
    {
        if (!notesLayer.IsVisible) keyTarget.Focus();
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        keyTarget.Focus(NavigationMethod.Pointer);
        if (covered)
        {
            _ = UncoverAsync();
            return;
        }
        var point = Normalised(e);
        if (!Inside(point)) return;
        var properties = e.GetCurrentPoint(panel).Properties;
        if (e.Pointer.Type == PointerType.Mouse && properties.IsRightButtonPressed)
        {
            Mouse(2, e);
            return;
        }
        var finger = e.Pointer.Type == PointerType.Mouse ? (byte)0 : NextFinger();
        fingers[e.Pointer.Id] = finger;
        e.Pointer.Capture(panel);
        Command("touch", new { a = 0, p = finger, x = point.X, y = point.Y });
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        var point = Normalised(e);
        if (fingers.TryGetValue(e.Pointer.Id, out var finger))
        {
            Command("touch", new { a = 2, p = finger, x = Math.Clamp(point.X, 0, 1), y = Math.Clamp(point.Y, 0, 1) });
        }
        else if (e.Pointer.Type == PointerType.Mouse && Inside(point))
        {
            Command("mouse", new { a = 0, x = point.X, y = point.Y }); // hover
        }
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var point = Normalised(e);
        if (fingers.Remove(e.Pointer.Id, out var finger))
        {
            Command("touch", new { a = 1, p = finger, x = Math.Clamp(point.X, 0, 1), y = Math.Clamp(point.Y, 0, 1) });
            e.Pointer.Capture(null);
        }
        else if (e.Pointer.Type == PointerType.Mouse)
        {
            Mouse(3, e);
        }
    }

    private void OnCanceled(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!fingers.Remove(e.Pointer.Id, out var finger)) return;
        Command("touch", new { a = 3, p = finger, x = 0f, y = 0f });
    }

    private byte NextFinger()
    {
        byte n = 1;
        while (fingers.ContainsValue(n)) n++;
        return n;
    }

    private void Mouse(int action, PointerEventArgs e)
    {
        var point = Normalised(e);
        Command("mouse", new { a = action, x = Math.Clamp(point.X, 0, 1), y = Math.Clamp(point.Y, 0, 1) });
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        var point = Normalised(e);
        if (!Inside(point)) return;
        // Linux: Avalonia's delta is in notches already, + up; its horizontal + is left, so it's
        // turned round (the phone wants + up and right, as Windows sends).
        var (h, v) = ((float)-e.Delta.X, (float)e.Delta.Y);
        if (h != 0) Command("scroll", new { x = point.X, y = point.Y, h, v = 0f });
        if (v != 0) Command("scroll", new { x = point.X, y = point.Y, h = 0f, v });
        e.Handled = true;
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (covered)
        {
            e.Handled = true;
            return;
        }
        if (notesLayer.IsVisible)
        {
            // Keys go to the list (a reply box), not the phone; Esc closes it.
            if (e.Key == Key.Escape) { HideNotifications(); e.Handled = true; }
            return;
        }
        if (recents.Shown)
        {
            if (e.Key == Key.Escape) recents.Hide();
            e.Handled = true; // nothing reaches the phone while Recents is up
            return;
        }
        if (testing) return;
        var modifiers = (byte)((e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 1 : 0) | (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? 2 : 0)
                               | (e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? 4 : 0));
        switch (Native.SessionKey(id, VirtualKeys.From(e.Key), modifiers))
        {
            case 0: return; // text: it arrives as characters
            case 2: _ = PasteAsync(); break;
        }
        e.Handled = true;
    }

    /// Ctrl+V: this PC's clipboard text, pasted in the app.
    private async Task PasteAsync()
    {
        string? text = null;
        if (Clipboard is { } clipboard)
        {
            try
            {
                text = await clipboard.TryGetTextAsync();
            }
            catch (Exception e)
            {
                Log.Info($"paste: the clipboard couldn't be read ({e.GetType().Name})");
            }
        }
        Command("paste", new { text });
    }
}

/// Linux only: Avalonia's keys as Windows virtual-key codes (VK_…), which the engine's key map
/// (core's KeyMap+Windows.swift, through nearside_session_key) takes. Only the keys it maps, the
/// letters, digits and punctuation a shortcut can use, and the modifiers; others are 0 (text).
internal static class VirtualKeys
{
    public static ushort From(Key key) => key switch
    {
        >= Key.A and <= Key.Z => (ushort)(0x41 + (key - Key.A)),
        >= Key.D0 and <= Key.D9 => (ushort)(0x30 + (key - Key.D0)),
        >= Key.F1 and <= Key.F12 => (ushort)(0x70 + (key - Key.F1)),
        Key.Enter => 0x0D,
        Key.Tab => 0x09,
        Key.Back => 0x08,
        Key.Delete => 0x2E,
        Key.Escape => 0x1B,
        Key.Space => 0x20,
        Key.Home => 0x24,
        Key.End => 0x23,
        Key.PageUp => 0x21,
        Key.PageDown => 0x22,
        Key.Left => 0x25,
        Key.Up => 0x26,
        Key.Right => 0x27,
        Key.Down => 0x28,
        Key.OemMinus => 0xBD,
        Key.OemPlus => 0xBB,
        Key.OemOpenBrackets => 0xDB,
        Key.OemCloseBrackets => 0xDD,
        Key.OemPipe => 0xDC,
        Key.OemSemicolon => 0xBA,
        Key.OemQuotes => 0xDE,
        Key.OemQuestion => 0xBF,
        Key.OemPeriod => 0xBE,
        Key.OemComma => 0xBC,
        Key.OemTilde => 0xC0,
        Key.LeftShift or Key.RightShift => 0x10,
        Key.LeftCtrl or Key.RightCtrl => 0x11,
        Key.LeftAlt or Key.RightAlt => 0x12,
        _ => 0,
    };
}

/// Linux only (Windows: TaskbarIdentity.cs). A phone app's window as its own app on the taskbar:
/// KDE's task manager groups windows by their X11 class (WM_CLASS), and without one of its own
/// every window would share Nearside's (one entry, Nearside's icon). Each app's windows get the
/// class "nearside-phone-apps-<package>" (the id of the app's desktop entry, when the phone's apps
/// are in the menu: PhoneAppShortcuts), set before the window is first shown, and its icon (with
/// the Nearside badge, as in the menu).
/// Avalonia draws its windows through X11 (XWayland on a Wayland session), so this is the class;
/// a native Wayland window would set its app id instead (xdg_toplevel.set_app_id).
internal static unsafe partial class WindowIdentity
{
    private static readonly string IconFolder = System.IO.Path.Combine(Log.XdgDir("XDG_DATA_HOME", ".local/share"), "Nearside", "window-icons");
    private static nint display;

    public static string Class(string package) => $"nearside-phone-apps-{package}";

    /// Before the window shows, so its taskbar entry starts out in the right group.
    public static void Set(Window window, string package)
    {
        if (!PhoneAppShortcuts.SafePackage(package)) return;
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "XID" } handle) return;
        try
        {
            if (display == 0) display = XOpenDisplay(null);
            if (display == 0) return;
            var name = Marshal.StringToCoTaskMemUTF8(Class(package));
            try
            {
                var hint = new ClassHint { Name = name, Class = name };
                XSetClassHint(display, handle.Handle, &hint);
                XFlush(display);
            }
            finally
            {
                Marshal.FreeCoTaskMem(name);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Info($"taskbar: couldn't set a window's class ({e.GetType().Name})");
        }
    }

    /// The app's icon arrived (a PNG from the phone): drawn once (rounded if full-bleed, with the
    /// badge), then used for the window. Returns the PNG, or null if it couldn't be made.
    public static string? Icon(string package, string png, bool adaptive)
    {
        if (!PhoneAppShortcuts.SafePackage(package)) return null;
        var path = IconPath(package);
        try
        {
            Directory.CreateDirectory(IconFolder);
            // Redrawn when the phone's icon is newer (an app update can change it).
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(png) > File.GetLastWriteTimeUtc(path))
            {
                File.WriteAllBytes(path, PhoneAppShortcuts.Draw(File.ReadAllBytes(png), adaptive));
            }
            return path;
        }
        catch (Exception e)
        {
            Log.Info($"taskbar: no icon for a phone app ({e.GetType().Name})");
            return null;
        }
    }

    private static string IconPath(string package) => System.IO.Path.Combine(IconFolder, $"{package}.png");

    /// The app's icon from an earlier window, if there is one (shown until the phone's arrives).
    public static string? ExistingIcon(string package) =>
        PhoneAppShortcuts.SafePackage(package) && File.Exists(IconPath(package)) ? IconPath(package) : null;

    [StructLayout(LayoutKind.Sequential)]
    private struct ClassHint
    {
        public nint Name, Class;
    }

    [LibraryImport("libX11.so.6")]
    private static partial nint XOpenDisplay(byte* name);

    [LibraryImport("libX11.so.6")]
    private static partial int XSetClassHint(nint display, nint window, ClassHint* hint);

    [LibraryImport("libX11.so.6")]
    private static partial int XFlush(nint display);
}
