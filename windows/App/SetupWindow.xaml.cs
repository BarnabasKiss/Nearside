using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Nearside.Engine;
using QRCoder;

namespace Nearside;

/// First-run setup: what Nearside does, preparing the phone, pairing (a QR code, or a code typed
/// in), the main choices, and where to find things afterwards.
public sealed partial class SetupWindow : Window
{
    private enum Page { Welcome, Path, Phone, Pair, SimplePair, Choices, Done }

    private Page page = Page.Welcome;
    private bool useCode;
    private string? shownQr;
    /// The simple setup (no Wireless debugging) was chosen.
    private bool simple;
    private string? shownSimpleQr;
    private Border? fullOption, simpleOption;

    public SetupWindow()
    {
        InitializeComponent();
        Title = "Set up Nearside";
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.ico"));
        SystemBackdrop = new MicaBackdrop();
        LogoImage.Source = new BitmapImage(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }

        Blocks.Fill(Features,
            Blocks.Feature("\uE8C8", "Shared clipboard", "Copy on one device, paste on the other. With a searchable history."),
            Blocks.Feature("\uEA8F", "Phone notifications", "See, reply to and dismiss them on your PC."),
            Blocks.Feature("\uE8AB", "Files both ways", "Drop files on the Nearside panel, or use Send to computer from Android's share sheet."),
            Blocks.Feature("\uE8BD", "Text messages", "Read and send SMS from a Messages window."));
        PhoneSteps.Children.Add(Blocks.Instruction(1, "On your phone, open **Settings, About phone** and tap **Build number** 7 times. This turns on Developer options. (Skip this if you already have them.)"));
        PhoneSteps.Children.Add(Blocks.Instruction(2, "Open **Settings, System, Developer options** and turn on **Wireless debugging**."));
        PhoneSteps.Children.Add(Blocks.Instruction(3, "When asked, **allow** Wireless debugging on this Wi-Fi network."));
        Blocks.Fill(DonePage,
            Blocks.Feature("\uE8EA", "Click the Nearside icon in the taskbar's corner",
                "for your clipboard history, file transfers and settings. If it's hidden, drag it out of the overflow (^) to keep it in sight."),
            Blocks.Feature("\uE898", "Drop files on the panel", "to send them to your phone."),
            Blocks.Feature("\uE72D", "On your phone, use Share, Send to computer", "to put photos and files in this PC's Downloads."));

        BuildPathPage();
        SimpleSteps.Children.Add(Blocks.Instruction(1, "Open your phone's **Camera** and point it at this code. Tap the link that appears."));
        SimpleSteps.Children.Add(Blocks.Instruction(2, "If you don't have the Nearside app yet, the page has it: download and install it, then come back to the page. If Android blocks the install, the page says what to do."));
        SimpleSteps.Children.Add(Blocks.Instruction(3, "Tap **Open Nearside**, then **Pair**."));
        SimpleSteps.Children.Add(new TextBlock { Text = "Keep your phone on the same Wi-Fi as this PC.", FontSize = 12, Foreground = Blocks.Secondary });

        MirrorChoice.Toggled += on => EngineHost.Command("set", new { key = "mirrorNotifications", value = on });
        TextsChoice.Toggled += on => EngineHost.Command("set", new { key = "textMessages", value = on });
        LoginChoice.Toggled += on => Startup.IsOn = on;
        ToastChoice.Toggled += on => EngineHost.Command("setClipboardToastHidden", new { hidden = on });
        ToastChoice.UnlockRequested += () =>
        {
            // On to the Wireless debugging steps; the phone stays paired.
            EngineHost.Command("useWirelessDebugging");
            ShowFrom("phone");
        };

        AppWindow.Closing += (_, _) =>
        {
            EngineHost.Command("qrStop");
            EngineHost.Command("directPairStop");
        };
        EngineHost.Changed += OnChanged;
        Closed += (_, _) => EngineHost.Changed -= OnChanged;
        Show(Page.Welcome);
    }

    public void ShowCentered()
    {
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        var scale = Win32.GetDpiForWindow(hwnd) / 96.0;
        AppWindow.Resize(new Windows.Graphics.SizeInt32((int)(640 * scale), (int)(680 * scale)));
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Move(new Windows.Graphics.PointInt32(area.X + (area.Width - AppWindow.Size.Width) / 2,
                                                         area.Y + (area.Height - AppWindow.Size.Height) / 2));
        Activate();
    }

    /// Opens a page by name (welcome, phone, pair, choices, done): for the demo's screenshots.
    public void ShowPage(string name)
    {
        if (Enum.TryParse<Page>(name, ignoreCase: true, out var p)) Show(p);
    }

