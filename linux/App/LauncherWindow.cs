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

    /// A section of the grid: its heading (none for search results) and apps. Kept in step with
    /// a fresh list from the phone, so it changes only the tiles that differ instead of redrawing
    /// them all.
    /// Linux: it holds its heading and tiles itself, in a wrap panel (WinUI's grouped GridView draws
    /// an ObservableCollection's items).
    private sealed class Section(string title, Func<AppEntry, Button> tile)
    {
        public string Title { get; } = title;
        public List<AppEntry> Apps { get; } = [];
        public TextBlock? Heading { get; } = title.Length == 0 ? null : new TextBlock
        {
            Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = SoftText,
            Margin = new Thickness(12, 10, 0, 4),
        };
        public WrapPanel Panel { get; } = new();

        /// Makes it hold `wanted`, in order, with the fewest moves, inserts and removals.
        public void Sync(IReadOnlyList<AppEntry> wanted)
        {
            var tiles = Panel.Children;
            for (var i = 0; i < wanted.Count; i++)
            {
                var app = wanted[i];
                if (i < Apps.Count && Apps[i].Id == app.Id)
                {
                    // The same app: replaced only if what its tile shows changed (not its last use).
                    if (Apps[i].Label != app.Label || Apps[i].Package != app.Package) { Apps[i] = app; tiles[i] = tile(app); }
                    continue;
                }
                var at = -1;
                for (var j = i + 1; j < Apps.Count; j++) if (Apps[j].Id == app.Id) { at = j; break; }
                if (at >= 0)
                {
                    var moved = Apps[at];
                    Apps.RemoveAt(at);
                    Apps.Insert(i, moved);
                    tiles.Move(at, i);
                }
                else
                {
                    Apps.Insert(i, app);
                    tiles.Insert(i, tile(app));
                }
            }
            while (Apps.Count > wanted.Count)
            {
                Apps.RemoveAt(Apps.Count - 1);
                tiles.RemoveAt(tiles.Count - 1);
            }
            // Linux: an empty section shows no heading (the grouped GridView shows none for it).
            if (Heading != null) Heading.IsVisible = Apps.Count > 0;
        }
    }

    private const int Columns = 6;
    private static readonly List<AppEntry> Apps = [];
    private static readonly Dictionary<string, (string Path, bool Adaptive)> Icons = [];
    /// Each icon decoded once for the run: refilled tiles reuse it instead of reading the file again.
    private static readonly Dictionary<string, Bitmap> Images = [];
    private static bool listed;

    private readonly TextBox search = new() { PlaceholderText = "Search your phone's apps", FontSize = 15 };
    /// Linux: the grid, a heading and wrap panel per section.
    private readonly StackPanel grid = new() { Margin = new Thickness(8, 4, 8, 12) };
    private readonly ScrollViewer scroller;
    private readonly TextBlock status = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = SoftText };
    /// Only the very first time (nothing kept from before): a spinner over the message, centred.
    private readonly ProgressRing loading = new() { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel statusPanel = new() { Spacing = 14, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 40) };
    /// Secondary text on the graphite background.
    private static readonly IBrush SoftText = new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0xA6));
    private static readonly IBrush TileFill = new SolidColorBrush(Color.FromArgb(0x15, 0xFF, 0xFF, 0xFF));
    private List<AppEntry> shown = [];
    /// The sections shown: Recents and All apps, or search results. Built again only when that
    /// changes (typing a search, or clearing it); otherwise kept in step tile by tile.
    private List<Section>? sections;
    private bool searching;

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

        scroller = new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        scroller.SizeChanged += (_, _) => FitColumns();
        search.TextChanged += (_, _) => Filter();
        search.KeyDown += OnSearchKey;

        var body = new Grid { Margin = new Thickness(16, 16, 16, 0), RowDefinitions = new RowDefinitions("Auto,*") };
        body.Children.Add(search);
        Grid.SetRow(scroller, 1);
        statusPanel.Children.Add(loading);
        statusPanel.Children.Add(status);
        Grid.SetRow(statusPanel, 1);
        body.Children.Add(scroller);
        body.Children.Add(statusPanel);
        Content = new Border { Background = graphite, Child = body };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Deactivated += (_, _) => Close();
        EngineHost.Event += OnEvent;
        Closed += (_, _) => EngineHost.Event -= OnEvent;

        Filter();
        if (!listed) ShowStatus($"Getting the apps on your {EngineHost.Current.PhoneName}…", spinning: true);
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
                if (!listed) ShowStatus($"Your {EngineHost.Current.PhoneName} didn't answer. Open this again in a moment.", spinning: false);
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
            // Linux: every tile, as an app can be in Recents and in All apps.
            foreach (var section in sections ?? [])
            {
                for (var i = 0; i < section.Apps.Count; i++)
                {
                    if (section.Panel.Children[i] is Button { Tag: Border border }) Fill(border, section.Apps[i]);
                }
            }
        }
    }

    private void Filter()
    {
        var query = (search.Text ?? "").Trim();
        List<IReadOnlyList<AppEntry>> wanted;
        if (query.Length == 0)
        {
            // One row of Recents: the phone screen, then the apps used last. Then every app.
            var phone = new AppEntry("phone", null, null, "Phone screen", long.MaxValue);
            var recents = Apps.Where(a => a.LastUsed > 0).OrderByDescending(a => a.LastUsed).Take(Columns - 1);
            wanted = [recents.Prepend(phone).ToList(), Apps.ToList()];
        }
        else
        {
            wanted = [Apps.Where(a => a.Label.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(a => !a.Label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)).ToList()];
        }
        if (sections == null || searching != query.Length > 0)
        {
            searching = query.Length > 0;
            sections = searching ? [new Section("", Tile)] : [new Section("Recents", Tile), new Section("All apps", Tile)];
            for (var i = 0; i < sections.Count; i++) sections[i].Sync(wanted[i]);
            // Linux: the sections' headings and panels go in the grid (the GridView's ItemsSource).
            grid.Children.Clear();
            foreach (var section in sections)
            {
                if (section.Heading != null) grid.Children.Add(section.Heading);
                grid.Children.Add(section.Panel);
            }
            scroller.Offset = default;
            FitColumns();
        }
        else
        {
            for (var i = 0; i < sections.Count; i++) sections[i].Sync(wanted[i]);
        }
        shown = wanted.SelectMany(s => s).ToList();
        if (listed) ShowStatus(shown.Count == 0 ? $"No app called “{query}”" : "", spinning: false);
    }

    private void ShowStatus(string text, bool spinning)
    {
        status.Text = text;
        loading.IsVisible = spinning;
        loading.IsActive = spinning; // Linux: the stand-in ProgressRing ticks only while active
        statusPanel.IsVisible = text.Length > 0;
    }

    /// Columns that fill the width: no empty strip on the right.
    private void FitColumns()
    {
        var width = scroller.Bounds.Width - grid.Margin.Left - grid.Margin.Right;
        if (width <= 0) return;
        foreach (var section in sections ?? []) section.Panel.ItemWidth = Math.Floor(width / Columns);
    }

    private Button Tile(AppEntry app)
    {
        var border = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true };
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
        tile.Tag = border; // Linux: its icon square, filled in when the icon arrives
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
            border.Child = null; // the letter it showed meanwhile
            // Adaptive icons are full-bleed: shown in the tile's rounded shape. Others as drawn.
            border.CornerRadius = new CornerRadius(icon.Adaptive ? 12 : 0);
            border.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }
        else
        {
            // Its first letter until the icon comes, not an empty square.
            border.Tag = null;
            border.CornerRadius = new CornerRadius(12);
            border.Background = TileFill;
            border.Child = new TextBlock
            {
                Text = app.Label.Length > 0 ? app.Label[..1].ToUpperInvariant() : "?", FontSize = 20,
                FontWeight = FontWeight.SemiBold, Foreground = SoftText,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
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
            (sections?.FirstOrDefault(s => s.Apps.Count > 0)?.Panel.Children.FirstOrDefault() as Button)?.Focus(NavigationMethod.Directional);
            e.Handled = true;
        }
    }

    private void Launch(AppEntry app)
    {
        Close();
        _ = PhoneWindow.OpenAsync(app.Package, app.Activity, app.Package == null ? null : app.Label);
    }
}
