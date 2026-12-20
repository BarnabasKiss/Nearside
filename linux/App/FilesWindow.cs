using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Nearside.Engine;

namespace Nearside;

/// The phone's Download and Documents folders. Read from the phone while the window is open; a
/// file is pulled only when it's opened, saved or dragged out.
public sealed class FilesWindow : Window
{
    // Linux: WinUI's ListView is Avalonia's ListBox.
    private readonly ListBox list = new() { SelectionMode = SelectionMode.Single, Background = Brushes.Transparent };
    private readonly SelectorBar roots = new();
    private readonly Button up = new() { Content = new FontIcon { Glyph = "\uE72B", FontSize = 13, Width = 14, Height = 14 } };
    private readonly TextBlock where = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressRing busy = new() { IsActive = true, Width = 16, Height = 16 };
    private readonly TextBlock sending = new() { FontSize = 12, Foreground = Blocks.Secondary, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressRing spinner = new() { IsActive = true, Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel notice = new() { Spacing = 6, MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock noticeTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock noticeDetail = new() { FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    /// Shown when a file that may not drag out is dragged: why, and where to allow it.
    /// Linux: there's no Mark of the Web to lose, but the dragged copy has no origin attribute
    /// (user.xdg.origin.url, what Linux keeps for downloads), and opening a dragged-out file
    /// runs it in whatever app claims its type; the same kinds as on Windows drag out.
    private readonly InfoBar dragNote = new()
    {
        Severity = InfoBarSeverity.Informational, IsClosable = true, Margin = new Thickness(12, 0, 12, 8),
        Title = "This kind of file doesn't drag out",
        Message = "A dragged copy loses the mark that it was downloaded, so it could be unsafe. Save it with right-click instead, or allow it in Settings.",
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
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        // Linux: no Mica; the theme's base background.
        Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush");

        roots.Items.Add(new SelectorBarItem { Text = "Download", Tag = "/sdcard/Download" });
        roots.Items.Add(new SelectorBarItem { Text = "Documents", Tag = "/sdcard/Documents" });
        roots.SelectionChanged += (_, _) =>
        {
            if (updatingRoots || (roots.SelectedItem as SelectorBarItem)?.Tag is not string path) return;
            EngineHost.Command("filesGo", new { path });
        };
        up.Classes.Add("subtle");
        Blocks.Describe(up, "Back to the folder above");
        up.Click += (_, _) => EngineHost.Command("filesUp");
        var refresh = new Button { Content = new FontIcon { Glyph = "\uE72C", FontSize = 13, Width = 14, Height = 14 } };
        refresh.Classes.Add("subtle");
        Blocks.Describe(refresh, "Read the folder again");
        refresh.Click += (_, _) => EngineHost.Command("filesRefresh");
        var bar = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 8, 12, 8), ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto") };
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { busy, sending } };
        Control[] parts = [roots, up, where, status, refresh];
        for (var i = 0; i < parts.Length; i++)
        {
            Grid.SetColumn(parts[i], i);
            bar.Children.Add(parts[i]);
        }

        // Linux: rows drag out themselves (Draggable in Row); a press still selects them.
        list.DoubleTapped += (_, _) => { if (list.SelectedIndex >= 0 && list.SelectedIndex < shown.Count) Open(shown[list.SelectedIndex]); };
        list.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Return) || list.SelectedIndex < 0 || list.SelectedIndex >= shown.Count) return;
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
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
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
        foreach (var part in new Control[] { list, spinner, notice })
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
        // Linux: Avalonia's drag events rise from the list to the window, so the window's
        // handlers see both.
        root.Background = Brushes.Transparent;
        DragDrop.SetAllowDrop(root, true);
        root.AddHandler(DragDrop.DragEnterEvent, (_, e) => Log.Info(
            $"files: a drag came over the window (files: {e.DataTransfer.Contains(DataFormat.File)}, ours: {PhotoTiles.IsOurs(e.DataTransfer)}, " +
            $"connected: {EngineHost.Current.Connected}, folder: {folder.Length > 0}, handled: {e.Handled}, accepted: {e.DragEffects})"), handledEventsToo: true);
        root.AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
        root.AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);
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
        // Linux: Avalonia sizes in device-independent pixels and centres it on the screen itself.
        Width = 760;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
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
        notice.IsVisible = title != null;
        spinner.IsVisible = title == null && entries.Count == 0;
        var sendingCount = s.Transfers.Count(t => t.ToPhone && t.Status == "inProgress");
        sending.Text = sendingCount switch { 0 => "", 1 => "Sending 1 file", _ => $"Sending {sendingCount} files" };
        busy.IsVisible = sendingCount > 0 || files?.Loading == true && entries.Count > 0;
        if (files == null) return;

