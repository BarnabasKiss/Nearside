using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Nearside.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Nearside;

/// What a phone photo's tile does, in the panel's strip and the Photos window: click opens it
/// here, a drag gets the full file (pulled from the phone), the menu saves it.
internal static class PhotoTiles
{
    private static readonly HashSet<string> ImageTypes = [".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".heif", ".bmp", ".avif", ".tif", ".tiff"];

    /// Photos being pulled for a drag (or pulled: the file stays in the cache until Nearside quits).
    private static readonly Dictionary<long, TaskCompletionSource<string?>> dragFetches = [];

    /// A phone photo is being dragged (so it isn't taken for a file to send back).
    public static bool Dragging { get; set; }

    /// A photo is about to open or show in Explorer (the panel gets out of its way).
    public static event Action? Opening;

    /// A tile for `photo` around `picture` (its thumbnail, sized by the caller).
    public static ContentControl Tile(PhonePhoto photo, Border picture, Func<BitmapImage?> thumbnail)
    {
        // Not a Button: a button keeps the pointer, so it can't be dragged out.
        var tile = new ContentControl
        {
            Width = picture.Width, Height = picture.Height, Content = picture, IsTabStop = true, UseSystemFocusVisuals = true, CanDrag = true,
            CornerRadius = picture.CornerRadius,
        };
        // Hover dims the picture slightly. Resting on a photo starts pulling it, so a drag that
        // follows has the file in time (Explorer gives up on a drop whose file takes more than a moment).
        tile.PointerEntered += (_, _) => { picture.Opacity = 0.85; _ = FetchForDrag(photo.Id); };
        tile.PointerExited += (_, _) => picture.Opacity = 1;
        var description = $"{(photo.IsScreenshot ? "Screenshot" : "Photo")}, {DateTimeOffset.FromUnixTimeMilliseconds(photo.Date).LocalDateTime:g}";
        ToolTipService.SetToolTip(tile, description);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tile, description);
        void Open() => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "open" });
        tile.Tapped += (_, _) => { if (!Dragging) Open(); };
        tile.KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space)) return;
            Open();
            e.Handled = true;
        };
        // The file is pulled from the moment the mouse goes down (a click opens it anyway).
        tile.PointerPressed += (_, _) => _ = FetchForDrag(photo.Id);
        tile.PointerReleased += (_, e) => tile.ReleasePointerCapture(e.Pointer);
        tile.DropCompleted += (_, e) => { Dragging = false; Log.Info($"photo drag: dropped ({e.DropResult})"); };
        tile.DragStarting += (_, e) =>
        {
            Dragging = true;
            Log.Info("photo drag: started");
            if (thumbnail() is { } image) e.DragUI.SetContentFromBitmapImage(image);
            e.Data.RequestedOperation = DataPackageOperation.Copy;
            e.AllowedOperations = DataPackageOperation.Copy;
            // The file is promised, not waited for: the drag starts at once, and wherever it's
            // dropped asks for the file then (the pull, begun on mouse-down, is usually done).
            e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
            {
                var deferral = request.GetDeferral();
                try
                {
                    if (await FetchForDrag(photo.Id) is { } path)
                    {
                        request.SetData(new List<IStorageItem> { await StorageFile.GetFileFromPathAsync(path) });
                        Log.Info("photo drag: file handed over");
                    }
                    else
                    {
                        Log.Info("photo drag: the photo couldn't be pulled");
                    }
                }
                catch (Exception error)
                {
                    Log.Info($"photo drag: {error.GetType().Name}");
                }
                finally
                {
                    deferral.Complete();
                }
            });
        };
        var desktop = new MenuFlyoutItem { Text = "Save to Desktop", Icon = new FontIcon { Glyph = "" } };
        desktop.Click += (_, _) => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "desktop" });
        var save = new MenuFlyoutItem { Text = "Save to Downloads", Icon = new FontIcon { Glyph = "" } };
        save.Click += (_, _) => EngineHost.Command("photoFetch", new { id = photo.Id, @for = "save" });
        var open = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "" } };
        open.Click += (_, _) => Open();
        tile.ContextFlyout = new MenuFlyout { Items = { open, desktop, save } };
        return tile;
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
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        if (purpose is "save" or "desktop")
        {
            var folder = purpose == "desktop" ? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            var target = Path.Combine(folder, Path.GetFileName(path));
            for (var n = 2; File.Exists(target); n++)
            {
                target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)} ({n}){Path.GetExtension(path)}");
            }
            File.Copy(path, target); // with its Mark of the Web
            if (purpose == "save") Process.Start(explorer, $"/select,\"{target}\""); // the desktop shows it already
        }
        else if (opens)
        {
            // Only what's known to be safe opens directly (the name comes from the phone): anything else is shown in its folder.
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        else
        {
            Process.Start(explorer, $"/select,\"{path}\"");
        }
    }
}
