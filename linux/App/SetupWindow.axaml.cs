using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Nearside.Engine;
using QRCoder;

namespace Nearside;

/// First-run setup: what Nearside does, preparing the phone, pairing (a QR code, or a code typed
/// in), the main choices, and where to find things afterwards.
public sealed partial class SetupWindow : Window
{
    private enum Page { Welcome, Phone, Pair, Choices, Done }

    private Page page = Page.Welcome;
    private bool useCode;
    private string? shownQr;

    public SetupWindow()
    {
        InitializeComponent();
        Title = "Set up Nearside";
        Icon = new WindowIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        LogoImage.Source = new Bitmap(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png"));

        Blocks.Fill(Features,
            Blocks.Feature("", "Shared clipboard", "Copy on one device, paste on the other. With a searchable history."),
            Blocks.Feature("", "Phone notifications", "See, reply to and dismiss them on your PC."),
            Blocks.Feature("", "Files both ways", "Drop files on the Nearside panel, or use Send to computer from Android's share sheet."),
            Blocks.Feature("", "Text messages", "Read and send SMS from a Messages window."));
        PhoneSteps.Children.Add(Blocks.Instruction(1, "On your phone, open **Settings, About phone** and tap **Build number** 7 times. This turns on Developer options. (Skip this if you already have them.)"));
        PhoneSteps.Children.Add(Blocks.Instruction(2, "Open **Settings, System, Developer options** and turn on **Wireless debugging**."));
        PhoneSteps.Children.Add(Blocks.Instruction(3, "When asked, **allow** wireless debugging on this Wi-Fi network."));
        Blocks.Fill(DonePage,
            // Linux: the system tray, where Windows has the taskbar's corner.
            Blocks.Feature("", "Click the Nearside icon in the system tray",
                "for your clipboard history, file transfers and settings. If it's hidden, show it from the tray's overflow to keep it in sight."),
            Blocks.Feature("", "Drop files on the panel", "to send them to your phone."),
            Blocks.Feature("", "On your phone, use Share, Send to computer", "to put photos and files in this PC's Downloads."));

        MirrorChoice.Toggled += on => EngineHost.Command("set", new { key = "mirrorNotifications", value = on });
        TextsChoice.Toggled += on => EngineHost.Command("set", new { key = "textMessages", value = on });
        LoginChoice.Toggled += on => Startup.IsOn = on;
        ToastChoice.Toggled += on => EngineHost.Command("setClipboardToastHidden", new { hidden = on });

        Closing += (_, _) => EngineHost.Command("qrStop");
        EngineHost.Changed += OnChanged;
        Closed += (_, _) => EngineHost.Changed -= OnChanged;
        Show(Page.Welcome);
    }

    public void ShowCentered()
    {
        Width = 620;
        Height = 600;
        if (!IsVisible) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }

    /// Opens a page by name (welcome, phone, pair, choices, done): for the demo's screenshots.
    public void ShowPage(string name)
    {
        if (Enum.TryParse<Page>(name, ignoreCase: true, out var p)) Show(p);
    }

    private void OnChanged(Snapshot s)
    {
        // Pairing ends with the phone connecting: move on by itself.
        if (page == Page.Pair && s.Connected && !s.IsPairing) Show(Page.Choices);
        else Render(s);
    }

    private void Show(Page next)
    {
        if (page == Page.Pair && next != Page.Pair) EngineHost.Command("qrStop");
        if (next == Page.Pair && page != Page.Pair) EngineHost.Command("qrStart"); // listen for a scan only here
        page = next;
        WelcomePage.IsVisible = page == Page.Welcome;
        PhonePage.IsVisible = page == Page.Phone;
        PairPage.IsVisible = page == Page.Pair;
        ChoicesPage.IsVisible = page == Page.Choices;
        DonePage.IsVisible = page == Page.Done;
        Scroller.Offset = default;

        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            Page.Welcome => ("Welcome to Nearside", "Your Android phone and this PC, working together. A one-time setup of about two minutes."),
            Page.Phone => ("Prepare your phone", "Nearside connects through Android's Wireless debugging, which lives in Developer options."),
            Page.Pair => ("Pair with your phone", "This links your phone and this PC, once. It stays paired after reboots and Wi-Fi changes."),
            Page.Choices => ("Choose what to sync", "You can change all of these later in the panel's settings."),
            _ => ("You're all set", "Nearside lives in the system tray and works in the background."),
        };
        LogoImage.IsVisible = page == Page.Welcome;
        PageIcon.IsVisible = page != Page.Welcome;
        PageIcon.Glyph = page switch
        {
            Page.Phone => "",
            Page.Pair => "",
            Page.Choices => "",
            _ => "",
        };
        if (page == Page.Choices) LoginChoice.IsOn = Startup.IsOn;

        Dots.Children.Clear();
        foreach (var p in Enum.GetValues<Page>())
        {
            Dots.Children.Add(new Ellipse
            {
                Width = 7, Height = 7,
                Fill = p == page ? Blocks.Accent : Blocks.Brush("ControlStrongFillColorDisabledBrush"),
            });
        }
        // No going back past a finished pairing.
        BackButton.IsVisible = page is Page.Phone or Page.Pair;
        NextButton.Content = page switch
        {
            Page.Pair => "Waiting for your phone…",
            Page.Done => "Start using Nearside",
            _ => "Continue",
        };
        Render(EngineHost.Current);
    }

