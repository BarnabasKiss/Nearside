using System.Text.Json;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// The phone's apps, to open one in a window on this PC: type to find one, Enter opens the first.
/// Recents (the whole phone screen first, then the apps used last) above all apps, as on the Mac.
/// Closes when it loses focus, as Start does.
public sealed class LauncherWindow : Window
{
    public sealed record AppEntry(string Id, string? Package, string? Activity, string Label, long LastUsed);

    /// A section of the grid: its heading (none for search results) and apps. Observable, so a
    /// fresh list from the phone changes only the tiles that differ instead of redrawing them all.
    private sealed class Section(string title) : System.Collections.ObjectModel.ObservableCollection<AppEntry>
    {
        public string Title { get; } = title;
        /// What the heading shows: the grid puts the section itself in it.
        public override string ToString() => Title;

        /// Makes it hold `wanted`, in order, with the fewest moves, inserts and removals.
        public void Sync(IReadOnlyList<AppEntry> wanted)
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                var app = wanted[i];
                if (i < Count && this[i].Id == app.Id)
                {
                    // The same app: replaced only if what its tile shows changed (not its last use).
                    if (this[i].Label != app.Label || this[i].Package != app.Package) this[i] = app;
                    continue;
                }
                var at = -1;
                for (var j = i + 1; j < Count; j++) if (this[j].Id == app.Id) { at = j; break; }
                if (at >= 0) Move(at, i); else Insert(i, app);
            }
            while (Count > wanted.Count) RemoveAt(Count - 1);
        }
    }

    private const int Columns = 6;
    private static readonly List<AppEntry> Apps = [];
    private static readonly Dictionary<string, (string Path, bool Adaptive)> Icons = [];
    /// Each icon decoded once for the run: refilled tiles reuse it instead of reading the file
    /// again (many fresh loads at once left tiles blank).
    private static readonly Dictionary<string, BitmapImage> Images = [];
    private static bool listed;

    private readonly TextBox search = new() { PlaceholderText = "Search your phone's apps", FontSize = 15 };
    private readonly GridView grid = new() { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = true, Padding = new Thickness(8, 4, 8, 12) };
    private readonly TextBlock status = new() { HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 14, Foreground = SoftText };
    /// Only the very first time (nothing kept from before): a spinner over the message, centred.
    private readonly ProgressRing loading = new() { IsActive = true, Width = 28, Height = 28 };
    private readonly StackPanel statusPanel = new() { Spacing = 14, MaxWidth = 360, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 40) };
    /// Secondary text on the graphite background (the app's light-theme brushes would be dark here).
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush SoftText = new(Windows.UI.Color.FromArgb(0xFF, 0x9E, 0x9E, 0xA6));
    private List<AppEntry> shown = [];
    /// The sections shown: Recents and All apps, or search results. Built again only when that
    /// changes (typing a search, or clearing it); otherwise kept in step tile by tile.
    private System.Collections.ObjectModel.ObservableCollection<Section>? sections;
    private bool searching;

    public LauncherWindow()
    {
        Title = "Nearside apps";
        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        grid.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            """
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <StackPanel Padding="4,8" Spacing="6">
                    <Border Width="48" Height="48" CornerRadius="12" HorizontalAlignment="Center" />
                    <TextBlock FontSize="12" TextAlignment="Center" TextTrimming="CharacterEllipsis" MaxLines="2" TextWrapping="Wrap" />
                </StackPanel>
            </DataTemplate>
            """);
        grid.GroupStyle.Add(new GroupStyle { HidesIfEmpty = true });
        // Small headings, with the line under them that separates the sections; none for results.
        grid.ChoosingGroupHeaderContainer += (_, e) =>
        {
            e.GroupHeaderContainer ??= new GridViewHeaderItem
            {
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = SoftText,
                MinHeight = 0, Padding = new Thickness(12, 10, 0, 4),
            };
            e.GroupHeaderContainer.Visibility = (e.Group as Section)?.Title.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        grid.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue) return;
            Fill((StackPanel)e.ItemContainer.ContentTemplateRoot, (AppEntry)e.Item);
            e.Handled = true;
        };
        // Columns that fill the width: no empty strip on the right.
        grid.SizeChanged += (_, _) => FitColumns();
        grid.Loaded += (_, _) => FitColumns();
        grid.ItemClick += (_, e) => Launch((AppEntry)e.ClickedItem);
        search.TextChanged += (_, _) => Filter();
        search.KeyDown += OnSearchKey;

        // Solid graphite, the logo's colour, in light and dark mode alike (as on the Mac).
        var root = new Grid
        {
            Padding = new Thickness(16, 16, 16, 0), RequestedTheme = ElementTheme.Dark,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1F)),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(search);
        Grid.SetRow(grid, 1);
        statusPanel.Children.Add(loading);
        statusPanel.Children.Add(status);
        Grid.SetRow(statusPanel, 1);
        root.Children.Add(grid);
        root.Children.Add(statusPanel);
        root.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape) Close();
        };
        Content = root;
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) Close();
        };
        EngineHost.Event += OnEvent;
        Closed += (_, _) => EngineHost.Event -= OnEvent;

        Filter();
        if (!listed) ShowStatus($"Getting the apps on your {EngineHost.Current.PhoneName}…", spinning: true);
        EngineHost.Command("listApps"); // fresh each time (apps come and go); the shown list stays meanwhile
    }

    public void ShowCentered()
    {
        var scale = Win32.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(660 * scale), (int)(520 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2,
                                                         area.Y + (area.Height - AppWindow.Size.Height) / 3));
        Activate();
        Win32.SetForegroundWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id));
        search.Focus(FocusState.Programmatic);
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
            foreach (var item in grid.ItemsPanelRoot?.Children.OfType<GridViewItem>() ?? [])
            {
                if (item.Content is AppEntry entry && item.ContentTemplateRoot is StackPanel panel) Fill(panel, entry);
            }
        }
    }

    private void Filter()
    {
        var query = search.Text.Trim();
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
            sections = searching ? [new Section("")] : [new Section("Recents"), new Section("All apps")];
            for (var i = 0; i < sections.Count; i++) sections[i].Sync(wanted[i]);
            grid.ItemsSource = new Microsoft.UI.Xaml.Data.CollectionViewSource { IsSourceGrouped = true, Source = sections }.View;
            DispatcherQueue.TryEnqueue(FitColumns);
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
        loading.Visibility = spinning ? Visibility.Visible : Visibility.Collapsed;
        statusPanel.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FitColumns()
    {
        if (grid.ItemsPanelRoot is not ItemsWrapGrid panel) return;
        var width = grid.ActualWidth - grid.Padding.Left - grid.Padding.Right;
        if (width > 0) panel.ItemWidth = Math.Floor(width / Columns);
    }

    private static void Fill(StackPanel panel, AppEntry app)
    {
        var border = (Border)panel.Children[0];
        ((TextBlock)panel.Children[1]).Text = app.Label;
        ToolTipService.SetToolTip(panel, app.Label);
        if (app.Package == null)
        {
            border.Tag = null;
            border.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
            border.Child = new FontIcon { Glyph = "", FontSize = 22 };
        }
        else if (Icons.TryGetValue(app.Id, out var icon))
        {
            if (border.Tag as string == icon.Path) return; // already showing it
            border.Tag = icon.Path;
            border.Child = null; // the letter it showed meanwhile
            // Adaptive icons are full-bleed: shown in the tile's rounded shape. Others as drawn.
            border.CornerRadius = new CornerRadius(icon.Adaptive ? 12 : 0);
            border.Background = new ImageBrush { ImageSource = Image(icon.Path), Stretch = Stretch.UniformToFill };
        }
        else
        {
            // Its first letter until the icon comes, not an empty square.
            border.Tag = null;
            border.CornerRadius = new CornerRadius(12);
            border.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
            border.Child = new TextBlock
            {
                Text = app.Label.Length > 0 ? app.Label[..1].ToUpperInvariant() : "?", FontSize = 20,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = SoftText,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        }
    }

    private static BitmapImage Image(string path)
    {
        if (Images.TryGetValue(path, out var image)) return image;
        image = new BitmapImage { DecodePixelWidth = 96, DecodePixelType = DecodePixelType.Physical };
        image.ImageFailed += (_, _) => Images.Remove(path); // tried again next time it's shown
        image.UriSource = new Uri(path);
        Images[path] = image;
        return image;
    }

    private void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && shown.Count > 0)
        {
            Launch(shown[0]);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Down && shown.Count > 0)
        {
            grid.Focus(FocusState.Keyboard);
            e.Handled = true;
        }
    }

    private void Launch(AppEntry app)
    {
        Close();
        _ = PhoneWindow.OpenAsync(app.Package, app.Activity, app.Package == null ? null : app.Label);
    }
}