        var trail = files.Trail;
        where.Text = string.Join(" / ", trail.Skip(1).Select(t => t.Name));
        up.IsEnabled = trail.Count > 1;
        updatingRoots = true;
        roots.SelectedItem = roots.Items.OfType<SelectorBarItem>().FirstOrDefault(i => (string?)i.Tag == trail.FirstOrDefault()?.Path);
        updatingRoots = false;
        if (entries.SequenceEqual(shown) && files.Folder == folder) return;
        var newFolder = files.Folder != folder;
        folder = files.Folder;
        shown = entries;
        list.Items.Clear();
        foreach (var file in entries) list.Items.Add(Row(file));
        if (newFolder && list.Items.Count > 0) list.ScrollIntoView(0);
    }

    private static string Glyph(PhoneFile file)
    {
        if (file.Folder) return "\uE8B7";
        return Path.GetExtension(file.Name).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" or ".png" or ".heic" or ".heif" or ".webp" or ".gif" or ".avif" or ".bmp" or ".tif" or ".tiff" => "\uEB9F",
            ".mp3" or ".m4a" or ".aac" or ".wav" or ".flac" or ".ogg" or ".opus" => "\uE8D6",
            ".mp4" or ".m4v" or ".mov" or ".mkv" or ".webm" => "\uE714",
            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" => "\uF012",
            _ => "\uE8A5",
        };
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1000 => $"{bytes} bytes",
        < 1000 * 1000 => $"{bytes / 1000.0:0} KB",
        < 1000L * 1000 * 1000 => $"{bytes / 1e6:0.#} MB",
        _ => $"{bytes / 1e9:0.##} GB",
    };

    private Control Row(PhoneFile file)
    {
        var grid = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 6, 0, 6), Background = Brushes.Transparent, ColumnDefinitions = new ColumnDefinitions("Auto,*,150,80") };
        var name = new TextBlock { Text = file.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var date = new TextBlock { Text = file.When.LocalDateTime.ToString("g"), Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        var size = new TextBlock { Text = file.Folder ? "" : Size(file.Size), Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Control[] cells = [new FontIcon { Glyph = Glyph(file), FontSize = 16, Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center }, name, date, size];
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i);
            grid.Children.Add(cells[i]);
        }
        Avalonia.Automation.AutomationProperties.SetName(grid, file.Name);
        grid.Tag = file;

        MenuItem Item(string text, string glyph, Action click)
        {
            var item = new MenuItem { Header = text, Icon = new FontIcon { Glyph = glyph, FontSize = 14 } };
            item.Click += (_, _) => click();
            return item;
        }
        var menu = new MenuFlyout { Items = { Item(file.Folder || file.Opens ? "Open" : "Show in folder", "\uE8A7", () => Open(file)) } };
        if (!file.Folder)
        {
            menu.Items.Add(Item("Save to Desktop", "\uE7F4", () => EngineHost.Command("fileFetch", new { path = file.Path, @for = "desktop" })));
            menu.Items.Add(Item("Save to Downloads", "\uE896", () => EngineHost.Command("fileFetch", new { path = file.Path, @for = "save" })));
        }
        grid.ContextFlyout = menu;
        // The list's own drag (a drag handler on each row took the click, so rows didn't select).
        // Linux: each row drags itself; the press still reaches the list, so it selects.
        if (!file.Folder)
        {
            PhotoTiles.Draggable(grid, () => file.Name, () => FetchForDrag(file.Path), log: "file drag",
                allowed: () => CanDrag(file), refused: () => dragNote.IsOpen = true);
        }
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
    /// Linux: Linux has no Mark of the Web; "safe" is the same list of kinds, since a dragged
    /// copy ends up wherever it's dropped without the user.xdg.origin.url attribute that the
    /// engine's markDownloaded sets on a saved one (and the file is pulled before the drag starts,
    /// see PhotoTiles.Draggable).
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

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!loggedOver)
        {
            loggedOver = true;
            Log.Info($"files: drag over the {(e.Source is Visual v && list.IsVisualAncestorOf(v) ? "list" : "window")}: handled {e.Handled}, accepted {e.DragEffects}");
        }
        if (PhotoTiles.IsOurs(e.DataTransfer) || !e.DataTransfer.Contains(DataFormat.File) || !EngineHost.Current.Connected || folder.Length == 0)
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }
        e.DragEffects = DragDropEffects.Copy;
        // Linux: Avalonia's drag has no caption ("Copy to {folder}" on Windows).
    }

    private bool loggedOver;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // Linux: one handler on the window sees each drop once (WinUI's list and window both did).
        if (PhotoTiles.IsOurs(e.DataTransfer) || e.DataTransfer.TryGetFiles() is not { } items) return;
        var target = folder;
        var paths = items.OfType<IStorageFile>().Select(f => f.TryGetLocalPath()).OfType<string>().Where(p => p.Length > 0).ToList();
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
