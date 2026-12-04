using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Nearside;

/// Nearside's own "update available" window, in the app's style (WinSparkle's is a classic dialog
/// that doesn't follow dark mode). Shows the new version's notes from the feed; Install hands over
/// to WinSparkle, which downloads, checks the signature and runs the installer.
/// Linux: Install opens the release's page (Updates.Install), so its button says so.
internal sealed class UpdateWindow : Window
{
    private static UpdateWindow? shown;
    public static UpdateWindow? Current => shown;

    /// One at a time: a new check replaces what an open one says.
    public static void Show(Updates.Release? release, string? error = null)
    {
        shown?.Close();
        shown = new UpdateWindow(release, error);
        shown.Closed += (s, _) => { if (shown == s) shown = null; };
        shown.ShowCentered();
    }

    private UpdateWindow(Updates.Release? release, string? error)
    {
        Title = release != null ? "Nearside update" : "Nearside";
        Icon = new WindowIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Nearside.png"));
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var page = new Grid { Margin = new Thickness(28, 24, 28, 24), RowSpacing = 16, RowDefinitions = new RowDefinitions("Auto,*,Auto") };

        var header = new Grid { ColumnSpacing = 16, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        header.Children.Add(new Image
        {
            Source = new Bitmap(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Logo.png")),
            Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Top,
        });
        var titles = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock
        {
            Text = release != null ? $"Nearside {release.Version} is available" : error != null ? "Couldn't check for updates" : "Nearside is up to date",
            FontSize = 20, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        titles.Children.Add(new TextBlock
        {
            Text = release != null ? $"You have {Updates.Version}. Download it from its release page."
                : error ?? $"You have the newest version, {Updates.Version}.",
            Foreground = Blocks.Secondary, TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(titles, 1);
        header.Children.Add(titles);
        page.Children.Add(header);

        if (release != null && release.Notes.Count > 0)
        {
            var notes = new StackPanel { Spacing = 10 };
            notes.Children.Add(new TextBlock { Text = "What's new", FontWeight = FontWeight.SemiBold });
            foreach (var note in release.Notes)
            {
                var row = new Grid { ColumnSpacing = 10, ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                row.Children.Add(new Ellipse
                {
                    Width = 6, Height = 6, Margin = new Thickness(2, 7, 0, 0), VerticalAlignment = VerticalAlignment.Top,
                    Fill = Blocks.Brush("AccentFillColorDefaultBrush"),
                });
                var text = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                notes.Children.Add(row);
            }
            var card = new Border
            {
                Padding = new Thickness(18, 14, 18, 16), CornerRadius = new CornerRadius(8),
                Background = Blocks.Brush("CardBackgroundFillColorDefaultBrush"),
                BorderBrush = Blocks.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1),
                Child = new ScrollViewer { Content = notes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            };
            Grid.SetRow(card, 1);
            page.Children.Add(card);
        }

        var buttons = new Grid { ColumnSpacing = 8, ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        if (release != null)
        {
            var skip = new Button { Content = "Skip This Version" };
            skip.Click += (_, _) => { Updates.Skip(release); Close(); };
            buttons.Children.Add(skip);
            var later = new Button { Content = "Later" };
            later.Click += (_, _) => Close();
            Grid.SetColumn(later, 2);
            buttons.Children.Add(later);
            var install = new Button { Content = "Open Download Page", Classes = { "accent" } };
            install.Click += (_, _) => { Close(); Updates.Install(); };
            Grid.SetColumn(install, 3);
            buttons.Children.Add(install);
        }
        else
        {
            var ok = new Button { Content = "OK", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center, Classes = { "accent" } };
            ok.Click += (_, _) => Close();
            Grid.SetColumn(ok, 3);
            buttons.Children.Add(ok);
        }
        Grid.SetRow(buttons, 2);
        page.Children.Add(buttons);
        Content = page;
        height = release != null && release.Notes.Count > 0 ? Math.Min(560, 250 + release.Notes.Count * 46) : 210;
    }

    private readonly int height;

    private void ShowCentered()
    {
        Width = 540;
        Height = height;
        Show();
        Activate();
    }
}
