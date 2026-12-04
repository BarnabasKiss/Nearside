using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;

namespace Nearside;

/// Saves a window's content as drawn, as a PNG (the demo's screenshots: see App.RunDemo).
internal static class Shots
{
    public static async Task SaveAsync(Window window, object? root, string path) // root: Windows' parameter, kept for App
    {
        await Task.Delay(1500); // laid out and drawn
        // The window itself, so its background is in the picture (WinUI draws the content on Mica).
        Visual visual = window;
        var scale = window.RenderScaling;
        var size = new PixelSize(Math.Max(1, (int)(visual.Bounds.Width * scale)), Math.Max(1, (int)(visual.Bounds.Height * scale)));
        using var bitmap = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        bitmap.Render(visual);
        bitmap.Save(path, new PngBitmapEncoderOptions());
        Log.Info($"saved a shot: {size.Width}x{size.Height}");
    }
}
