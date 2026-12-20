using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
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
    private readonly ItemsRepeater repeater = new() { Layout = new StackLayout { Spacing = Gap } };
    private readonly ScrollViewer scroller = new() { Padding = new Thickness(Gutter, 0, Gutter, 12) };
    private readonly ProgressRing spinner = new() { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing moreSpinner = new() { IsActive = true, Width = 18, Height = 18, Margin = new Thickness(0, 8, 0, 8), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel notice = new() { Spacing = 6, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock noticeTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock noticeDetail = new() { FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    /// Thumbnails decoded lately, the oldest dropped past a few screens' worth.
    private readonly Dictionary<long, BitmapImage> thumbnails = [];
    private readonly Queue<long> decoded = new();
    /// The pictures of the tiles on screen now, to fill in as their thumbnails arrive.
    private readonly Dictionary<long, Border> shown = [];
    private int columns = 1;
    private int thumbs = -1;
    private LibraryView? library;

    public PhotosWindow()
    {
        Title = "Photos";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.ico"));
        SystemBackdrop = new MicaBackdrop();

        repeater.ItemsSource = rows;
        repeater.ItemTemplate = new RowFactory(this);
        scroller.Content = new StackPanel { Children = { repeater, moreSpinner } };
        scroller.ViewChanged += (_, _) => MaybeLoadMore();
        // A page added rows (or didn't fill the window): measured by now, so the end is where it looks.
        repeater.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(MaybeLoadMore);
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
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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
        var scale = Win32.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(820 * scale), (int)(640 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2,
                                                       area.Y + (area.Height - AppWindow.Size.Height) / 2));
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
        notice.Visibility = title != null ? Visibility.Visible : Visibility.Collapsed;
        spinner.Visibility = title == null && photos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        moreSpinner.Visibility = photos.Count > 0 && view?.Loading == true ? Visibility.Visible : Visibility.Collapsed;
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
        if (scroller.VerticalOffset + scroller.ViewportHeight * 2 < scroller.ExtentHeight) return;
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

    private unsafe BitmapImage? Thumbnail(long id)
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
        var image = new BitmapImage { DecodePixelHeight = (int)(Side * 2) };
        _ = PanelWindow.SetSourceAsync(image, jpeg);
        thumbnails[id] = image;
        decoded.Enqueue(id);
        while (decoded.Count > 600) thumbnails.Remove(decoded.Dequeue());
        return image;
    }

    private static ImageBrush Brush(BitmapImage image) => new() { ImageSource = image, Stretch = Stretch.UniformToFill };

    /// A heading, or a row of tiles; the row's own panel is reused as rows scroll in and out.
    private UIElement Fill(StackPanel element, Row row)
    {
        foreach (var gone in element.Children.OfType<ContentControl>()) if (gone.Tag is long id) shown.Remove(id);
        element.Children.Clear();
        if (row.Heading != null)
        {
            element.Children.Add(new TextBlock { Text = row.Heading, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
            return element;
        }
        foreach (var photo in row.Photos)
        {
            var picture = new Border
            {
                Width = Side, Height = Side, CornerRadius = new CornerRadius(6),
                Background = Thumbnail(photo.Id) is { } image ? Brush(image) : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            };
            var tile = PhotoTiles.Tile(photo, picture, () => thumbnails.GetValueOrDefault(photo.Id));
            tile.Tag = photo.Id;
            shown[photo.Id] = picture;
            element.Children.Add(tile);
        }
        return element;
    }

    private void Recycled(StackPanel element)
    {
        foreach (var tile in element.Children.OfType<ContentControl>()) if (tile.Tag is long id) shown.Remove(id);
        element.Children.Clear();
    }

    /// Makes the repeater's rows. A recycled row stays the repeater's child, so it's kept and
    /// filled again rather than a new one made each time.
    private sealed partial class RowFactory(PhotosWindow owner) : IElementFactory
    {
        private readonly Stack<StackPanel> spare = new();

        public UIElement GetElement(ElementFactoryGetArgs args) =>
            owner.Fill(spare.Count > 0 ? spare.Pop() : new StackPanel { Orientation = Orientation.Horizontal, Spacing = Gap }, (Row)args.Data);

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is not StackPanel element) return;
            owner.Recycled(element);
            spare.Push(element);
        }
    }
}
