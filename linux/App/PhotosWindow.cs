using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Nearside.Engine;

namespace Nearside;

/// All of the phone's photos, newest first by month. Nothing is kept on this PC: pages and
/// thumbnails come from the phone as it scrolls, and are dropped when the window closes. Rows are
/// made only while on screen, so only those thumbnails are decoded.
public sealed class PhotosWindow : Window
{
    private const double Side = 112, Gap = 4, Gutter = 16;

    /// A month's heading, or a row of photos.
    private sealed record Row(string Key, string? Heading, PhonePhoto[] Photos);

    private readonly List<PhonePhoto> photos = [];
    private readonly ObservableCollection<Row> rows = [];
    // Linux: WinUI's ItemsRepeater is an ItemsControl on a VirtualizingStackPanel, which also
    // makes rows only while they're on screen. It has no Spacing: each row's bottom margin is the gap.
    private readonly ItemsControl repeater = new()
    {
        ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
    };
    private readonly ScrollViewer scroller = new();
    private readonly ProgressRing spinner = new() { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing moreSpinner = new() { IsActive = true, Width = 18, Height = 18, Margin = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel notice = new() { Spacing = 6, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock noticeTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock noticeDetail = new() { FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    /// Thumbnails decoded lately, the oldest dropped past a few screens' worth.
    private readonly Dictionary<long, Bitmap> thumbnails = [];
    private readonly Queue<long> decoded = new();
    /// The pictures of the tiles on screen now, to fill in as their thumbnails arrive.
    private readonly Dictionary<long, Border> shown = [];
    private int columns = 1;
    private int thumbs = -1;
    private LibraryView? library;

    public PhotosWindow()
    {
        Title = "Photos";
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        // Linux: no Mica; the theme's base background.
        Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush");

        repeater.ItemsSource = rows;
        repeater.ItemTemplate = new FuncDataTemplate<Row>((row, _) => Fill(row));
        // Linux: ScrollViewer has no Padding for its content; the margin is the gutter.
        scroller.Content = new StackPanel { Margin = new Thickness(Gutter, 0, Gutter, 12), Children = { repeater, moreSpinner } };
        scroller.ScrollChanged += (_, _) => MaybeLoadMore();
        // A page added rows (or didn't fill the window): measured by now, so the end is where it looks.
        repeater.SizeChanged += (_, _) => Dispatcher.UIThread.Post(MaybeLoadMore);
        scroller.SizeChanged += (_, e) =>
        {
            var fit = Math.Max(1, (int)((e.NewSize.Width - 2 * Gutter + Gap) / (Side + Gap)));
            if (fit == columns) return;
            columns = fit;
            Layout();
        };
        notice.Children.Add(noticeTitle);
        notice.Children.Add(noticeDetail);
        var hint = new TextBlock
        {
            Text = "Drag photos out, or click one to open it.", FontSize = 12, Foreground = Blocks.Secondary,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 8),
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(scroller);
        root.Children.Add(spinner);
        root.Children.Add(notice);
        Grid.SetRow(hint, 1);
        root.Children.Add(hint);
        Content = root;

        Closed += (_, _) =>
        {
            EngineHost.Changed -= Render;
            EngineHost.Command("libraryOpen", new { open = false });
        };
        EngineHost.Changed += Render;
        EngineHost.Command("libraryOpen", new { open = true });
        Render(EngineHost.Current);
    }

    public void ShowCentered()
    {
        // Linux: Avalonia sizes in device-independent pixels and centres it on the screen itself.
        Width = 820;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }

    private void Render(Snapshot s)
    {
        var view = s.Connected ? s.Library : null;
        if (view == null || view.Count < photos.Count)
        {
            // Not connected, or the list started over (the phone came back): from the top.
            if (photos.Count > 0)
            {
                photos.Clear();
                Layout();
            }
        }
        if (view != null && view.Count > photos.Count)
        {
            photos.AddRange(ReadItems(photos.Count));
            Layout();
        }
        library = view;
        string? title = null, detail = null;
        if (!s.Connected) (title, detail) = ("Your phone isn't connected", "Its photos show here once it's back.");
        else if (view?.Denied == true) (title, detail) = ("Nearside can't see your photos", "Turn on Recent photos in Settings, then open this window again.");
        else if (view is { Count: 0, Loading: false, More: false }) (title, detail) = ("No photos on your phone", "Photos and screenshots you take show here.");
        noticeTitle.Text = title ?? "";
        noticeDetail.Text = detail ?? "";
        notice.IsVisible = title != null;
        spinner.IsVisible = title == null && photos.Count == 0;
        moreSpinner.IsVisible = photos.Count > 0 && view?.Loading == true;
        if (view != null && view.Thumbs != thumbs)
        {
            thumbs = view.Thumbs;
            foreach (var (id, picture) in shown)
            {
                if (picture.Background is not ImageBrush && Thumbnail(id) is { } image) picture.Background = Brush(image);
            }
        }
    }

    private static unsafe List<PhonePhoto> ReadItems(int from)
    {
        var p = Native.LibraryItems(from);
        if (p == null) return [];
        try
        {
            var json = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((nint)p) ?? "[]";
            return JsonSerializer.Deserialize<List<PhonePhoto>>(json, Snapshot.Json) ?? [];
        }
        finally
        {
            Native.Free(p);
        }
    }

    /// Asks for the next page when the end is near (or the photos don't fill the window yet).
    private void MaybeLoadMore()
    {
        if (library is not { Loading: false, More: true, Denied: false }) return;
        if (scroller.Offset.Y + scroller.Viewport.Height * 2 < scroller.Extent.Height) return;
        EngineHost.Command("libraryMore");
    }

    /// The photos as headed rows of `columns`, updated in place so the scroll position stays.
    private void Layout()
    {
        var wanted = new List<Row>();
        var thisYear = DateTime.Now.Year;
        foreach (var month in photos.GroupBy(p => Month(p, thisYear)))
        {
            wanted.Add(new Row("h" + month.Key, month.Key, []));
            foreach (var chunk in month.Chunk(columns)) wanted.Add(new Row(string.Join(",", chunk.Select(p => p.Id)), null, chunk));
        }
        var same = 0;
        while (same < rows.Count && same < wanted.Count && rows[same].Key == wanted[same].Key) same++;
        while (rows.Count > same) rows.RemoveAt(rows.Count - 1);
        foreach (var row in wanted.Skip(same)) rows.Add(row);
    }

    private static string Month(PhonePhoto photo, int thisYear)
    {
        var date = DateTimeOffset.FromUnixTimeMilliseconds(photo.Date).LocalDateTime;
        return date.ToString(date.Year == thisYear ? "MMMM" : "MMMM yyyy");
    }

    private unsafe Bitmap? Thumbnail(long id)
    {
        if (thumbnails.TryGetValue(id, out var cached)) return cached;
        var p = Native.LibraryThumbnail(id, out var length);
        if (p == null) return null;
        byte[] jpeg;
        try
        {
            jpeg = new ReadOnlySpan<byte>(p, length).ToArray();
        }
        finally
        {
            Native.Free(p);
        }
        // Linux: decoded here, at twice the tile's height (BitmapImage.DecodePixelHeight).
        Bitmap image;
        try
        {
            using var stream = new MemoryStream(jpeg);
            image = Bitmap.DecodeToHeight(stream, (int)(Side * 2));
        }
        catch (Exception e)
        {
            Log.Info($"image: couldn't decode ({e.GetType().Name})");
            return null;
        }
        thumbnails[id] = image;
        decoded.Enqueue(id);
        while (decoded.Count > 600) thumbnails.Remove(decoded.Dequeue());
        return image;
    }

    private static ImageBrush Brush(Bitmap image) => new(image) { Stretch = Stretch.UniformToFill };

    /// A heading, or a row of tiles.
    /// Linux: a new panel per row as it comes on screen; it lets go of its tiles when it leaves
    /// (WinUI's RowFactory reuses the panels instead).
    private Control Fill(Row row)
    {
        var element = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gap, Margin = new Thickness(0, 0, 0, Gap) };
        if (row.Heading != null)
        {
            element.Children.Add(new TextBlock { Text = row.Heading, FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
            return element;
        }
        foreach (var photo in row.Photos)
        {
            var picture = new Border
            {
                Width = Side, Height = Side, CornerRadius = new CornerRadius(6), ClipToBounds = true,
                Background = Thumbnail(photo.Id) is { } image ? Brush(image) : Blocks.Subtle,
            };
            var tile = PhotoTiles.Tile(photo, picture, () => thumbnails.GetValueOrDefault(photo.Id));
            tile.Tag = photo.Id;
            shown[photo.Id] = picture;
            element.Children.Add(tile);
        }
        element.AttachedToVisualTree += (_, _) =>
        {
            foreach (var tile in element.Children.OfType<ContentControl>())
            {
                if (tile is { Tag: long id, Content: Border picture }) shown[id] = picture;
            }
        };
        element.DetachedFromVisualTree += (_, _) => Recycled(element);
        return element;
    }

    private void Recycled(StackPanel element)
    {
        foreach (var tile in element.Children.OfType<ContentControl>())
        {
            if (tile is { Tag: long id, Content: Border picture } && shown.GetValueOrDefault(id) == picture) shown.Remove(id);
        }
    }
}