    private void Render(Snapshot s)
    {
        NextButton.IsEnabled = page != Page.Pair;
        BackButton.IsEnabled = !s.IsPairing;
        if (page == Page.Choices)
        {
            MirrorChoice.IsOn = s.Settings.MirrorNotifications;
            TextsChoice.IsOn = s.Settings.TextMessages;
            ToastChoice.IsOn = s.ClipboardToastHidden ?? false;
            ToastChoice.CanChange = s.ClipboardToastHidden != null; // known once the phone has said
        }
        if (page != Page.Pair) return;

        PairInstruction.Children.Clear();
        PairInstruction.Children.Add(Blocks.Instruction(1, useCode
            ? "In **Wireless debugging**, tap **Pair device with pairing code** and type what it shows below."
            : "In **Wireless debugging**, tap **Pair device with QR code** and scan this code with the scanner that opens. (The Camera app can't read it.)"));
        QrCard.IsVisible = !useCode;
        CodeForm.IsVisible = useCode;
        SwitchMethod.Content = useCode ? "Scan a QR code instead" : "Use a pairing code";
        SwitchMethod.IsEnabled = !s.IsPairing;

        if (s.QrPayload != null && s.QrPayload != shownQr)
        {
            shownQr = s.QrPayload;
            ShowQr(s.QrPayload);
        }
        QrImage.Opacity = s.IsPairing ? 0.15 : 1;
        QrBusy.IsActive = s.IsPairing;
        QrWaiting.IsVisible = !s.IsPairing;
        QrStatus.Text = s.IsPairing ? "Phone found, setting up…" : "Waiting for your phone to scan…";

        HostPortBox.IsEnabled = CodeBox.IsEnabled = !s.IsPairing;
        PairBusy.IsActive = s.IsPairing;
        PairButtonText.Text = s.IsPairing ? "Setting up…" : "Pair and set up";
        PairButton.IsEnabled = !s.IsPairing && (HostPortBox.Text ?? "").Contains(':') && (CodeBox.Text ?? "").Trim().Length >= 6;

        StepsCard.IsVisible = s.SetupSteps.Count > 0;
        StepList.Children.Clear();
        foreach (var step in s.SetupSteps) StepList.Children.Add(StepRow(step));
        // Failed after pairing: the phone already trusts this PC, so no new code is needed.
        if (s.ResumableSetupStep != null)
        {
            var row = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 4, 0, 0), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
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

    private static Control StepRow(SetupStep step)
    {
        var grid = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("16,*") };
        Control mark = step.Status switch
        {
            "running" => new ProgressRing { IsActive = true, Width = 14, Height = 14 },
            "done" => new FontIcon { Glyph = "", FontSize = 14, Foreground = Brushes.LimeGreen },
            "failed" => new FontIcon { Glyph = "", FontSize = 14, Foreground = Brushes.IndianRed },
            _ => new FontIcon { Glyph = "", FontSize = 14, Foreground = Blocks.Secondary },
        };
        mark.VerticalAlignment = VerticalAlignment.Top;
        mark.Margin = new Thickness(0, 2, 0, 0);
        grid.Children.Add(mark);
        var words = new StackPanel { Spacing = 2 };
        words.Children.Add(new TextBlock { Text = step.Title, FontSize = 13, Foreground = step.Status == "pending" ? Blocks.Secondary : Blocks.Primary, TextWrapping = TextWrapping.Wrap });
        if (step.Status == "failed" && step.Message != null)
        {
            words.Children.Add(new TextBlock { Text = step.Message, FontSize = 12, Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap });
        }
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return grid;
    }

    private void ShowQr(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        using var stream = new MemoryStream(png);
        if (payload == shownQr) QrImage.Source = new Bitmap(stream);
    }

    private void OnNext(object? sender, RoutedEventArgs e)
    {
        if (page == Page.Done) Close();
        else Show(page + 1);
    }

    private void OnBack(object? sender, RoutedEventArgs e) => Show(page - 1);

    private void OnSwitchMethod(object? sender, RoutedEventArgs e)
    {
        useCode = !useCode;
        Render(EngineHost.Current);
    }

    private void OnCodeChanged(object? sender, TextChangedEventArgs e)
    {
        if (PairButton != null) Render(EngineHost.Current);
    }

    private void OnPair(object? sender, RoutedEventArgs e) =>
        EngineHost.Command("pair", new { hostPort = (HostPortBox.Text ?? "").Trim(), code = (CodeBox.Text ?? "").Trim() });
}
