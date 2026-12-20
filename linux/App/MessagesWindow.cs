using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nearside.Engine;

namespace Nearside;

/// Text messages (SMS, and MMS pictures and groups to read): conversations on the left, the selected one on the right. Nothing is kept
/// on this PC: it's all fetched from the phone while the window is open.
public sealed class MessagesWindow : Window
{
    // Linux: WinUI's ListView is Avalonia's ListBox.
    private readonly ListBox threads = new() { SelectionMode = SelectionMode.Single, Background = Brushes.Transparent };
    private readonly TextBlock conversationTitle = new() { FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock conversationAddress = new() { FontSize = 12, Foreground = Blocks.Secondary };
    private readonly ScrollViewer scroller = new() { Padding = new Thickness(16, 8, 16, 8) };
    private readonly StackPanel bubbles = new() { Spacing = 2 };
    /// While the selected conversation's messages are on their way (instead of a blank page).
    private readonly ProgressRing conversationLoading = new() { IsActive = true, Width = 28, Height = 28,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly TextBox compose = new() { PlaceholderText = "Text message", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 120 };
    private readonly Button send = new() { Content = new FontIcon { Glyph = "\uE724", FontSize = 14, Width = 16, Height = 16 }, VerticalAlignment = VerticalAlignment.Bottom };
    /// In place of the box for a group: replies to those go from the phone.
    private readonly TextBlock groupNote = new() { Text = "Reply to group conversations on your phone.", FontSize = 12, Foreground = Blocks.Secondary,
        HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(16, 12, 16, 14) };
    private Grid? composer;
    private readonly TextBlock sendError = new() { FontSize = 12, Foreground = new SolidColorBrush(Colors.IndianRed), TextWrapping = TextWrapping.Wrap };
    private readonly Grid conversation = new();
    private readonly StackPanel notice = new() { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 340 };
    private readonly Grid split = new();
    private List<MessageThread> shownThreads = [];
    private List<TextMessage> shownMessages = [];
    private long? selected;
    private bool updatingSelection;
    /// Unsent text per conversation: the box always belongs to the one shown, so a draft can never
    /// go to whoever is selected next.
    private readonly Dictionary<long, string> drafts = [];
    /// The conversation the text in the box was typed for.
    private long? composeThread;

    public MessagesWindow()
    {
        Title = "Messages";
        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        // Linux: no Mica; the theme's base background.
        Background = Blocks.Brush("SolidBackgroundFillColorBaseBrush");

        // Left: the conversations.
        var newMessage = new Button { Content = new FontIcon { Glyph = "\uE70F", FontSize = 14, Width = 16, Height = 16 } };
        newMessage.Classes.Add("subtle");
        Blocks.Describe(newMessage, "New message");
        newMessage.Click += async (_, _) => await NewMessageAsync();
        var listHeader = new Grid { Margin = new Thickness(16, 12, 8, 8) };
        listHeader.Children.Add(new TextBlock { Text = "Messages", FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        newMessage.HorizontalAlignment = HorizontalAlignment.Right;
        listHeader.Children.Add(newMessage);
        threads.SelectionChanged += (_, _) =>
        {
            if (updatingSelection || threads.SelectedIndex < 0 || threads.SelectedIndex >= shownThreads.Count) return;
            EngineHost.Command("messagesSelect", new { thread = shownThreads[threads.SelectedIndex].Id });
        };
        var left = new Border { BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Blocks.Brush("DividerStrokeColorDefaultBrush") };
        var leftGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        leftGrid.Children.Add(listHeader);
        Grid.SetRow(threads, 1);
        leftGrid.Children.Add(threads);
        left.Child = leftGrid;

        // Right: the selected conversation.
        var header = new StackPanel { Margin = new Thickness(16, 12, 16, 8), Children = { conversationTitle, conversationAddress } };
        scroller.Content = bubbles;
        send.Click += (_, _) => Send();
        // Before the box itself: it takes Enter for a new line, so KeyDown never saw it.
        compose.AddHandler(KeyDownEvent, OnComposeKey, RoutingStrategies.Tunnel);
        composer = new Grid { ColumnSpacing = 8, Margin = new Thickness(16, 8, 16, 12), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        composer.Children.Add(compose);
        Grid.SetColumn(send, 1);
        composer.Children.Add(send);
        var bottom = new StackPanel { Children = { sendError, composer, groupNote } };
        sendError.Margin = new Thickness(16, 4, 16, 0);
        conversation.RowDefinitions = new RowDefinitions("Auto,*,Auto");
        conversation.Children.Add(header);
        Grid.SetRow(scroller, 1);
        conversation.Children.Add(scroller);
        Grid.SetRow(conversationLoading, 1);
        conversation.Children.Add(conversationLoading);
        Grid.SetRow(bottom, 2);
        conversation.Children.Add(bottom);

        split.ColumnDefinitions = new ColumnDefinitions("300,*");
        split.Children.Add(left);
        Grid.SetColumn(conversation, 1);
        split.Children.Add(conversation);
        Grid.SetColumn(notice, 1);
        split.Children.Add(notice);
        Content = split;

        Activated += (_, _) => EngineHost.Command("messagesActive", new { active = true });
        Deactivated += (_, _) => EngineHost.Command("messagesActive", new { active = false });
        Closed += (_, _) =>
        {
            EngineHost.Changed -= Render;
            EngineHost.Command("messagesActive", new { active = false });
            EngineHost.Command("messagesOpen", new { open = false });
        };
        EngineHost.Changed += Render;
        EngineHost.Command("messagesOpen", new { open = true }); // fetches the conversations
        Render(EngineHost.Current);
    }

    public void ShowCentered()
    {
        // Linux: Avalonia sizes in device-independent pixels and centres it on the screen itself.
        Width = 900;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }

    private void Render(Snapshot s)
    {
        var view = s.Messages;
        // Why there's nothing to show, if so.
        string? why = null, action = null;
        if (!s.Settings.TextMessages)
        {
            why = "Text messages are off. Turn them on to read and send SMS from this PC.";
            action = "Turn on";
        }
        else if (!s.Connected) why = "Texts appear once the phone is back on the same Wi-Fi.";
        else if (view?.Problem is { } problem) why = problem;
        else if (view is { Loaded: true, Threads.Count: 0 }) why = "No texts yet. Text conversations show up here.";
        else if (view?.Selected == null) why = view?.Loaded == true ? "Texts and picture messages. RCS chats stay in Google Messages (reply to those from their notifications)." : null;
        notice.Children.Clear();
        if (why != null)
        {
            notice.Children.Add(new TextBlock { Text = why, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Blocks.Secondary });
            if (action != null)
            {
                var turnOn = new Button { Content = action, HorizontalAlignment = HorizontalAlignment.Center };
                turnOn.Classes.Add("accent");
                turnOn.Click += (_, _) => EngineHost.Command("set", new { key = "textMessages", value = true });
                notice.Children.Add(turnOn);
            }
        }
        else if (view is { Loaded: false })
        {
            notice.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32 });
        }
        notice.IsVisible = notice.Children.Count > 0;
        conversation.IsVisible = !notice.IsVisible;
        if (view == null) return;

        if (!view.Threads.SequenceEqual(shownThreads))
        {
            shownThreads = view.Threads;
            updatingSelection = true;
            threads.Items.Clear();
            foreach (var t in shownThreads) threads.Items.Add(ThreadRow(t));
            updatingSelection = false;
        }
        var index = shownThreads.FindIndex(t => t.Id == view.Selected);
        if (threads.SelectedIndex != index)
        {
            updatingSelection = true;
            threads.SelectedIndex = index;
            updatingSelection = false;
        }

        var thread = shownThreads.FirstOrDefault(t => t.Id == view.Selected);
        conversationTitle.Text = thread?.Title ?? "";
        conversationAddress.Text = thread is { Group: true } ? $"{thread.People} people" : thread != null && thread.Name != null ? thread.Address : "";
        var group = thread?.Group == true;
        composer!.IsVisible = !group;
        groupNote.IsVisible = group;
        conversationLoading.IsVisible = view.ConversationLoading;
        sendError.Text = view.SendError ?? "";
        sendError.IsVisible = view.SendError != null;
        // Only pictures arrived: fill in their squares; the rest stays as it is (rebuilding every
        // bubble for each arriving picture was what made a picture-heavy conversation slow).
        if (view.Selected == selected && view.Conversation.Count == shownMessages.Count
            && view.Conversation.Zip(shownMessages).All(p => p.First with { Ready = null } == p.Second with { Ready = null }))
        {
            shownMessages = view.Conversation;
            foreach (var m in shownMessages)
            {
                foreach (var part in (m.Ready ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (long.TryParse(part, out var id)) FillPicture(id);
                }
            }
            return;
        }
        if (view.Selected != selected || !view.Conversation.SequenceEqual(shownMessages))
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var atEnd = scroller.Offset.Y >= scroller.Extent.Height - scroller.Viewport.Height - 24 || view.Selected != selected;
            if (view.Selected != selected) SwapDraft(view.Selected);
            selected = view.Selected;
            shownMessages = view.Conversation;
            bubbles.Children.Clear();
            pictureButtons.Clear();
            foreach (var m in shownMessages) Bubble(m, group);
            if (atEnd)
            {
                // Linux: once the new bubbles are laid out (UpdateLayout + ChangeView on WinUI).
                scroller.UpdateLayout();
                scroller.ScrollToEnd();
            }
            if (shownMessages.Count > 0) Log.Info($"messages: {shownMessages.Count} drawn in {started.ElapsedMilliseconds} ms");
        }
    }

    private void SwapDraft(long? next)
    {
        if (composeThread is { } previous)
        {
            if (string.IsNullOrEmpty(compose.Text)) drafts.Remove(previous);
            else drafts[previous] = compose.Text;
        }
        compose.Text = next is { } id && drafts.TryGetValue(id, out var draft) ? draft : "";
        composeThread = next;
    }

    private static Control ThreadRow(MessageThread t)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6), ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(new TextBlock { Text = t.Title, FontWeight = t.Unread > 0 ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
        words.Children.Add(new TextBlock
        {
            Text = (t.Outgoing ? "You: " : "") + t.Snippet.Replace('\n', ' '), FontSize = 12, Foreground = Blocks.Secondary,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 2, TextWrapping = TextWrapping.Wrap,
        });
        grid.Children.Add(words);
        var side = new StackPanel { Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        side.Children.Add(new TextBlock { Text = Short(t.When), FontSize = 11, Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Right });
        if (t.Unread > 0)
        {
            side.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 0, 6, 1), HorizontalAlignment = HorizontalAlignment.Right,
                Background = Blocks.Brush("AccentFillColorDefaultBrush"),
                Child = new TextBlock { Text = t.Unread.ToString(), FontSize = 11, Foreground = Blocks.Brush("TextOnAccentFillColorPrimaryBrush") },
            });
        }
        Grid.SetColumn(side, 1);
        grid.Children.Add(side);
        return grid;
    }

    private void Bubble(TextMessage m, bool group)
    {
        if (m.Header)
        {
            bubbles.Children.Add(new TextBlock
            {
                Text = m.When.LocalDateTime.ToString(m.When.LocalDateTime.Date == DateTime.Today ? "t" : "g"),
                FontSize = 11, Foreground = Blocks.Secondary, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 6),
            });
        }
        // Who's talking, once per run, in a group.
        if (group && !m.Outgoing && m.First && m.Sender is { } sender)
        {
            bubbles.Children.Add(new TextBlock { Text = sender, FontSize = 11, Foreground = Blocks.Secondary, Margin = new Thickness(12, 6, 0, 0) });
        }
        // Rounded, with the corners toward the next/previous bubble of the same run tighter.
        double big = 16, small = 4;
        var corners = m.Outgoing
            ? new CornerRadius(big, m.First ? big : small, m.Last ? big : small, big)
            : new CornerRadius(m.First ? big : small, big, big, m.Last ? big : small);
        var align = m.Outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var ready = (m.Ready ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        foreach (var part in (m.Images ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (long.TryParse(part, out var id)) bubbles.Children.Add(Picture(id, ready.Contains(part), align));
        }
        if (m.Other > 0)
        {
            bubbles.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(big), Padding = new Thickness(12, 7, 12, 8), HorizontalAlignment = align, Margin = new Thickness(0, 2, 0, 0),
                Background = Blocks.Subtle,
                Child = new TextBlock
                {
                    Text = m.Other == 1 ? "An attachment: open it on your phone" : $"{m.Other} attachments: open them on your phone",
                    FontSize = 12, Foreground = Blocks.Secondary,
                },
            });
        }
        if (m.Body.Length == 0 && (m.Images != null || m.Other > 0)) return; // a picture alone: no empty bubble
        var bubble = new Border
        {
            CornerRadius = corners, Padding = new Thickness(12, 7, 12, 8), MaxWidth = 420,
            HorizontalAlignment = m.Outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(0, m.First ? 6 : 0, 0, 0),
            Background = Blocks.Brush(m.Outgoing ? "AccentFillColorDefaultBrush" : "SubtleFillColorSecondaryBrush"),
            // Linux: SelectableTextBlock is WinUI's IsTextSelectionEnabled.
            Child = new SelectableTextBlock
            {
                Text = m.Body, TextWrapping = TextWrapping.Wrap,
                Foreground = Blocks.Brush(m.Outgoing ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"),
            },
            Opacity = m.Pending ? 0.6 : 1,
        };
        ToolTip.SetTip(bubble, m.When.LocalDateTime.ToString("f"));
        bubbles.Children.Add(bubble);
        if (m.Failed || (m.Pending && m.Last))
        {
            bubbles.Children.Add(new TextBlock
            {
                Text = m.Failed ? "Not sent" : "Sending…", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right,
                Foreground = m.Failed ? new SolidColorBrush(Colors.IndianRed) : Blocks.Secondary,
            });
        }
    }

    private readonly Dictionary<long, Bitmap> pictures = [];
    /// The shown pictures' squares, to fill in when their preview arrives.
    private readonly Dictionary<long, Button> pictureButtons = [];

    /// A preview arrived: into its square, if it's still a placeholder.
    private void FillPicture(long part)
    {
        if (!pictureButtons.TryGetValue(part, out var button) || button.Content is Image) return;
        if (LoadPicture(part) is { } picture) button.Content = new Image { Source = picture, Width = 220, Height = 220, Stretch = Stretch.UniformToFill };
    }

    /// The preview's image, read from the engine once.
    private unsafe Bitmap? LoadPicture(long part)
    {
        if (pictures.TryGetValue(part, out var cached)) return cached;
        var p = Native.SmsImage(part, out var length);
        if (p == null) return null;
        byte[] jpeg;
        try { jpeg = new ReadOnlySpan<byte>(p, length).ToArray(); }
        finally { Native.Free(p); }
        // Linux: decoded here, at once (BitmapImage with DecodePixelWidth decodes in the background).
        if (Decode(jpeg, 220) is not { } image) return null;
        pictures[part] = image;
        return image;
    }

    /// A picture in a message: its preview once here (the engine asks the phone for it); click to
    /// save the full picture to Downloads. Always the same square, cropped to fill, placeholder
    /// included: a picture's size isn't known before it arrives, and one that grew moved the list.
    private Control Picture(long part, bool ready, HorizontalAlignment align)
    {
        if (ready) LoadPicture(part);
        var button = new Button
        {
            Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(14), HorizontalAlignment = align,
            Margin = new Thickness(0, 2, 0, 0), Background = Blocks.Subtle, ClipToBounds = true,
            Width = 220, Height = 220,
            Content = pictures.TryGetValue(part, out var picture)
                ? new Image { Source = picture, Width = 220, Height = 220, Stretch = Stretch.UniformToFill }
                : new Grid { Width = 220, Height = 220, Children = { new ProgressRing { IsActive = true, Width = 20, Height = 20 } } },
        };
        pictureButtons[part] = button;
        ToolTip.SetTip(button, "Click to save to Downloads");
        button.Click += (_, _) =>
        {
            EngineHost.Command("messagesSavePicture", new { part });
            ToolTip.SetTip(button, "Sent to your Downloads");
        };
        return button;
    }

    /// A JPEG from the engine, decoded at the width it's shown at (BitmapImage.DecodePixelWidth).
    private static Bitmap? Decode(byte[] jpeg, int width)
    {
        try
        {
            using var stream = new MemoryStream(jpeg);
            return Bitmap.DecodeToWidth(stream, width);
        }
        catch (Exception e)
        {
            Log.Info($"image: couldn't decode ({e.GetType().Name})");
            return null;
        }
    }

    private static string Short(DateTimeOffset when)
    {
        var local = when.LocalDateTime;
        if (local.Date == DateTime.Today) return local.ToString("t");
        if (local.Date > DateTime.Today.AddDays(-7)) return local.ToString("ddd");
        return local.ToString("d");
    }

    private void OnComposeKey(object? sender, KeyEventArgs e)
    {
        // Enter sends; Shift+Enter is a new line.
        if (e.Key != Key.Enter && e.Key != Key.Return) return;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return;
        Send();
        e.Handled = true;
    }

    private void Send()
    {
        var thread = shownThreads.FirstOrDefault(t => t.Id == selected);
        // Only to the conversation the text was typed in.
        if (thread == null || composeThread != thread.Id || string.IsNullOrWhiteSpace(compose.Text)) return;
        EngineHost.Command("messagesSend", new { text = compose.Text, address = thread.Address });
        compose.Text = "";
        drafts.Remove(thread.Id);
    }

    private async Task NewMessageAsync()
    {
        // Linux: WinUI's TextBox.Header is a TextBlock above the box; InputScope has no equivalent.
        var to = new TextBox { PlaceholderText = "Phone number" };
        var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80 };
        var dialog = new ContentDialog
        {
            Owner = this,
            Title = "New message",
            Body = new StackPanel
            {
                Spacing = 10, Width = 340, HorizontalAlignment = HorizontalAlignment.Left,
                Children = { new TextBlock { Text = "To" }, to, new TextBlock { Text = "Message" }, text },
            },
            PrimaryButtonText = "Send",
            CloseButtonText = "Cancel",
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        var address = to.Text?.Trim() ?? "";
        if (address.Length > 0 && (text.Text?.Trim().Length ?? 0) > 0) EngineHost.Command("messagesSend", new { text = text.Text, address });
    }
}
