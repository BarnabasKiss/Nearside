using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// The phone's current notifications as cards, newest first (the panel's Notifications tab and
/// the phone window's list): click one to open it on the phone, use its buttons, reply, "Open on
/// PC", or × to dismiss it (on the phone too). Built in code; redrawn only when the list changes.
internal sealed class NotificationList
{
    public Grid Root { get; } = new();
    /// Opened on the PC (the phone window opens it in itself).
    public Action<PhoneNote>? OpenHere { get; set; }

    private readonly StackPanel cards = new() { Spacing = 8, Margin = new Thickness(12, 4, 12, 12) };
    private readonly ScrollViewer scroller;
    private readonly StackPanel empty = new() { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(32, 0, 32, 0) };
    private readonly TextBlock emptyTitle = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock emptyText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button turnOn = new() { Content = "Turn on", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    /// Cards drawn at most, newest first; the rest are counted below them. A phone can have a
    /// hundred or more (#4), and each card is a dozen elements to lay out.
    private const int MaxCards = 50;
    private string shownSignature = "";
    /// The card whose reply box is open (its key, which button), kept across redraws.
    private (string Key, int Index)? replying;

    public NotificationList()
    {
        scroller = new ScrollViewer { Content = cards, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        emptyText.Foreground = Blocks.Secondary;
        empty.Children.Add(new FontIcon { Glyph = "", FontSize = 26, Foreground = Blocks.Secondary, Height = 30, Margin = new Thickness(0, 0, 0, 4) });
        empty.Children.Add(emptyTitle);
        empty.Children.Add(emptyText);
        empty.Children.Add(turnOn);
        turnOn.Click += (_, _) => EngineHost.Command("set", new { key = "mirrorNotifications", value = true });
        Root.Children.Add(scroller);
        Root.Children.Add(empty);
    }

    public void Render(Snapshot s)
    {
        var phone = s.PhoneName.Length > 0 ? s.PhoneName : "your phone";
        var list = s.Notifications;
        var off = !s.Settings.MirrorNotifications;
        empty.IsVisible = off || list.Count == 0;
        scroller.IsVisible = !empty.IsVisible;
        turnOn.IsVisible = off;
        emptyTitle.Text = off ? "Phone notifications are off" : "No notifications";
        emptyText.Text = off ? "Turn them on to see your phone's notifications here." : $"New ones from {phone} show here.";
        // Redrawn when the list changes (and each minute, for the ages), not on every snapshot.
        var shown = list.Take(MaxCards).ToList();
        var signature = string.Join("\n", shown.Select(n => $"{n.Key}|{n.Title}|{n.Text}|{n.Actions.Count}")) + $"|{list.Count}|{DateTime.Now:HHmm}|{replying}";
        if (signature == shownSignature) return;
        shownSignature = signature;
        if (replying is { } r && !shown.Any(n => n.Key == r.Key)) replying = null;
        cards.Children.Clear();
        foreach (var note in shown) cards.Children.Add(Card(note));
        if (list.Count > shown.Count)
        {
            cards.Children.Add(new TextBlock
            {
                Text = $"{list.Count - shown.Count} older notifications are on {phone}.", FontSize = 12, Foreground = Blocks.Secondary,
                TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0),
            });
        }
    }

    private Control Card(PhoneNote note)
    {
        var card = new Border
        {
            Padding = new Thickness(12, 10, 8, 10), CornerRadius = new CornerRadius(8),
            Background = Blocks.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Blocks.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
        };
        var body = new StackPanel { Spacing = 3 };

        // App icon, name and age, then × at the right.
        var top = new Grid { ColumnSpacing = 6, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        if (Notifications.IconFile(note.Package) is { } icon)
        {
            try
            {
                top.Children.Add(new Image { Source = new Bitmap(icon), Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
            }
            catch (Exception)
            {
                // a damaged icon file: the card goes without it
            }
        }
        var meta = new TextBlock { Text = $"{note.App}, {Age(note.When)}", FontSize = 11.5, Foreground = Blocks.Secondary, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(meta, 1);
        top.Children.Add(meta);
        var dismiss = new Button { Content = new FontIcon { Glyph = "", FontSize = 10 }, Padding = new Thickness(6) };
        dismiss.Classes.Add("subtle");
        ToolTip.SetTip(dismiss, "Dismiss");
        Avalonia.Automation.AutomationProperties.SetName(dismiss, $"Dismiss {note.App} notification");
        dismiss.Click += (_, _) => EngineHost.Command("phoneNotifDismiss", new { key = note.Key });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (note.Package.Length > 0)
        {
            var mute = new MenuItem { Header = $"Mute notifications from {note.App}", Icon = new FontIcon { Glyph = "", FontSize = 14 } };
            mute.Click += (_, _) => EngineHost.Command("setAppMuted", new { package = note.Package, muted = true });
            var flyout = new MenuFlyout();
            flyout.Items.Add(mute);
            var more = new Button { Content = new FontIcon { Glyph = "", FontSize = 11 }, Padding = new Thickness(6), Flyout = flyout };
            more.Classes.Add("subtle");
            ToolTip.SetTip(more, "More");
            Avalonia.Automation.AutomationProperties.SetName(more, $"More for {note.App} notification");
            buttons.Children.Add(more);
        }
        buttons.Children.Add(dismiss);
        Grid.SetColumn(buttons, 2);
        top.Children.Add(buttons);
        body.Children.Add(top);

        // Title and text: click to open it, on this PC or on the phone (Settings).
        var words = new StackPanel { Spacing = 2, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 4, 0), Cursor = new Cursor(StandardCursorType.Hand) };
        if (note.Title.Length > 0) words.Children.Add(new TextBlock { Text = note.Title, FontSize = 13, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        if (note.Text.Length > 0) words.Children.Add(new TextBlock { Text = note.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxLines = 4, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Tapped += (_, _) =>
        {
            var clickHere = AppSettings.ClickOpensHere && note.Package.Length > 0;
            if (clickHere && OpenHere != null) OpenHere(note);
            else EngineHost.Command("phoneNotifOpen", new { key = note.Key, here = clickHere });
        };
        body.Children.Add(words);

        // Its buttons, a reply box when one takes text, and "Open on PC".
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
        for (var i = 0; i < note.Actions.Count && i < 3; i++)
        {
            var index = i;
            var action = note.Actions[i];
            var button = new Button { Content = action.Title, FontSize = 12, Padding = new Thickness(10, 4, 10, 5) };
            button.Click += (_, _) =>
            {
                if (action.Reply)
                {
                    replying = (note.Key, index);
                    shownSignature = ""; // redraw with the box
                    Render(EngineHost.Current);
                }
                else
                {
                    EngineHost.Command("notifAction", new { key = note.Key, i = index });
                }
            };
            actions.Children.Add(button);
        }
        if (note.Package.Length > 0 && AppSettings.PhoneAppsAvailable)
        {
            var here = new Button { Content = "Open on PC", FontSize = 12, Padding = new Thickness(10, 4, 10, 5) };
            here.Click += (_, _) =>
            {
                if (OpenHere != null) OpenHere(note);
                else EngineHost.Command("phoneNotifOpen", new { key = note.Key, here = true });
            };
            actions.Children.Add(here);
        }
        if (replying is { } r && r.Key == note.Key && r.Index < note.Actions.Count)
        {
            body.Children.Add(ReplyBox(note, r.Index));
        }
        else if (actions.Children.Count > 0)
        {
            body.Children.Add(new ScrollViewer
            {
                Content = actions, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }
        card.Child = body;
        Avalonia.Automation.AutomationProperties.SetName(card, $"{note.App}: {note.Title}. {note.Text}");
        return card;
    }

    private Control ReplyBox(PhoneNote note, int index)
    {
        var grid = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 6, 0, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var box = new TextBox { PlaceholderText = note.Actions[index].Title };
        var send = new Button { Content = new FontIcon { Glyph = "", FontSize = 13 } };
        send.Classes.Add("accent");
        ToolTip.SetTip(send, "Send");
        void Send()
        {
            if ((box.Text ?? "").Trim().Length == 0) return;
            EngineHost.Command("notifAction", new { key = note.Key, i = index, text = box.Text });
            replying = null;
            shownSignature = "";
            Render(EngineHost.Current);
        }
        send.Click += (_, _) => Send();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Send(); e.Handled = true; }
            else if (e.Key == Key.Escape) { replying = null; shownSignature = ""; Render(EngineHost.Current); e.Handled = true; }
        };
        box.Loaded += (_, _) => box.Focus();
        grid.Children.Add(box);
        Grid.SetColumn(send, 1);
        grid.Children.Add(send);
        return grid;
    }

    /// "now", "5m", "3h", else the day ("21 Nov").
    private static string Age(DateTimeOffset when)
    {
        var seconds = (DateTimeOffset.Now - when).TotalSeconds;
        if (seconds < 60) return "now";
        if (seconds < 3600) return $"{(int)(seconds / 60)}m";
        if (seconds < 24 * 3600) return $"{(int)(seconds / 3600)}h";
        return when.LocalDateTime.ToString("d MMM");
    }
}
