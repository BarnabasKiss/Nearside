using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// What a phone photo's tile does, in the panel's strip and the Photos window: click opens it
/// here, a drag gets the full file (pulled from the phone), the menu saves it.
internal static partial class PhotoTiles
{
    private static readonly HashSet<string> ImageTypes = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".avif", ".tif", ".tiff"];

    /// Photos being pulled for a drag (or pulled: the file stays in the cache until Nearside quits).
    private static readonly Dictionary<long, TaskCompletionSource<string?>> dragFetches = [];

    /// A phone photo is being dragged (so the click that ends it doesn't open it).
    public static bool Dragging { get; set; }

    private const string Mark = "NearsidePhoneFile";

    /// Linux: Windows marks the drag's DataPackage with a property; Avalonia's drag data carries
    /// formats, so the mark is a format of Nearside's own.
    private static readonly DataFormat<string> MarkFormat = DataFormat.CreateStringApplicationFormat(Mark);

    /// Marks a drag of a phone photo or file, so no drop target here takes it as a file to send
    /// back. (A flag cleared when the drag ends stuck on when Windows didn't say it had.)
    public static void MarkOurs(DataTransferItem data) => data.Set(MarkFormat, Mark);

    /// Linux: also while Dragging, in case the mark doesn't make it through the X server (on
    /// Linux the drag's end is always known: DoDragDropAsync returns).
    public static bool IsOurs(IDataTransfer data) => Dragging || data.Contains(MarkFormat);

    /// A photo is about to open or show in Explorer (the panel gets out of its way).
    public static event Action? Opening;

    /// A tile for `photo` around `picture` (its thumbnail, sized by the caller).
    public static ContentControl Tile(PhonePhoto photo, Border picture, Func<Bitmap?> thumbnail)
    {
        // Not a Button: a button keeps the pointer, so it can't be dragged out.
        var tile = new ContentControl
        {
            Width = picture.Width, Height = picture.Height, Content = picture, Focusable = true,
            CornerRadius = picture.CornerRadius, Cursor = new Cursor(StandardCursorType.Hand),
        };
        // Hover dims the picture slightly. Resting on a photo starts pulling it, so a drag that
        // follows has the file in time (Explorer gives up on a drop whose file takes more than a moment).
        tile.PointerEntered += (_, _) => { picture.Opacity = 0.85; _ = FetchForDrag(photo.Id); };
        tile.PointerExited += (_, _) => picture.Opacity = 1;
        var description = $"{(photo.IsScreenshot ? "Screenshot" : "Photo")}, {DateTimeOffset.FromUnixTimeMilliseconds(photo.Date).LocalDateTime:g}";
        Blocks.Describe(tile, description);
        void Open() => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "open" });
        tile.Tapped += (_, _) => { if (!Dragging) Open(); };
        tile.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            Open();
            e.Handled = true;
        };
        // The file is pulled from the moment the mouse goes down (a click opens it anyway).
        tile.PointerPressed += (_, _) => _ = FetchForDrag(photo.Id);
        // Linux: X11's drag shows no picture of what's dragged, so the thumbnail isn't used.
        _ = thumbnail;
        Draggable(tile, () => photo.Name, () => FetchForDrag(photo.Id), log: "photo drag");
        MenuItem Item(string text, string glyph, Action click)
        {
            var item = new MenuItem { Header = text, Icon = new FontIcon { Glyph = glyph, FontSize = 14 } };
            item.Click += (_, _) => click();
            return item;
        }
        var desktop = Item("Save to Desktop", "\uE7F4", () => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "desktop" }));
        var save = Item("Save to Downloads", "\uE896", () => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "save" }));
        var open = Item("Open", "\uE8A7", Open);
        tile.ContextFlyout = new MenuFlyout { Items = { open, desktop, save } };
        return tile;
    }

    /// Linux: Windows hands a drop a streamed file at once, filled while the phone sends it.
    /// Avalonia's drag (XDND, through XWayland) gives the drop target a path it reads right away,
    /// and the engine needs this (UI) thread to pull the file, so a drag can't wait at the drop.
    /// So the drag starts once the file is here (resting on it or pressing it already started
    /// pulling it): moving with the button down waits for it, with a busy cursor, and lets go if
    /// the button comes up first. `allowed` (checked when the drag would start) can refuse it;
    /// `refused` is told so. For any phone file: the panel's photos, the Photos and Files windows.
    public static void Draggable(Control source, Func<string> name, Func<Task<string?>> fetch, string log,
        Func<bool>? allowed = null, Action? refused = null)
    {
        PointerPressedEventArgs? press = null;
        var start = default(Point);
        var down = false;
        source.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(source).Properties.IsLeftButtonPressed) return;
            press = e;
            start = e.GetPosition(source);
            down = true;
        };
        source.PointerReleased += (_, _) =>
        {
            press = null;
            down = false;
        };
        source.PointerMoved += async (_, e) =>
        {
            if (press is not { } pressed || Dragging) return;
            var moved = e.GetPosition(source) - start;
            if (Math.Abs(moved.X) < 6 && Math.Abs(moved.Y) < 6) return;
            press = null;
            if (allowed?.Invoke() == false)
            {
                refused?.Invoke();
                return;
            }
            Dragging = true;
            var cursor = source.Cursor;
            try
            {
                var pulling = fetch();
                if (!pulling.IsCompleted) source.Cursor = new Cursor(StandardCursorType.Wait);
                var path = await pulling;
                source.Cursor = cursor;
                if (path == null)
                {
                    Log.Info($"{log}: the file couldn't be pulled");
                    return;
                }
                if (!down)
                {
                    Log.Info($"{log}: let go before the file was here");
                    return;
                }
                if (TopLevel.GetTopLevel(source)?.StorageProvider is not { } storage
                    || await storage.TryGetFileFromPathAsync(new Uri(Named(path, name()))) is not { } file)
                {
                    Log.Info($"{log}: the file isn't there");
                    return;
                }
                var item = DataTransferItem.CreateFile(file);
                MarkOurs(item);
                var data = new DataTransfer();
                data.Add(item);
                Log.Info($"{log}: started");
                var result = await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy);
                Log.Info($"{log}: dropped ({result})");
            }
            catch (Exception error)
            {
                Log.Info($"{log}: {error.GetType().Name} {error.Message}");
            }
            finally
            {
                source.Cursor = cursor;
                Dragging = false;
                down = false;
            }
        };
    }

    /// The pulled file under `name` as the drop should see it: no invisible format characters (a
    /// right-to-left mark could disguise the extension), no characters a file name can't hold,
    /// and no trailing dots or spaces. Linux: the pulled file as it is when its name is already
    /// that, else a copy beside it (Windows names the streamed file).
    private static string Named(string path, string name)
    {
        var safe = string.Concat(name
            .Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format)
            .Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).TrimEnd('.', ' ');
        if (safe.Length == 0) safe = "file";
        if (safe == Path.GetFileName(path)) return path;
        var folder = Path.Combine(Path.GetDirectoryName(path)!, "drag-" + Path.GetFileName(path));
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(folder, safe);
        if (!File.Exists(copy)) CopyMarked(path, copy);
        return copy;
    }

    private static Task<string?> FetchForDrag(long id)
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

    /// A photo pulled from the phone (marked as downloaded): opened in its app, kept in Downloads
    /// or on the desktop, or handed to a drag.
    public static void Fetched(System.Text.Json.JsonElement e)
    {
        string? fetched = e.TryGetProperty("path", out var given) && given.GetString() is { } file && File.Exists(file) ? file : null;
        if (e.GetProperty("for").GetString() == "drag")
        {
            if (dragFetches.TryGetValue(e.GetProperty("id").GetInt64(), out var waiting)) waiting.TrySetResult(fetched);
            return;
        }
        if (fetched is not { } path) return;
        Opening?.Invoke();
        Deliver(path, e.GetProperty("for").GetString(), ImageTypes.Contains(Path.GetExtension(path).ToLowerInvariant()));
    }

    /// A file pulled from the phone, for what it was asked: copied to Downloads ("save") or the
    /// desktop, else opened in its app when `opens`, or shown in its folder.
    public static void Deliver(string path, string? purpose, bool opens)
    {
        if (purpose is "save" or "desktop")
        {
            var folder = Desktop.Folder(purpose == "desktop" ? "DESKTOP" : "DOWNLOAD");
            Directory.CreateDirectory(folder); // Linux: an XDG folder may not exist yet
            var target = Path.Combine(folder, Path.GetFileName(path));
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
            }
            CopyMarked(path, target); // with its Mark of the Web
            if (purpose == "save") Desktop.Reveal(target); // the desktop shows it already
        }
        else if (opens)
        {
            // Only what's known to be safe opens directly (the name comes from the phone): anything else is shown in its folder.
            Desktop.Open(path);
        }
        else
        {
            Desktop.Reveal(path);
        }
    }

    /// Linux: the Mark of the Web is the `user.xdg.origin.url` attribute the engine's
    /// markDownloaded set, and File.Copy leaves extended attributes behind, so it's copied too.
    private static void CopyMarked(string from, string to)
    {
        File.Copy(from, to);
        try
        {
            var value = new byte[4096];
            var length = GetXattr(from, Origin, value, value.Length);
            if (length > 0) SetXattr(to, Origin, value, length, 0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Info($"copy: the origin wasn't kept ({e.GetType().Name})");
        }
    }

    private const string Origin = "user.xdg.origin.url";

    [LibraryImport("libc", EntryPoint = "getxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetXattr(string path, string name, byte[] value, nint size);

    [LibraryImport("libc", EntryPoint = "setxattr", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetXattr(string path, string name, byte[] value, nint size, int flags);
}
