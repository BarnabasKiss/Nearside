using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// A small card above the taskbar's corner when a clip arrives from the phone, as the Mac's under
/// the menu bar: who sent it and its start, for four seconds. It never takes focus from what
/// you're doing; click it to dismiss it. Off in Settings ("ShowArrivalCard").
public sealed class ArrivalCard
{
    public const string SettingKey = "ShowArrivalCard";
    public static bool On
    {
        get => AppSettings.Get(SettingKey) != "0";
        set => AppSettings.Set(SettingKey, value ? "1" : "0");
    }

    private Window? window;
    /// The card's window once shown (for the demo's screenshots).
    public Window? Window => window;
    private readonly TextBlock title = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock text = new() { FontSize = 12, MaxLines = 2, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };

    public ArrivalCard()
    {
        timer.Tick += (_, _) => Hide();
        EngineHost.Event += (name, e) =>
        {
            if (name != "clip" || !On) return;
            var id = e.GetProperty("id").GetString();
            // The snapshot that has it comes with the same change: look once it's in.
            Soon(() =>
            {
                if (EngineHost.Current.History.FirstOrDefault(c => c.Id == id) is { } clip) Show(clip, EngineHost.Current.PhoneName);
            });
        };
    }

    private static void Soon(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);

    internal void Show(Clip clip, string phoneName)
    {
        window ??= Make();
        title.Text = $"From {(phoneName.Length > 0 ? phoneName : "your phone")}  ·  copied to this PC";
        text.Text = clip.Text.Trim();
        Place(window);
        window.Show(); // ShowActivated is off: it never takes focus
        timer.Stop();
        timer.Start();
    }

    private void Hide()
    {
        timer.Stop();
        window?.Hide();
    }

    private Window Make()
    {
        // Linux: a borderless, always-on-top window outside the task switcher, shown without focus.
        var w = new Window
        {
            Title = "Copied from your phone", Width = 340, Height = 78, CanResize = false, Topmost = true, ShowInTaskbar = false,
            ShowActivated = false, WindowDecorations = WindowDecorations.BorderOnly,
            Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush"),
        };
        w.Closing += (_, e) => { if (App.EndsApp(e)) return; e.Cancel = true; Hide(); };
        var icon = new FontIcon { Glyph = "", FontSize = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0), Width = 20, Height = 20 };
        var words = new StackPanel { Spacing = 3, Children = { title, text } };
        var grid = new Grid { Margin = new Thickness(13, 11, 13, 11), ColumnSpacing = 11, Background = Brushes.Transparent, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(icon);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        var surface = new Border { Background = Brushes.Transparent, Child = grid };
        surface.Tapped += (_, _) => Hide();
        w.Content = surface;
        return w;
    }

    /// Bottom right, above the taskbar (where the tray is), as the call card.
    /// Linux: the work area's bottom right (a Wayland compositor may place it itself).
    private static void Place(Window w)
    {
        if (w.Screens.Primary is not { } screen) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        int width = (int)(340 * scale), height = (int)(78 * scale), margin = (int)(12 * scale);
        w.Position = new PixelPoint(area.X + area.Width - width - margin, area.Y + area.Height - height - margin);
    }
}
