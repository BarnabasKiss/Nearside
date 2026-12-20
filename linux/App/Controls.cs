using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Nearside;

/// A setting with an explanation and a switch, on a soft card.
public sealed class Choice : UserControl
{
    private readonly TextBlock title = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock text = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly ToggleSwitch toggle = new() { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Top };
    private readonly FontIcon lockIcon = new() { Glyph = "\uE72E", FontSize = 12, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel lockRow = new() { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
    private bool updating, locked, canChange = true;

    /// The user flipped the switch.
    public event Action<bool>? Toggled;
    /// "Get More Features" on a locked one.
    public event Action? UnlockRequested;

    public Choice()
    {
        text.Foreground = Blocks.Secondary;
        var unlock = new Button { Content = "Get More Features…" };
        unlock.Click += (_, _) => UnlockRequested?.Invoke();
        lockRow.Children.Add(new TextBlock { Text = "Needs Wireless debugging.", FontSize = 12.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        lockRow.Children.Add(unlock);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { lockIcon, title } };
        var words = new StackPanel { Spacing = 3, Children = { heading, text, lockRow } };
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(words);
        Grid.SetColumn(toggle, 1);
        grid.Children.Add(toggle);
        Content = new Border
        {
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(10),
            Background = Blocks.Subtle,
            Child = grid,
        };
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (!updating) Toggled?.Invoke(toggle.IsChecked == true);
        };
    }

    public string Title { get => title.Text ?? ""; set => title.Text = value; }
    public string Text { get => text.Text ?? ""; set => text.Text = value; }

    /// Shows a value without reporting it as a change.
    public bool IsOn
    {
        get => toggle.IsChecked == true;
        set
        {
            if (IsOn == value) return;
            updating = true;
            toggle.IsChecked = value;
            updating = false;
        }
    }

    public bool CanChange { get => canChange; set { canChange = value; toggle.IsEnabled = canChange && !locked; } }

    /// Not in the simple setup: a lock, "Needs Wireless debugging" and the way to the full setup.
    public bool Locked
    {
        get => locked;
        set
        {
            locked = value;
            lockIcon.IsVisible = lockRow.IsVisible = value;
            toggle.IsEnabled = canChange && !locked;
        }
    }
}

/// Small building blocks shared by the windows.
internal static class Blocks
{
    /// WinUI's theme brushes (App.axaml defines them per theme): one brush each, its colour
    /// following the theme, so code-built elements keep up with a switch to light or dark.
    public static IBrush Secondary => Brush("TextFillColorSecondaryBrush");
    public static IBrush Accent => Brush("AccentTextFillColorPrimaryBrush");
    public static IBrush Subtle => Brush("SubtleFillColorSecondaryBrush");
    public static IBrush Primary => Brush("TextFillColorPrimaryBrush");

    private static readonly Dictionary<string, SolidColorBrush> Brushes = [];

    public static IBrush Brush(string key)
    {
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        brush = new SolidColorBrush(Lookup(key));
        if (Brushes.Count == 0 && Application.Current is { } app)
        {
            app.ActualThemeVariantChanged += (_, _) =>
            {
                foreach (var (name, shown) in Brushes) shown.Color = Lookup(name);
            };
        }
        Brushes[key] = brush;
        return brush;
    }

    private static Color Lookup(string key)
    {
        var app = Application.Current;
        if (app == null) return Colors.Gray;
        // The accent brushes take their colour from Fluent's accent colours (App.axaml), which a
        // lookup outside the tree doesn't resolve: read those directly.
        var dark = app.ActualThemeVariant == ThemeVariant.Dark;
        var accent = key switch
        {
            "AccentFillColorDefaultBrush" => dark ? "SystemAccentColorLight2" : "SystemAccentColorDark1",
            "AccentTextFillColorPrimaryBrush" => dark ? "SystemAccentColorLight3" : "SystemAccentColorDark2",
            _ => null,
        };
        if (accent != null && app.TryGetResource(accent, app.ActualThemeVariant, out var shade) && shade is Color accentColor) return accentColor;
        if (app.TryGetResource(key, app.ActualThemeVariant, out var value))
        {
            if (value is ISolidColorBrush solid) return solid.Color;
            if (value is Color color) return color;
        }
        return Colors.Gray;
    }

    /// An icon in a soft tile, a title and a line of text.
    public static Control Feature(string glyph, string title, string text)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Top,
            Background = Subtle,
            Child = new FontIcon { Glyph = glyph, FontSize = 16, Foreground = Accent },
        });
        var words = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = text, FontSize = 13, Foreground = Secondary, TextWrapping = TextWrapping.Wrap },
            },
        };
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return grid;
    }

    /// A numbered step. `**bold**` parts of the text are set in bold.
    public static Control Instruction(int number, string text)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11), VerticalAlignment = VerticalAlignment.Top,
            Background = Subtle,
            Child = new TextBlock
            {
                Text = number.ToString(), FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Accent,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        var block = new TextBlock { FontSize = 13.5, TextWrapping = TextWrapping.Wrap, Inlines = [] };
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            var run = new Run { Text = parts[i] };
            if (i % 2 == 1) run.FontWeight = FontWeight.SemiBold;
            block.Inlines!.Add(run);
        }
        Grid.SetColumn(block, 1);
        grid.Children.Add(block);
        return grid;
    }

    /// Stacks elements in a grid's rows (the grid's RowSpacing spaces them).
    public static void Fill(Grid grid, params Control[] rows)
    {
        grid.Children.Clear();
        grid.RowDefinitions.Clear();
        for (var i = 0; i < rows.Length; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(rows[i], i);
            grid.Children.Add(rows[i]);
        }
    }

    /// A tooltip and the name a screen reader says (WinUI's ToolTipService and AutomationProperties).
    public static void Describe(Control control, string? words)
    {
        ToolTip.SetTip(control, words);
        Avalonia.Automation.AutomationProperties.SetName(control, words);
    }
}

