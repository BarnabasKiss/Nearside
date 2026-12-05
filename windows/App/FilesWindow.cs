using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nearside.Engine;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace Nearside;

/// The phone's Download and Documents folders. Read from the phone while the window is open; a
/// file is pulled only when it's opened, saved or dragged out.
public sealed class FilesWindow : Window
{
    private readonly ListView list = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly SelectorBar roots = new();
    private readonly Button up = new() { Content = new FontIcon { Glyph = "", FontSize = 13 } };
    private readonly TextBlock where = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressRing busy = new() { IsActive = true, Width = 16, Height = 16 };
    private readonly TextBlock sending = new() { FontSize = 12, Foreground = Blocks.Secondary, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing spinner = new() { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel notice = new() { Spacing = 6, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock noticeTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock noticeDetail = new() { FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    /// Shown when a file that may not drag out is dragged: why, and where to allow it.
    private readonly InfoBar dragNote = new()
    {
        Severity = InfoBarSeverity.Informational, IsClosable = true, Margin = new Thickness(12, 0, 12, 8),
        Title = "This kind of file doesn't drag out",
        Message = "A dragged copy loses Windows' protections for downloaded files, so it could be unsafe. Save it with right-click instead, or allow it in Settings.",
    };
    /// Opens Settings (the app's window).
    public event Action? SettingsRequested;
    private List<PhoneFile> shown = [];
    private string folder = "";
    private bool updatingRoots;
    /// Files being pulled for a drag, by their path on the phone.
    private readonly Dictionary<string, TaskCompletionSource<string?>> dragFetches = [];

    public FilesWindow()
    {
        Title = "Files";
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.ico"));
        SystemBackdrop = new MicaBackdrop();

        roots.Items.Add(new SelectorBarItem { Text = "Download", Tag = "/sdcard/Download" });
        roots.Items.Add(new SelectorBarItem { Text = "Documents", Tag = "/sdcard/Documents" });
        roots.SelectionChanged += (_, _) =>
        {
            if (updatingRoots || roots.SelectedItem?.Tag is not string path) return;
            EngineHost.Command("filesGo", new { path });
        };
        up.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        ToolTipService.SetToolTip(up, "Back to the folder above");
        up.Click += (_, _) => EngineHost.Command("filesUp");
        var refresh = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 }, Style = (Style)Application.Current.Resources["SubtleButtonStyle"] };
        ToolTipService.SetToolTip(refresh, "Read the folder again");
        refresh.Click += (_, _) => EngineHost.Command("filesRefresh");
        var bar = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 8, 12, 8) };
        foreach (var width in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        }
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { busy, sending } };
        UIElement[] parts = [roots, up, where, status, refresh];
        for (var i = 0; i < parts.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)parts[i], i);
            bar.Children.Add(parts[i]);
        }

        list.CanDragItems = true;
        list.DragItemsStarting += OnDragItemsStarting;
        list.DoubleTapped += (_, _) => { if (list.SelectedIndex >= 0 && list.SelectedIndex < shown.Count) Open(shown[list.SelectedIndex]); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter || list.SelectedIndex < 0 || list.SelectedIndex >= shown.Count) return;
            Open(shown[list.SelectedIndex]);
            e.Handled = true;
        };
        notice.Children.Add(noticeTitle);
        notice.Children.Add(noticeDetail);
        var hint = new TextBlock
        {
            Text = "Double-click to open, or drag files out. Drop files here to copy them to your phone.", FontSize = 12, Foreground = Blocks.Secondary,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 8),
        };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(bar);
        var openSettings = new Button { Content = "Open Settings" };
        openSettings.Click += (_, _) =>
        {
            dragNote.IsOpen = false;
            SettingsRequested?.Invoke();
        };
        dragNote.ActionButton = openSettings;
        Grid.SetRow(dragNote, 1);
        root.Children.Add(dragNote);
        foreach (var part in new FrameworkElement[] { list, spinner, notice })
        {
            Grid.SetRow(part, 2);
            root.Children.Add(part);
        }
        Grid.SetRow(hint, 3);
        root.Children.Add(hint);
        // Set up before the content is the window's, as in the windows that take drops.
        // Files from this PC dropped here go into the folder shown (not a phone file dragged back).
        // The window's background needs a fill to be a target at all. The list handles drags over
        // it for itself (it can reorder) and marks them handled, so ours runs for handled ones too.
        root.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var target in new UIElement[] { root, list })
        {
            target.AllowDrop = true;
            target.AddHandler(UIElement.DragOverEvent, new DragEventHandler(OnDragOver), true);
            target.AddHandler(UIElement.DropEvent, new DragEventHandler(OnDrop), true);
        }
        foreach (var (target, label) in new (UIElement, string)[] { (root, "window"), (list, "list") })
        {
            target.AddHandler(UIElement.DragEnterEvent, new DragEventHandler((_, e) => Log.Info(
                $"files: a drag came over the {label} (files: {e.DataView.Contains(StandardDataFormats.StorageItems)}, ours: {PhotoTiles.IsOurs(e.DataView)}, " +
                $"connected: {EngineHost.Current.Connected}, folder: {folder.Length > 0}, handled: {e.Handled}, accepted: {e.AcceptedOperation})")), true);
        }
        Content = root;

        EngineHost.Event += OnEvent;
        Closed += (_, _) =>
        {
            EngineHost.Changed -= Render;
            EngineHost.Event -= OnEvent;
            EngineHost.Command("filesOpen", new { open = false });
        };
        EngineHost.Changed += Render;
        EngineHost.Command("filesOpen", new { open = true });
        Render(EngineHost.Current);
    }

    public void ShowCentered()
    {
        var scale = Win32.GetDpiForWindow(Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id)) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(760 * scale), (int)(560 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2,
                                                       area.Y + (area.Height - AppWindow.Size.Height) / 2));
        Activate();
    }

    private void Render(Snapshot s)
    {
        var files = s.Connected ? s.Files : null;
        var entries = files?.Entries ?? [];
        string? title = null, detail = null;
        if (!s.Connected) (title, detail) = ("Your phone isn't connected", "Its files show here once it's back.");
        else if (files?.Failed == true) (title, detail) = ("This folder couldn't be read", "It may have been moved or deleted on the phone.");
        else if (files is { Loading: false } && entries.Count == 0) (title, detail) = ("Nothing here", "Files you download on your phone show here.");
        noticeTitle.Text = title ?? "";
        noticeDetail.Text = detail ?? "";
        notice.Visibility = title != null ? Visibility.Visible : Visibility.Collapsed;
        spinner.Visibility = title == null && entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var sendingCount = s.Transfers.Count(t => t.ToPhone && t.Status == "inProgress");
        sending.Text = sendingCount switch { 0 => "", 1 => "Sending 1 file", _ => $"Sending {sendingCount} files" };
        busy.Visibility = sendingCount > 0 || files?.Loading == true && entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (files == null) return;

        var trail = files.Trail;
        where.Text = string.Join(" / ", trail.Skip(1).Select(t => t.Name));
        up.IsEnabled = trail.Count > 1;
        updatingRoots = true;
        roots.SelectedItem = roots.Items.FirstOrDefault(i => (string)i.Tag == trail.FirstOrDefault()?.Path);
        updatingRoots = false;
        if (entries.SequenceEqual(shown) && files.Folder == folder) return;
        var newFolder = files.Folder != folder;
        folder = files.Folder;
        shown = entries;
        list.Items.Clear();
        foreach (var file in entries) list.Items.Add(Row(file));
        if (newFolder && list.Items.Count > 0) list.ScrollIntoView(list.Items[0]);
    }

    private static string Glyph(PhoneFile file)
    {
        if (file.Folder) return "";
        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".heic" or ".heif" or ".webp" or ".gif" or ".avif" or ".bmp" or ".tif" or ".tiff" => "",
            ".mp3" or ".m4a" or ".aac" or ".wav" or ".flac" or ".ogg" or ".opus" => "",
            ".mp4" or ".m4v" or ".mov" or ".mkv" or ".webm" => "",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "",
            _ => "",
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1000 => $"{bytes} bytes",
        < 1000 * 1000 => $"{bytes / 1000.0:0} KB",
        < 1000L * 1000 * 1000 => $"{bytes / 1e6:0.#} MB",
        _ => $"{bytes / 1e9:0.##} GB",
    };

    private UIElement Row(PhoneFile file)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 6, 0, 6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
        var name = new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var date = new TextBlock { Text = file.When.LocalDateTime.ToString("g"), Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var size = new TextBlock { Text = file.Folder ? "" : Size(file.Size), Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        UIElement[] cells = [new FontIcon { Glyph = Glyph(file), FontSize = 16 }, name, date, size];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn((FrameworkElement)cells[i], i);
            grid.Children.Add(cells[i]);
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, file.Name);
        grid.Tag = file;

        var open = new MenuFlyoutItem { Text = file.Folder || file.Opens ? "Open" : "Show in folder", Icon = new FontIcon { Glyph = "" } };
        open.Click += (_, _) => Open(file);
        var menu = new MenuFlyout { Items = { open } };
        if (!file.Folder)
        {
            var desktop = new MenuFlyoutItem { Text = "Save to Desktop", Icon = new FontIcon { Glyph = "" } };
            desktop.Click += (_, _) => EngineHost.Command("fileFetch", new { path = file.Path, @for = "desktop" });
            var save = new MenuFlyoutItem { Text = "Save to Downloads", Icon = new FontIcon { Glyph = "" } };
            save.Click += (_, _) => EngineHost.Command("fileFetch", new { path = file.Path, @for = "save" });
            menu.Items.Add(desktop);
            menu.Items.Add(save);
        }
        grid.ContextFlyout = menu;
        return grid;
    }

    private void Open(PhoneFile file)
    {
        if (file.Folder) EngineHost.Command("filesGo", new { path = file.Path });
        else EngineHost.Command("fileFetch", new { path = file.Path, @for = "open" });
    }

    /// Dragged out, the file is handed over at once as a streamed file that's pulled when it's
    /// dropped (Windows shows the copy's progress). A copy made that way has no Mark of the Web,
    /// so by default only kinds with no active content drag out: pictures, sound, video, plain
    /// text. Settings can add documents (whose Protected View relies on that mark), or every file.
    /// Saving from the menu keeps the mark either way.
    private static readonly HashSet<string> SafeDrags = [
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".gif", ".avif", ".bmp", ".tif", ".tiff",
        ".mp3", ".m4a", ".aac", ".wav", ".flac", ".ogg", ".opus", ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".txt", ".md",
    ];

    private static readonly HashSet<string> DocumentDrags = [
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".rtf", ".csv", ".epub",
    ];

    private static bool CanDrag(PhoneFile file)
    {
        var type = Path.GetExtension(file.Name).ToLowerInvariant();
        return AppSettings.FileDrags switch
        {
            "all" => true,
            "documents" => SafeDrags.Contains(type) || DocumentDrags.Contains(type),
            _ => SafeDrags.Contains(type),
        };
    }

    /// The list's own drag (a drag handler on each row took the click, so rows didn't select).
    /// The streamed file is made when the drop asks for it, which can be on any thread.
    private void OnDragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not FrameworkElement { Tag: PhoneFile file } || file.Folder || !CanDrag(file))
        {
            e.Cancel = true;
            if (e.Items.FirstOrDefault() is FrameworkElement { Tag: PhoneFile { Folder: false } }) dragNote.IsOpen = true;
            return;
        }
        PhotoTiles.MarkOurs(e.Data);
        e.Data.RequestedOperation = DataPackageOperation.Copy;
        var queue = DispatcherQueue;
        e.Data.SetDataProvider(StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                request.SetData(new List<IStorageItem> { await PhotoTiles.StreamedFile(file.Name, () => FetchForDrag(file.Path), queue) });
            }
            catch (Exception error)
            {
                Log.Info($"file drag: {error.GetType().Name} {error.Message}");
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private Task<string?> FetchForDrag(string remote)
    {
        if (dragFetches.TryGetValue(remote, out var running) && (!running.Task.IsCompleted || running.Task.Result is { } done && File.Exists(done)))
        {
            return running.Task;
        }
        var fetch = new TaskCompletionSource<string?>();
        dragFetches[remote] = fetch;
        EngineHost.Command("fileFetch", new { path = remote, @for = "drag" });
        return fetch.Task;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!loggedOver)
        {
            loggedOver = true;
            Log.Info($"files: drag over the {(sender == list ? "list" : "window")}: handled {e.Handled}, accepted {e.AcceptedOperation}");
        }
        if (PhotoTiles.IsOurs(e.DataView) || !e.DataView.Contains(StandardDataFormats.StorageItems) || !EngineHost.Current.Connected || folder.Length == 0) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = $"Copy to {EngineHost.Current.Files?.Trail.LastOrDefault()?.Name ?? "your phone"}";
    }

    private bool loggedOver;

    /// The drop last taken: the list and the window both see each drop (it rises from one to
    /// the other), and it's sent once.
    private DataPackageView? taken;

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(e.DataView, taken)) return;
        taken = e.DataView;
        if (PhotoTiles.IsOurs(e.DataView) || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var target = folder;
        var deferral = e.GetDeferral();
        IReadOnlyList<IStorageItem> items;
        try { items = await e.DataView.GetStorageItemsAsync(); } finally { deferral.Complete(); }
        var paths = items.OfType<StorageFile>().Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        if (paths.Count > 0) EngineHost.Command("sendFiles", new { paths, to = target });
        Log.Info($"files: {paths.Count} dropped to send");
    }

    private void OnEvent(string name, System.Text.Json.JsonElement e)
    {
        if (name != "fileFetched") return;
        var remote = e.GetProperty("remote").GetString() ?? "";
        string? fetched = e.TryGetProperty("path", out var given) && given.GetString() is { } file && File.Exists(file) ? file : null;
        var purpose = e.GetProperty("for").GetString();
        if (purpose == "drag")
        {
            if (dragFetches.TryGetValue(remote, out var waiting)) waiting.TrySetResult(fetched);
            return;
        }
        if (fetched != null) PhotoTiles.Deliver(fetched, purpose, e.GetProperty("opens").GetBoolean());
    }
}
