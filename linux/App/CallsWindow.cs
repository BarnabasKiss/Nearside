using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// Calling from this PC: recent calls and contacts from the phone (with their pictures), and a
/// keypad. The phone places the call and its sound comes to this PC, with Wireless debugging only:
/// the simple setup shows the lists, and a note over the keypad on getting calling. Nothing is
/// kept here: the lists are fetched while the window is open (as the Mac's CallsWindow.swift).
public sealed class CallsWindow : Window
{
    private readonly SelectorBar lists = new();
    private readonly TextBox search = new() { PlaceholderText = "Search", Width = 200, IsVisible = false };
    // Linux: WinUI's ListView is Avalonia's ListBox (with no selection kept: SelectionMode None).
    private readonly ListBox rows = new() { SelectionMode = SelectionMode.Single, Background = Brushes.Transparent };
    private readonly StackPanel notice = new() { Spacing = 6, MaxWidth = 320, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox number = new() { PlaceholderText = "Number", FontSize = 22, TextAlignment = TextAlignment.Center, BorderThickness = new Thickness(0),
        Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock match = new() { FontSize = 12, Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Center, Text = " " };
    private readonly Button call = new() { HorizontalAlignment = HorizontalAlignment.Center, Width = 170, Padding = new Thickness(0, 8, 0, 8), HorizontalContentAlignment = HorizontalAlignment.Center };
    /// In place of Call at once on a click, until the phone shows the call: it takes a moment to start.
    private readonly Border placing = new() { CornerRadius = new CornerRadius(6), Width = 210, Padding = new Thickness(10, 8, 10, 8),
        HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
    private readonly TextBlock placingTitle = new() { FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock placingDetail = new() { FontSize = 12, Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock soundNote = new() { FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button getMore = new() { Content = "Get More Features…" };
    /// Over the keypad in the simple setup: calling needs Wireless debugging, and the way to it.
    private readonly Border lockedNote = new() { CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Margin = new Thickness(14, 14, 14, 0),
        VerticalAlignment = VerticalAlignment.Top };
    // Linux: a Panel has no Padding; the margin does it.
    private readonly StackPanel keypad = new() { Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 18, 0) };
    private string shownKey = "";
    private bool connected, canCall;
    /// Avatars waiting for their picture, by photo id; and pictures read already.
    private readonly Dictionary<long, List<Border>> avatars = [];
    private readonly Dictionary<long, Bitmap> photos = [];
    /// Opens setup at a page ("phone": the Wireless debugging steps).
    public event Action<string>? SetupPageRequested;

    public CallsWindow()
    {
        Title = "Calls";
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        // Linux: no Mica; the theme's base background.
        Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush");

        // Left: recent calls or contacts.
        lists.Items.Add(new SelectorBarItem { Text = "Recents", Tag = "recents" });
        lists.Items.Add(new SelectorBarItem { Text = "Contacts", Tag = "contacts" });
        lists.SelectedIndex = 0;
        lists.SelectionChanged += (_, _) =>
        {
            search.IsVisible = Showing == "contacts";
            Render(EngineHost.Current, force: true);
        };
        search.TextChanged += (_, _) => Render(EngineHost.Current, force: true);
        rows.SelectionChanged += (_, _) => rows.SelectedIndex = -1;
        var bar = new Grid { ColumnSpacing = 8, Margin = new Thickness(12, 8, 12, 8), ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        bar.Children.Add(lists);
        search.VerticalAlignment = VerticalAlignment.Center;
        search.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(search, 1);
        bar.Children.Add(search);
        var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        // Linux: a Grid has no border; a Border around it draws the divider.
        var left = new Border { BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Blocks.Brush("DividerStrokeColorDefaultBrush"), Child = leftGrid };
        leftGrid.Children.Add(bar);
        Grid.SetRow(rows, 1);
        leftGrid.Children.Add(rows);
        Grid.SetRow(notice, 1);
        leftGrid.Children.Add(notice);

        // Right: the keypad. Only digits and a leading +: codes with * and # change the phone's
        // settings, so they're never sent from here.
        // Linux: Fluent's TextBox fills itself when hovered or focused; the number stays on the keypad's background.
        foreach (var state in new[] { "TextControlBackgroundPointerOver", "TextControlBackgroundFocused" }) number.Resources[state] = Brushes.Transparent;
        number.TextChanged += (_, _) =>
        {
            var text = number.Text ?? "";
            var kept = new string(text.Where(c => char.IsDigit(c) || " +-()".Contains(c)).Take(24).ToArray());
            if (kept != text) { number.Text = kept; number.CaretIndex = kept.Length; return; }
            UpdateKeypad();
        };
        // Linux: before the box itself, which may take Enter.
        number.AddHandler(KeyDownEvent, (_, e) => { if (e.Key is Avalonia.Input.Key.Enter or Avalonia.Input.Key.Return) { PlaceTyped(); e.Handled = true; } }, RoutingStrategies.Tunnel);
        var keys = new Grid { RowSpacing = 10, ColumnSpacing = 14, HorizontalAlignment = HorizontalAlignment.Center,
            ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto") };
        (string Key, string Letters)[] pad = [("1", ""), ("2", "ABC"), ("3", "DEF"), ("4", "GHI"), ("5", "JKL"), ("6", "MNO"),
            ("7", "PQRS"), ("8", "TUV"), ("9", "WXYZ"), ("+", ""), ("0", ""), ("\u232B", "")];
        for (var i = 0; i < pad.Length; i++)
        {
            var key = Key(pad[i].Key, pad[i].Letters);
            Grid.SetRow(key, i / 3);
            Grid.SetColumn(key, i % 3);
            keys.Children.Add(key);
        }
        call.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { new FontIcon { Glyph = "\uE717", FontSize = 14, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "Call" } },
        };
        call.Classes.Add("accent");
        call.Click += (_, _) => PlaceTyped();
        getMore.Click += (_, _) =>
        {
            EngineHost.Command("useWirelessDebugging");
            SetupPageRequested?.Invoke("phone");
            Close();
        };
        placing.Background = Blocks.Subtle;
        placing.Child = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { new ProgressRing { IsActive = true, Width = 14, Height = 14 }, placingTitle },
                },
                placingDetail,
            },
        };
        foreach (var child in new Control[] { new StackPanel { Spacing = 2, Children = { number, match } }, keys, call, placing, soundNote }) keypad.Children.Add(child);
        lockedNote.Background = Blocks.Brush("CardBackgroundFillColorDefaultBrush");
        lockedNote.BorderBrush = Blocks.Brush("CardStrokeColorDefaultBrush");
        lockedNote.BorderThickness = new Thickness(1);
        getMore.Classes.Add("accent");
        lockedNote.Child = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        new FontIcon { Glyph = "\uE72E", FontSize = 13, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = "Calling needs Wireless debugging", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    },
                },
                new TextBlock
                {
                    Text = "Your contacts and recent calls work without Wireless debugging. Calling from this PC, with the sound here, needs it. Your phone stays paired.",
                    FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap,
                },
                getMore,
            },
        };
        // Linux: App.axaml has no LayerFillColorDefaultBrush; the card fill is the nearest.
        var right = new Grid { Background = Blocks.Brush("CardBackgroundFillColorDefaultBrush"), RowDefinitions = new RowDefinitions("Auto,*") };
        right.Children.Add(lockedNote);
        Grid.SetRow(keypad, 1);
        right.Children.Add(keypad);

        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("*,280") };
        split.Children.Add(left);
        Grid.SetColumn(right, 1);
        split.Children.Add(right);
        Content = split;