    /// Opens at a page when moving between the setups: "phone" (Get more features) or "simplePair".
    public void ShowFrom(string name)
    {
        if (!Enum.TryParse<Page>(name, ignoreCase: true, out var p)) return;
        simple = p == Page.SimplePair;
        Show(p);
    }

    private void OnChanged(Snapshot s)
    {
        // Pairing ends with the phone connecting: move on by itself.
        // (The simple pairing only once this PC uses it: switching from Wireless debugging, it's connected already.)
        if ((page == Page.Pair || page == Page.SimplePair && s.ConnectionMode == "direct") && s.Connected && !s.IsPairing) Show(Page.Choices);
        else Render(s);
    }

    private void Show(Page next)
    {
        if (page == Page.Pair && next != Page.Pair) EngineHost.Command("qrStop");
        if (next == Page.Pair && page != Page.Pair) EngineHost.Command("qrStart"); // listen for a scan only here
        if (page == Page.SimplePair && next != Page.SimplePair) EngineHost.Command("directPairStop");
        if (next == Page.SimplePair && page != Page.SimplePair) EngineHost.Command("directPairStart");
        page = next;
        WelcomePage.Visibility = Visible(page == Page.Welcome);
        PathPage.Visibility = Visible(page == Page.Path);
        SimplePairPage.Visibility = Visible(page == Page.SimplePair);
        PhonePage.Visibility = Visible(page == Page.Phone);
        PairPage.Visibility = Visible(page == Page.Pair);
        ChoicesPage.Visibility = Visible(page == Page.Choices);
        DonePage.Visibility = Visible(page == Page.Done);
        Scroller.ChangeView(null, 0, null, disableAnimation: true);

        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            Page.Welcome => ("Welcome to Nearside", "Your Android phone and this PC, working together. A one-time setup of about two minutes."),
            Page.Path => ("How should Nearside connect?", "Both bring your notifications, texts, calls, contacts, photos and files, and keep everything between your phone and this PC."),
            Page.SimplePair => ("Pair with your phone", "Scan the code with your phone. It stays paired after reboots and Wi-Fi changes."),
            Page.Phone => ("Prepare your phone", "Nearside connects through Android's Wireless debugging, which lives in Developer options."),
            Page.Pair => ("Pair with your phone", "This links your phone and this PC, once. It stays paired after reboots and Wi-Fi changes."),
            Page.Choices => ("Choose what to sync", "You can change all of these later in the panel's settings."),
            _ => ("You're all set", "Nearside lives in the taskbar's corner and works in the background."),
        };
        LogoImage.Visibility = Visible(page == Page.Welcome);
        PageIcon.Visibility = Visible(page != Page.Welcome);
        PageIcon.Glyph = page switch
        {
            Page.Phone => "\uE8EA",
            Page.Pair or Page.SimplePair => "\uED14",
            Page.Path => "\uE8AB",
            Page.Choices => "\uE9E9",
            _ => "\uE73E",
        };
        if (page == Page.Choices) LoginChoice.IsOn = Startup.IsOn;

