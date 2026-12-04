using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Nearside.Engine;

namespace Nearside;

/// The phone's apps, to open one in a window on this PC: type to find one, Enter opens the first.
/// Recents (the whole phone screen first, then the apps used last) above all apps, as on the Mac.
/// Closes when it loses focus, as Start does.
/// Linux: the grid is a wrap panel per section (WinUI's grouped GridView), its tiles buttons.
public sealed class LauncherWindow : Window
{
    public sealed record AppEntry(string Id, string? Package, string? Activity, string Label, long LastUsed);

    /// A section of the grid: its heading (none for search results) and apps.
    private sealed record Section(string Title, List<AppEntry> Apps);

    private const int Columns = 6;
    private static readonly List<AppEntry> Apps = [];
    private static readonly Dictionary<string, (string Path, bool Adaptive)> Icons = [];
    /// Each icon decoded once for the run: refilled tiles reuse it instead of reading the file again.
    private static readonly Dictionary<string, Bitmap> Images = [];
    private static bool listed;

    private readonly TextBox search = new() { PlaceholderText = "Search your phone's apps", FontSize = 15 };
    private readonly StackPanel sections = new() { Margin = new Thickness(8, 4, 8, 12) };
    private readonly ScrollViewer scroller;
    private readonly TextBlock status = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 40, 0, 0), Foreground = SoftText };
    /// Secondary text on the graphite background.
    private static readonly IBrush SoftText = new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0xA6));
    private static readonly IBrush TileFill = new SolidColorBrush(Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
    /// The icon square of each shown tile, by app id: filled in when its icon arrives.
    private readonly Dictionary<string, Border> tiles = [];
    private readonly List<WrapPanel> panels = [];
    private List<AppEntry> shown = [];
    private string shownKey = "";

    public LauncherWindow()
    {
        Title = "Nearside apps";
        CanResize = false;
        ShowInTaskbar = false;
        WindowDecorations = WindowDecorations.BorderOnly;
        // Solid graphite, the logo's colour, in light and dark mode alike (as on the Mac).
        RequestedThemeVariant = ThemeVariant.Dark;
        var graphite = new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x1F));
        Background = graphite;

        scroller = new ScrollViewer { Content = sections, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        scroller.SizeChanged += (_, _) => FitColumns();
        search.TextChanged += (_, _) => Filter();
        search.KeyDown += OnSearchKey;

        var body = new Grid { Margin = new Thickness(16, 16, 16, 0), RowDefinitions = new RowDefinitions("Auto,*") };
        body.Children.Add(search);
        Grid.SetRow(scroller, 1);
        Grid.SetRow(status, 1);
        body.Children.Add(scroller);
        body.Children.Add(status);
        Content = new Border { Background = graphite, Child = body };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Deactivated += (_, _) => Close();
        EngineHost.Event += OnEvent;
        Closed += (_, _) => EngineHost.Event -= OnEvent;

        Filter();
        if (!listed) status.Text = "Asking your phone for its apps…";
        EngineHost.Command("listApps"); // fresh each time (apps come and go); the shown list stays meanwhile
    }

    public void ShowCentered()
    {
        Width = 660;
        Height = 520;
        // Centred, a third of the way down the work area (where Start's search sits).
        if (Screens.Primary is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            Position = new PixelPoint(area.X + (area.Width - (int)(660 * scale)) / 2, area.Y + (area.Height - (int)(520 * scale)) / 3);
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        Show();
        Activate();
        search.Focus();
    }

    private void OnEvent(string name, JsonElement e)
    {
        if (name == "apps")
        {
            if (e.TryGetProperty("failed", out _))
            {
                if (!listed) status.Text = "Your phone didn't answer. Try again in a moment.";
                return;
            }
            var fresh = new List<AppEntry>();
            foreach (var app in e.GetProperty("apps").EnumerateArray())
            {
                fresh.Add(new AppEntry(app.GetProperty("id").GetString()!, app.GetProperty("package").GetString(),
                    app.GetProperty("activity").GetString(), app.GetProperty("label").GetString() ?? "",
                    app.TryGetProperty("lastUsed", out var used) ? used.GetInt64() : 0));
            }
            fresh.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.CurrentCultureIgnoreCase));
            Apps.Clear();
            Apps.AddRange(fresh);
            listed = true;
            Log.Info($"launcher: {Apps.Count} apps");
            Filter();
        }
        else if (name == "appIcons")
        {
            foreach (var icon in e.GetProperty("icons").EnumerateObject())
            {
                Icons[icon.Name] = (icon.Value.GetProperty("path").GetString()!, icon.Value.GetProperty("adaptive").GetBoolean());
            }
            Log.Info($"launcher: {Icons.Count} icons");
            // The shown tiles that just got theirs (Fill leaves the others as they are).
            foreach (var app in shown)
            {
                if (tiles.TryGetValue(app.Id, out var border)) Fill(border, app);
            }
        }
    }

    private void Filter()
    {
        var query = (search.Text ?? "").Trim();
        List<Section> list;
        if (query.Length == 0)
        {
            // One row of Recents: the phone screen, then the apps used last. Then every app.
            var phone = new AppEntry("phone", null, null, "Phone screen", long.MaxValue);
            var recents = Apps.Where(a => a.LastUsed > 0).OrderByDescending(a => a.LastUsed).Take(Columns - 1);
            list = [new Section("Recents", recents.Prepend(phone).ToList()), new Section("All apps", [.. Apps])];
        }
        else
        {
            list = [new Section("", Apps.Where(a => a.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(a => !a.Label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)).ToList())];
        }
        // Only when something changed: rebuilding every tile is what made it flicker.
        var key = query + "\n" + string.Join("\n", list.Select(s => s.Title + ":" + string.Join(",", s.Apps.Select(a => a.Id))));
        shown = list.SelectMany(s => s.Apps).ToList();
        if (listed) status.Text = shown.Count == 0 ? $"No app called “{query}”" : "";
        if (key == shownKey) return;
        shownKey = key;

        sections.Children.Clear();
        panels.Clear();
        tiles.Clear();
        foreach (var section in list.Where(s => s.Apps.Count > 0))
        {
            if (section.Title.Length > 0)
            {
                sections.Children.Add(new TextBlock
                {
                    Text = section.Title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = SoftText,
                    Margin = new Thickness(12, 10, 0, 4),
                });
            }
            var panel = new WrapPanel();
            foreach (var app in section.Apps) panel.Children.Add(Tile(app));
            panels.Add(panel);
            sections.Children.Add(panel);
        }
        scroller.Offset = default;
        FitColumns();
    }

    /// Columns that fill the width: no empty strip on the right.
    private void FitColumns()
    {
        var width = scroller.Bounds.Width - sections.Margin.Left - sections.Margin.Right;
        if (width <= 0) return;
        foreach (var panel in panels) panel.ItemWidth = Math.Floor(width / Columns);
    }

    private Button Tile(AppEntry app)
    {
        var border = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true };
        // The same app can be in Recents and in All apps: the first one is updated with its icon,
        // the other is filled when the grid is next built (or now, if the icon's already here).
        tiles.TryAdd(app.Id, border);
        Fill(border, app);
        var tile = new Button
        {
            Padding = new Thickness(4, 8), Margin = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent,
            Content = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    border,
                    new TextBlock
                    {
                        Text = app.Label, FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 2, TextWrapping = TextWrapping.Wrap,
                    },
                },
            },
        };
        tile.Classes.Add("subtle");
        ToolTip.SetTip(tile, app.Label);
        Blocks.Describe(tile, app.Label);
        tile.Click += (_, _) => Launch(app);
        return tile;
    }

    private static void Fill(Border border, AppEntry app)
    {
        if (app.Package == null)
        {
            border.Tag = null;
            border.Background = TileFill;
            border.Child = new FontIcon { Glyph = "", FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }
        else if (Icons.TryGetValue(app.Id, out var icon) && Image(icon.Path) is { } image)
        {
            if (border.Tag as string == icon.Path) return; // already showing it
            border.Tag = icon.Path;
            border.Child = null;
            // Adaptive icons are full-bleed: shown in the tile's rounded shape. Others as drawn.
            border.CornerRadius = new CornerRadius(icon.Adaptive ? 12 : 0);
            border.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        else
        {
            border.Tag = null;
            border.Child = null;
            border.CornerRadius = new CornerRadius(12);
            border.Background = TileFill;
        }
    }

    private static Bitmap? Image(string path)
    {
        if (Images.TryGetValue(path, out var image)) return image;
        try
        {
            using var stream = File.OpenRead(path);
            image = Bitmap.DecodeToWidth(stream, 96);
            Images[path] = image;
            return image;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null; // tried again next time it's shown
        }
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && shown.Count > 0)
        {
            Launch(shown[0]);
            e.Handled = true;
        }
        else if (e.Key == Key.Down && shown.Count > 0)
        {
            (panels.FirstOrDefault()?.Children.FirstOrDefault() as Button)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    private void Launch(AppEntry app)
    {
        Close();
        _ = PhoneWindow.OpenAsync(app.Package, app.Activity, app.Package == null ? null : app.Label);
    }
}