// MARK: WinUI's controls that Avalonia lacks (Linux only): small stand-ins with the same names, so
// code ported from windows/App reads the same.

/// WinUI's FontIcon: a Segoe Fluent Icons glyph, drawn from Glyphs' outlines in the text colour.
public sealed class FontIcon : Control
{
    public static readonly StyledProperty<string> GlyphProperty = AvaloniaProperty.Register<FontIcon, string>(nameof(Glyph), "");
    public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<FontIcon>();
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<FontIcon>();

    static FontIcon()
    {
        AffectsRender<FontIcon>(GlyphProperty, ForegroundProperty);
        AffectsMeasure<FontIcon>(FontSizeProperty, GlyphProperty);
    }

    public string Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(FontSize, FontSize);

    public override void Render(DrawingContext context)
    {
        if (Glyphs.For(Glyph) is not { } geometry) return;
        var scale = FontSize / 20;
        var offset = new Vector((Bounds.Width - FontSize) / 2, (Bounds.Height - FontSize) / 2);
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offset)))
        {
            context.DrawGeometry(Foreground ?? Blocks.Primary, null, geometry);
        }
    }
}

/// WinUI's ProgressRing: a turning arc while IsActive.
public sealed class ProgressRing : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty = AvaloniaProperty.Register<ProgressRing, bool>(nameof(IsActive), true);
    private double angle;
    private bool ticking;

    static ProgressRing() => AffectsRender<ProgressRing>(IsActiveProperty);

    public bool IsActive { get => GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty) Tick();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Tick();
    }

    private void Tick()
    {
        if (ticking || !IsActive || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is not { } top) return;
        ticking = true;
        top.RequestAnimationFrame(time =>
        {
            ticking = false;
            angle = time.TotalMilliseconds / 1000 * 360 % 360;
            InvalidateVisual();
            Tick();
        });
    }

    public override void Render(DrawingContext context)
    {
        if (!IsActive) return;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var thickness = Math.Max(1.5, size / 10);
        var radius = (size - thickness) / 2;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        Point At(double degrees) => new(center.X + radius * Math.Cos(degrees * Math.PI / 180), center.Y + radius * Math.Sin(degrees * Math.PI / 180));
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(At(angle), false);
            g.ArcTo(At(angle + 100), new Size(radius, radius), 0, false, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(Blocks.Brush("AccentFillColorDefaultBrush"), thickness, lineCap: PenLineCap.Round), arc);
    }
}

