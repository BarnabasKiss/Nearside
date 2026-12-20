using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// The call in progress, in a small card above the taskbar's corner for as long as it goes on
/// (not while its app is open in a window, which shows the call itself): who, for how long, where
/// it's talked, and Mute and Hang up.
/// Linux: as on Windows, a ringing call is a notification (Notifications: Answer, Decline, a text);
/// this card is the call once it's going.
public sealed class CallCard
{
    private Window? window;
    /// The card's window while a call is shown (for the demo's screenshots).
    public Window? Window => window;
    private readonly TextBlock title = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock detail = new() { FontSize = 12, Foreground = Blocks.Secondary, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border photo = new() { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), ClipToBounds = true };
    private readonly Button route = Round("", "Talk on this PC");
    private readonly Button mute = Round("", "Mute");
    private readonly Button hangUp = Round("", "End call");
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? shownKey;
    private string? shownPhoto = "-"; // nothing drawn yet

    public CallCard()
    {
        hangUp.Background = new SolidColorBrush(Colors.Firebrick);
        ((FontIcon)hangUp.Content!).Foreground = Brushes.White;
        hangUp.Click += (_, _) => { if (shownKey != null) EngineHost.Command("callAct", new { key = shownKey, action = "hangup" }); };
        mute.Click += (_, _) => EngineHost.Command("callMute", new { on = !EngineHost.Current.Calls.Muted });
        route.Click += (_, _) => EngineHost.Command("callAudio", new { here = !EngineHost.Current.Calls.AudioHere });
        clock.Tick += (_, _) => Render(EngineHost.Current);
        EngineHost.Changed += Render;
    }

    private void Render(Snapshot s)
    {
        var calls = s.Calls;
        var call = calls.Show ? calls.List.FirstOrDefault(c => c.Key == calls.Pinned) : null;
        if (call == null)
        {
            shownKey = null;
            clock.Stop();
            window?.Hide();
            return;
        }
        if (window == null) window = Make();
        if (shownKey != call.Key) clock.Start();
        shownKey = call.Key;
        title.Text = call.Title;
        var place = call.IsPhone ? (calls.AudioHere ? "On this PC" : $"On your {s.PhoneName}") : call.Kind;
        detail.Text = call.Since is { } since
            ? $"{place}, {Duration(DateTimeOffset.Now - DateTimeOffset.FromUnixTimeMilliseconds(since))}"
            : place;
        if (call.Photo != shownPhoto)
        {
            shownPhoto = call.Photo;
            photo.Background = call.Photo != null ? Photo(call.Photo) : Blocks.Brush("SubtleFillColorSecondaryBrush");
            photo.Child = call.Photo != null ? null : new FontIcon { Glyph = "", FontSize = 18, Width = 20, Height = 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        // A phone call's sound can move here or back (only with this PC's sound and microphone).
        // Both need Wireless debugging: not in the simple setup.
        var shell = !s.Locked.Contains("callAudio");
        route.IsVisible = call.IsPhone && shell;
        mute.IsVisible = shell;
        ((FontIcon)route.Content!).Glyph = calls.AudioHere ? "" : "";
        ToolTip.SetTip(route, calls.AudioHere ? $"Move the call to your {s.PhoneName}" : "Talk on this PC");
        ((FontIcon)mute.Content!).Glyph = calls.Muted ? "" : "";
        ToolTip.SetTip(mute, calls.Muted ? "Unmute" : "Mute");
        mute.Background = calls.Muted ? Blocks.Brush("AccentFillColorDefaultBrush") : Blocks.Brush("SubtleFillColorSecondaryBrush");
        hangUp.IsEnabled = call.Can.Contains("hangup");
        if (!window.IsVisible)
        {
            Place(window);
            window.Show(); // ShowActivated is off: never takes focus from what you're doing
        }
    }

    private Window Make()
    {
        // Linux: a borderless, always-on-top window outside the task switcher, shown without focus
        // (WinUI's OverlappedPresenter without a title bar, and DesktopAcrylic: here the theme's base).
        var w = new Window
        {
            Title = "Call", Width = 360, Height = 66, CanResize = false, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, WindowDecorations = WindowDecorations.BorderOnly,
            Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png")),
            Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush"),
        };
        w.Closing += (_, e) => e.Cancel = !App.EndsApp(e); // goes when the call ends (or the app does)

        var grid = new Grid { Margin = new Thickness(12), ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        grid.Children.Add(photo);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { title, detail } };
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { route, mute, hangUp } };
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);
        w.Content = grid;
        return w;
    }

    /// Bottom right, above the taskbar (where the tray is).
    /// Linux: the work area's bottom right. A Wayland compositor doesn't let a window place itself,
    /// so on Plasma's Wayland session KWin may put it elsewhere (usually centred, or under the pointer).
    private static void Place(Window w)
    {
        if (w.Screens.Primary is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        int width = (int)(360 * scale), height = (int)(66 * scale), margin = (int)(12 * scale);
        w.Position = new PixelPoint(area.X + area.Width - width - margin, area.Y + area.Height - height - margin);
    }

    private static Button Round(string glyph, string tip)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14, Width = 16, Height = 16 },
            Width = 36, Height = 36, Padding = new Thickness(0), CornerRadius = new CornerRadius(18),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Background = Blocks.Brush("SubtleFillColorSecondaryBrush"),
        };
        ToolTip.SetTip(button, tip);
        return button;
    }

    /// The caller's photo (Windows goes through a file for its image cache; Linux decodes it directly).
    private static IBrush Photo(string base64)
    {
        try
        {
            using var stream = new MemoryStream(Convert.FromBase64String(base64));
            return new ImageBrush(new Bitmap(stream)) { Stretch = Stretch.UniformToFill };
        }
        catch (Exception e) when (e is FormatException or IOException or ArgumentException or InvalidOperationException)
        {
            return Blocks.Brush("SubtleFillColorSecondaryBrush");
        }
    }

    private static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