        Dots.Children.Clear();
        foreach (var p in Pages)
        {
            Dots.Children.Add(new Ellipse
            {
                Width = 7, Height = 7,
                Fill = p == page ? Blocks.Accent : (Brush)Application.Current.Resources["ControlStrongFillColorDisabledBrush"],
            });
        }
        // No going back past a finished pairing.
        BackButton.Visibility = Visible(page is Page.Path or Page.Phone or Page.Pair or Page.SimplePair);
        NextButton.Content = page switch
        {
            Page.Pair or Page.SimplePair => "Waiting for your phone…",
            Page.Done => "Start using Nearside",
            _ => "Continue",
        };
        Render(EngineHost.Current);
    }

    private void Render(Snapshot s)
    {
        NextButton.IsEnabled = page is not (Page.Pair or Page.SimplePair);
        if (page == Page.SimplePair && s.DirectPairLink != null && s.DirectPairLink != shownSimpleQr)
        {
            shownSimpleQr = s.DirectPairLink;
            _ = ShowQrAsync(s.DirectPairLink, SimpleQrImage, () => shownSimpleQr);
        }
        SimpleQrBusy.IsActive = page == Page.SimplePair && s.DirectPairLink == null;
        BackButton.IsEnabled = !s.IsPairing;
        if (page == Page.Choices)
        {
            MirrorChoice.IsOn = s.Settings.MirrorNotifications;
            TextsChoice.IsOn = s.Settings.TextMessages;
            ToastChoice.IsOn = s.ClipboardToastHidden ?? false;
            ToastChoice.CanChange = s.ClipboardToastHidden != null; // known once the phone has said
            ToastChoice.Locked = s.ConnectionMode == "direct"; // the shell's (Wireless debugging)
        }
        if (page != Page.Pair) return;

        PairInstruction.Children.Clear();
        PairInstruction.Children.Add(Blocks.Instruction(1, useCode
            ? "In **Wireless debugging**, tap **Pair device with pairing code** and type what it shows below."
            : "In **Wireless debugging**, tap **Pair device with QR code** and scan this code with the scanner that opens. (The Camera app can't read it.)"));
        QrCard.Visibility = Visible(!useCode);
        CodeForm.Visibility = Visible(useCode);
        SwitchMethod.Content = useCode ? "Scan a QR code instead" : "Use a pairing code";
        SwitchMethod.IsEnabled = !s.IsPairing;

        if (s.QrPayload != null && s.QrPayload != shownQr)
        {
            shownQr = s.QrPayload;
            _ = ShowQrAsync(s.QrPayload, QrImage, () => shownQr);
        }
        QrImage.Opacity = s.IsPairing ? 0.15 : 1;
        QrBusy.IsActive = s.IsPairing;
        QrWaiting.Visibility = Visible(!s.IsPairing);
        QrStatus.Text = s.IsPairing ? "Phone found, setting up…" : "Waiting for your phone to scan…";

        HostPortBox.IsEnabled = CodeBox.IsEnabled = !s.IsPairing;
        PairBusy.IsActive = s.IsPairing;
        PairButtonText.Text = s.IsPairing ? "Setting up…" : "Pair and set up";
        PairButton.IsEnabled = !s.IsPairing && HostPortBox.Text.Contains(':') && CodeBox.Text.Trim().Length >= 6;

        StepsCard.Visibility = Visible(s.SetupSteps.Count > 0);
        StepList.Children.Clear();
        foreach (var step in s.SetupSteps) StepList.Children.Add(StepRow(step));
        // Failed after pairing: the phone already trusts this PC, so no new code is needed.
        if (s.ResumableSetupStep != null)
        {
            var row = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(new TextBlock
            {
                Text = useCode ? "Your phone is paired, so setup can carry on from here."
                    : "Your phone is paired, so setup can carry on from here, or scan the new code to start over.",
                FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            });
            var retry = new Button { Content = "Try again", VerticalAlignment = VerticalAlignment.Center };
            retry.Click += (_, _) => EngineHost.Command("resumeSetup");
            Grid.SetColumn(retry, 1);
            row.Children.Add(retry);
            StepList.Children.Add(row);
        }
    }

    private static UIElement StepRow(SetupStep step)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        UIElement mark = step.Status switch
        {
            "running" => new ProgressRing { IsActive = true, Width = 14, Height = 14 },
            "done" => new FontIcon { Glyph = "\uE930", FontSize = 14, Foreground = new SolidColorBrush(Microsoft.UI.Colors.LimeGreen) },
            "failed" => new FontIcon { Glyph = "\uEA39", FontSize = 14, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed) },
            _ => new FontIcon { Glyph = "\uEA3A", FontSize = 14, Foreground = Blocks.Secondary },
        };
        grid.Children.Add(mark);
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(new TextBlock { Text = step.Title, FontSize = 13, Foreground = step.Status == "pending" ? Blocks.Secondary : (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"], TextWrapping = TextWrapping.Wrap });
        if (step.Status == "failed" && step.Message != null)
        {
            words.Children.Add(new TextBlock { Text = step.Message, FontSize = 12, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), TextWrapping = TextWrapping.Wrap });
        }
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return grid;
    }

    private static async Task ShowQrAsync(string payload, Image target, Func<string?> stillWanted)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        await stream.WriteAsync(png.AsBuffer());
        stream.Seek(0);
        var image = new BitmapImage();
        await image.SetSourceAsync(stream);
        if (payload == stillWanted()) target.Source = image;
    }

    private static Visibility Visible(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    /// The chosen path's pages, in order.
    private Page[] Pages => Enum.GetValues<Page>()
        .Where(p => simple ? p is not (Page.Phone or Page.Pair) : p != Page.SimplePair).ToArray();

    private void OnNext(object sender, RoutedEventArgs e)
    {
        var pages = Pages;
        var i = Array.IndexOf(pages, page);
        if (page == Page.Done || i + 1 >= pages.Length) Close();
        else Show(pages[i + 1]);
    }

    private void OnBack(object sender, RoutedEventArgs e)
    {
        var pages = Pages;
        var i = Array.IndexOf(pages, page);
        if (i > 0) Show(pages[i - 1]);
    }

    /// Two choices, one above the other, as on the Mac: the recommended setup (Wireless debugging,
    /// every feature) as the prominent card, and one without developer options. Both list only what
    /// differs (what both have is in the page's subtitle): ticked in the first, left out in the second.
    private void BuildPathPage()
    {
        var extras = EngineHost.Current.SetupFeatures.Where(f => !f.Simple).Select(f => f.Name).ToList();
        fullOption = PathOption("Recommended setup",
            "With Wireless debugging, a developer option on your phone. Every feature, in a few more steps.", false, extras);
        simpleOption = PathOption("Without developer options",
            "Without Wireless debugging. The Nearside app on its own, paired with a code, without these:", true, extras);
        PathPage.Children.Add(fullOption);
        PathPage.Children.Add(simpleOption);
        PathPage.Children.Add(new TextBlock
        {
            Text = "Wireless debugging only accepts computers you pair, and everything stays encrypted on your Wi-Fi. You can switch later in Settings.",
            FontSize = 12, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap,
        });
        MarkPath();
    }

    private Border PathOption(string title, string subtitle, bool isSimple, List<string> features)
    {
        var recommended = !isSimple;
        var words = new StackPanel { Spacing = 3 };
        words.Children.Add(new TextBlock { Text = title, FontSize = recommended ? 18 : 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        words.Children.Add(new TextBlock { Text = subtitle, FontSize = 13, Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap });
        var radio = new FontIcon { Glyph = "\uECCA", FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, recommended ? 4 : 2, 0, 0) };
        var heading = new Grid { ColumnSpacing = 10 };
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(words, 1);
        heading.Children.Add(radio);
        heading.Children.Add(words);
        // Two columns, filled row by row.
        var list = new Grid { ColumnSpacing = 16, RowSpacing = 5, Margin = new Thickness(26, 0, 0, 0) };
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < features.Count; i++)
        {
            if (i % 2 == 0) list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = FeatureLine(features[i], included: recommended);
            Grid.SetRow(line, i / 2);
            Grid.SetColumn(line, i % 2);
            list.Children.Add(line);
        }
        var body = new StackPanel { Spacing = 10, Children = { heading, list } };
        var card = new Border
        {
            Padding = new Thickness(recommended ? 16 : 12), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"], Child = body,
        };
        var button = new Button
        {
            Content = card, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{title}. {subtitle}");
        button.Click += (_, _) =>
        {
            simple = isSimple;
            MarkPath();
            Show(page); // the dots follow the chosen path
        };
        return new Border { Child = button, Tag = radio };
    }

    /// A feature in a setup's list: a green check, or a grey minus for one it leaves out.
    private static FrameworkElement FeatureLine(string name, bool included)
    {
        var mark = new Grid { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
        mark.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Fill = included ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x2E, 0xA0, 0x43)) : Blocks.Secondary,
        });
        mark.Children.Add(new FontIcon
        {
            Glyph = included ? "\uE73E" : "\uE738", FontSize = 8, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        var label = new TextBlock
        {
            Text = name, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            Foreground = included ? (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"] : Blocks.Secondary,
        };
        var line = new Grid { ColumnSpacing = 7 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(label, 1);
        line.Children.Add(mark);
        line.Children.Add(label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(line, included ? name : $"{name}, not included");
        return line;
    }

    private void MarkPath()
    {
        foreach (var (option, isSimple) in new[] { (fullOption, false), (simpleOption, true) })
        {
            if (option?.Child is Button { Content: Border card })
            {
                var chosen = isSimple == simple;
                card.BorderBrush = chosen ? Blocks.Accent : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];
                card.BorderThickness = new Thickness(chosen ? 2 : 1);
                if (option.Tag is FontIcon radio)
                {
                    radio.Glyph = chosen ? "\uECCB" : "\uECCA"; // filled radio, or empty
                    radio.Foreground = chosen ? Blocks.Accent : Blocks.Secondary;
                }
            }
        }
    }

    private void OnSwitchMethod(object sender, RoutedEventArgs e)
    {
        useCode = !useCode;
        Render(EngineHost.Current);
    }

    private void OnCodeChanged(object sender, TextChangedEventArgs e) => Render(EngineHost.Current);

    private void OnPair(object sender, RoutedEventArgs e) =>
        EngineHost.Command("pair", new { hostPort = HostPortBox.Text.Trim(), code = CodeBox.Text.Trim() });
}