public enum InfoBarSeverity { Informational, Success, Warning, Error }

/// WinUI's InfoBar: a banner with a title, a message and an action button; shown while IsOpen.
public sealed class InfoBar : UserControl
{
    private readonly TextBlock title = new() { FontWeight = FontWeight.SemiBold, FontSize = 13, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock message = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly FontIcon icon = new() { FontSize = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
    private readonly ContentControl action = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border card;
    private InfoBarSeverity severity;

    public InfoBar()
    {
        var words = new StackPanel { Spacing = 2, Children = { title, message } };
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(icon);
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        Grid.SetColumn(action, 2);
        grid.Children.Add(action);
        card = new Border { Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Child = grid };
        Content = card;
        Severity = InfoBarSeverity.Informational;
        IsOpen = false;
    }

    public string? Title { get => title.Text; set { title.Text = value; title.IsVisible = !string.IsNullOrEmpty(value); } }
    public string? Message { get => message.Text; set { message.Text = value; message.IsVisible = !string.IsNullOrEmpty(value); } }
    public bool IsOpen { get => IsVisible; set => IsVisible = value; }
    public bool IsClosable { get; set; }
    public Control? ActionButton { get => action.Content as Control; set => action.Content = value; }

    public InfoBarSeverity Severity
    {
        get => severity;
        set
        {
            severity = value;
            var (glyph, color) = value switch
            {
                InfoBarSeverity.Warning => ("", Color.FromRgb(0xF7, 0xA8, 0x00)),
                InfoBarSeverity.Error => ("", Color.FromRgb(0xD1, 0x34, 0x38)),
                InfoBarSeverity.Success => ("", Color.FromRgb(0x10, 0x7C, 0x10)),
                _ => ("", Color.FromRgb(0x00, 0x78, 0xD4)),
            };
            icon.Glyph = value == InfoBarSeverity.Informational ? "" : glyph;
            icon.Foreground = new SolidColorBrush(color);
            card.Background = new SolidColorBrush(color, 0.12);
            card.BorderBrush = new SolidColorBrush(color, 0.3);
        }
    }
}

/// WinUI's SelectorBar: a row of tabs (Avalonia's TabStrip).
public sealed class SelectorBar : TabStrip
{
    protected override Type StyleKeyOverride => typeof(TabStrip);
}

/// A SelectorBar's tab, with WinUI's Text.
public sealed class SelectorBarItem : TabStripItem
{
    protected override Type StyleKeyOverride => typeof(TabStripItem);

    /// WinUI's SelectorBar size (Fluent's TabStripItem is a large header).
    public SelectorBarItem()
    {
        FontSize = 14;
        MinHeight = 36;
        Padding = new Thickness(10, 0, 10, 0);
    }

    public string Text
    {
        get => Content as string ?? "";
        set => Content = value;
    }
}

public enum ContentDialogResult { None, Primary }

/// WinUI's ContentDialog: a small modal window over its owner, with a primary and a close button.
public sealed class ContentDialog
{
    public Window? Owner { get; init; }
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
    /// Linux: WinUI's Content can be any element (a form); this shows in place of the text when set.
    public Control? Body { get; init; }
    public string PrimaryButtonText { get; init; } = "OK";
    public string CloseButtonText { get; init; } = "Cancel";
    public bool PrimaryIsDefault { get; init; } = true;

    public async Task<ContentDialogResult> ShowAsync()
    {
        var result = ContentDialogResult.None;
        var window = new Window
        {
            Title = Title, Width = 420, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };
        var primary = new Button { Content = PrimaryButtonText, MinWidth = 96, IsDefault = PrimaryIsDefault, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (PrimaryIsDefault) primary.Classes.Add("accent");
        var close = new Button { Content = CloseButtonText, MinWidth = 96, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        primary.Click += (_, _) => { result = ContentDialogResult.Primary; window.Close(); };
        close.Click += (_, _) => window.Close();
        window.Content = new StackPanel
        {
            Margin = new Thickness(24, 20, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                Body ?? new TextBlock { Text = Content, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { primary, close } },
            },
        };
        if (Owner != null && Owner.IsVisible) await window.ShowDialog(Owner);
        else
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            await closed.Task;
        }
        return result;
    }
}