        Closed += (_, _) =>
        {
            EngineHost.Changed -= OnChanged;
            EngineHost.Command("phoneBookOpen", new { open = false });
        };
        EngineHost.Changed += OnChanged;
        EngineHost.Command("phoneBookOpen", new { open = true }); // fetches the lists
        Render(EngineHost.Current, force: true);
    }

    public void ShowCentered()
    {
        // Linux: Avalonia sizes in device-independent pixels and centres it on the screen itself.
        Width = 760;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
        if (canCall) number.Focus();
    }

    private string Showing => (lists.SelectedItem as SelectorBarItem)?.Tag as string ?? "recents";

    private void OnChanged(Snapshot s) => Render(s, force: false);

    private void Render(Snapshot s, bool force)
    {
        var view = s.PhoneBook;
        connected = s.Connected;
        canCall = view?.CanCall ?? !s.Locked.Contains("callAudio");
        soundNote.Text = "Calls you place here talk through this PC. Move one to the phone from its card.";
        soundNote.IsVisible = canCall;
        lockedNote.IsVisible = !canCall;
        keypad.Opacity = canCall ? 1 : 0.35;
        keypad.IsHitTestVisible = canCall;
        number.IsEnabled = canCall;
        var calling = s.Calls.Placing;
        placing.IsVisible = calling != null;
        call.IsVisible = calling == null;
        if (calling != null)
        {
            var name = view?.Contacts.FirstOrDefault(c => c.Numbers.Any(n => SameNumber(n.Number, calling)))?.Name;
            placingTitle.Text = $"Calling {name ?? calling}…";
            placingDetail.Text = $"Your {s.PhoneName} is starting the call.";
        }
        UpdateKeypad();

        // Why there's nothing to show, if so.
        string? title = null, why = null;
        var loading = false;
        if (!s.Connected) (title, why) = ($"{s.PhoneName} isn't connected", "Contacts and recent calls appear once the phone is back on the same Wi-Fi.");
        else if (view?.NeedsNewerPhoneApp == true) (title, why) = ("Update Nearside on your phone", $"The Nearside app on your {s.PhoneName} is from before the Calls window.");
        else if (Showing == "recents")
        {
            if (view?.RecentsProblem is { } p) (title, why) = ("Can't load recent calls", p);
            else if (view is not { RecentsLoaded: true }) loading = true;
            else if (view.Recents.Count == 0) (title, why) = ("No recent calls", "Calls on your phone show up here.");
        }
        else
        {
            if (view?.ContactsProblem is { } p) (title, why) = ("Can't load contacts", p);
            else if (view is not { ContactsLoaded: true }) loading = true;
            else if (Found(view).Count == 0)
                (title, why) = (search.Text ?? "").Trim().Length == 0 ? ("No contacts", "Contacts with a phone number show up here.") : ("No matches", "No contact has that name or number.");
        }
        notice.Children.Clear();
        if (title != null)
        {
            notice.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
            notice.Children.Add(new TextBlock { Text = why, FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        }
        else if (loading)
        {
            notice.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center });
        }
        notice.IsVisible = notice.Children.Count > 0;
        rows.IsVisible = !notice.IsVisible;
        if (view == null || !rows.IsVisible) { shownKey = ""; return; }

        // Rebuilt only when the lists, the tab or the search changed: a batch of pictures arriving
        // only fills in their avatars.
        var key = string.Join("\n", Showing, search.Text, canCall, view.Contacts.Count,
            string.Join("|", view.Contacts.Select(c => c.Name + c.Numbers.Count)).GetHashCode(),
            string.Join("|", view.Recents.Select(r => $"{r.Date}{r.Kind}{r.Count}{r.Name}")).GetHashCode());
        if (force || key != shownKey)
        {
            shownKey = key;
            avatars.Clear();
            rows.Items.Clear();
            if (Showing == "recents") foreach (var r in view.Recents) rows.Items.Add(RecentRow(r));
            else foreach (var c in Found(view)) rows.Items.Add(ContactRow(c));
        }
        foreach (var part in view.PhotosReady.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (long.TryParse(part, out var id) && avatars.Remove(id, out var waiting) && LoadPhoto(id) is { } image)
            {
                foreach (var avatar in waiting) avatar.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
            }
        }
    }

    /// A round avatar: the contact's picture once it's here, their initials (or a person) until then.
    private Border Avatar(string title, bool isNumber, long? photo)
    {
        var initials = isNumber ? "" : string.Concat(title.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0])));
        var border = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true,
            Background = Blocks.Subtle,
            Child = initials.Length > 0
                ? new TextBlock { Text = initials, FontSize = 12, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                : new FontIcon { Glyph = "\uE77B", FontSize = 15, Width = 16, Height = 16, Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        if (photo is { } id)
        {
            // Linux: a picture read already goes in at once (WinUI's BitmapImage fills in later anyway).
            if (photos.TryGetValue(id, out var image)) border.Child = new Image { Source = image, Stretch = Stretch.UniformToFill };
            else
            {
                if (!avatars.TryGetValue(id, out var list)) avatars[id] = list = [];
                list.Add(border);
            }
        }
        return border;
    }

    /// A contact's picture, read from the engine once.
    private unsafe Bitmap? LoadPhoto(long id)
    {
        if (photos.TryGetValue(id, out var cached)) return cached;
        var p = Native.ContactPhoto(id, out var length);
        if (p == null) return null;
        byte[] jpeg;
        try { jpeg = new ReadOnlySpan<byte>(p, length).ToArray(); }
        finally { Native.Free(p); }
        // Linux: decoded here, at twice the avatar's size (BitmapImage with DecodePixelWidth).
        try
        {
            using var stream = new MemoryStream(jpeg);
            var image = Bitmap.DecodeToWidth(stream, 68);
            photos[id] = image;
            return image;
        }
        catch (Exception e)
        {
            Log.Info($"image: couldn't decode ({e.GetType().Name})");
            return null;
        }
    }

    /// Contacts whose name or number has the search (the core's PhoneBook.search, here on the PC).
    private List<Contact> Found(PhoneBookView view)
    {
        var query = (search.Text ?? "").Trim();
        if (query.Length == 0) return view.Contacts;
        var digits = new string(query.Where(char.IsDigit).ToArray());
        var numeric = digits.Length >= 2 && digits.Length == query.Count(c => !" +-()".Contains(c));
        return view.Contacts.Where(c => c.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || numeric && c.Numbers.Any(n => new string(n.Number.Where(char.IsDigit).ToArray()).Contains(digits))).ToList();
    }

    private Control RecentRow(RecentCall r)
    {
        var missed = r.Kind is "missed" or "rejected";
        var red = new SolidColorBrush(Colors.IndianRed);
        var kind = r.Kind switch
        {
            "outgoing" => "Outgoing", "incoming" => "Incoming", "missed" => "Missed", "rejected" => "Declined",
            "blocked" => "Blocked", _ => "Voicemail",
        };
        var parts = new List<string> { kind };
        if (r.Name != null && r.Number.Length > 0) parts.Insert(0, r.Number);
        if (r.Count > 1) parts.Add($"{r.Count} calls");
        else if (r.Duration > 0) parts.Add(Duration(r.Duration));
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6), ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Background = Brushes.Transparent };
        grid.Children.Add(Avatar(r.Title, r.Name == null, r.Photo));
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = r.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        if (missed) title.Foreground = red;
        words.Children.Add(title);
        words.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Children =
            {
                new FontIcon
                {
                    Glyph = r.Kind switch { "outgoing" => "\uE72A", "incoming" => "\uE72B", "blocked" => "\uE733", _ => "\uE717" },
                    FontSize = 10, Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center, Foreground = missed ? red : Blocks.Secondary,
                },
                new TextBlock { Text = string.Join(", ", parts), FontSize = 12, Foreground = missed ? red : Blocks.Secondary, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        });
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        var when = new TextBlock { Text = When(r.When), FontSize = 12, Foreground = Blocks.Secondary, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(when, 2);
        grid.Children.Add(when);
        if (canCall && r.Dialable)
        {
            var button = CallButton(true, () => Place(r.Number));
            Grid.SetColumn(button, 3);
            grid.Children.Add(button);
            grid.DoubleTapped += (_, _) => Place(r.Number);
        }
        return grid;
    }

    private Control ContactRow(Contact c)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6), ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Background = Brushes.Transparent };
        grid.Children.Add(Avatar(c.Name, false, c.Photo));
        var words = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        // Without calling, every number: the list is for looking them up.
        // Linux: SelectableTextBlock is WinUI's IsTextSelectionEnabled.
        var numbers = canCall ? new TextBlock() : new SelectableTextBlock();
        numbers.Text = c.Numbers.Count == 1 || !canCall ? string.Join("\n", c.Numbers.Select(Line)) : $"{c.Numbers.Count} numbers";
        numbers.FontSize = 12;
        numbers.Foreground = Blocks.Secondary;
        numbers.TextTrimming = TextTrimming.CharacterEllipsis;
        words.Children.Add(numbers);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        if (!canCall) return grid;
        Button button;
        if (c.Numbers.Count == 1)
        {
            var only = c.Numbers[0].Number;
            button = CallButton(Dialable(only), () => Place(only));
        }
        else
        {
            button = CallButton(true, () => { });
            var menu = new MenuFlyout();
            foreach (var n in c.Numbers)
            {
                var item = new MenuItem { Header = Line(n), IsEnabled = Dialable(n.Number) };
                item.Click += (_, _) => Place(n.Number);
                menu.Items.Add(item);
            }
            button.Flyout = menu;
            Blocks.Describe(button, $"Call {c.Name}");
        }
        Grid.SetColumn(button, 2);
        grid.Children.Add(button);
        var first = c.Numbers.FirstOrDefault(n => Dialable(n.Number));
        if (first != null) grid.DoubleTapped += (_, _) => Place(first.Number);
        return grid;
    }

    private static string Line(ContactNumber n) => n.Label.Length == 0 ? n.Number : $"{n.Label}, {n.Number}";

    private static Button CallButton(bool enabled, Action action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = "\uE717", FontSize = 13, Width = 14, Height = 14 }, Width = 34, Height = 34, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(17), IsEnabled = enabled, VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        Blocks.Describe(button, enabled ? "Call" : "Not a number Nearside can call");
        // Linux: a disabled control shows no tooltip unless asked to.
        ToolTip.SetShowOnDisabled(button, true);
        button.Click += (_, _) => action();
        return button;
    }

    private Button Key(string key, string letters)
    {
        var face = new StackPanel { Spacing = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        if (key == "\u232B") face.Children.Add(new FontIcon { Glyph = "\uE750", FontSize = 18, Width = 18, Height = 18 });
        else
        {
            face.Children.Add(new TextBlock { Text = key, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center });
            face.Children.Add(new TextBlock { Text = letters, FontSize = 9, FontWeight = FontWeight.SemiBold, Foreground = Blocks.Secondary, Height = 12, HorizontalAlignment = HorizontalAlignment.Center });
        }
        var button = new Button { Content = face, Width = 60, Height = 60, CornerRadius = new CornerRadius(30), Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        if (key == "\u232B") button.Classes.Add("subtle");
        AutomationProperties(button, key == "\u232B" ? "Delete" : key);
        button.Click += (_, _) =>
        {
            var text = number.Text ?? "";
            if (key == "\u232B") { if (text.Length > 0) number.Text = text[..^1]; }
            else if (key != "+" || text.Length == 0) number.Text = text + key;
            number.CaretIndex = (number.Text ?? "").Length;
        };
        return button;
    }

    private static void AutomationProperties(Control element, string name) =>
        Avalonia.Automation.AutomationProperties.SetName(element, name);

    private void UpdateKeypad()
    {
        var text = number.Text ?? "";
        call.IsEnabled = canCall && connected && Dialable(text);
        var digits = new string(text.Where(char.IsDigit).ToArray());
        string? name = null;
        if (digits.Length >= 6 && EngineHost.Current.PhoneBook is { } view)
        {
            name = view.Contacts.FirstOrDefault(c => c.Numbers.Any(n => SameNumber(n.Number, text)))?.Name;
        }
        match.Text = name ?? " ";
    }

    private void PlaceTyped()
    {
        var text = number.Text ?? "";
        if (canCall && connected && Dialable(text)) Place(text);
    }

    private static void Place(string n)
    {
        Log.Info("calls: placing a call from the Calls window");
        EngineHost.Command("callPlace", new { number = n });
    }

    /// The core's PhoneCalls.dialable: digits with an optional leading +, 3 to 20 of them.
    private static bool Dialable(string text)
    {
        var kept = new string(text.Trim().Where(c => !" -(). ".Contains(c)).ToArray());
        return kept.Length is >= 3 and <= 20 && kept.Any(char.IsDigit)
            && kept.Select((c, i) => char.IsAsciiDigit(c) || c == '+' && i == 0).All(ok => ok);
    }

    /// The core's MessagesStore.sameNumber: the last 8 digits.
    private static bool SameNumber(string a, string b)
    {
        var da = new string(a.Where(char.IsDigit).ToArray());
        var db = new string(b.Where(char.IsDigit).ToArray());
        return da.Length > 0 && db.Length > 0 ? da[Math.Max(0, da.Length - 8)..] == db[Math.Max(0, db.Length - 8)..] : a == b;
    }

    private static string Duration(int s) => s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min" : $"{s / 3600} h {s % 3600 / 60} min";

    private static string When(DateTimeOffset when)
    {
        var local = when.LocalDateTime;
        if (local.Date == DateTime.Today) return local.ToString("t");
        if (local.Date == DateTime.Today.AddDays(-1)) return "Yesterday";
        if (local > DateTime.Today.AddDays(-6)) return local.ToString("dddd");
        return local.ToString("d");
    }
}
