using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Nearside;

/// A phone window: the phone's home screen, or one app, streamed from the phone. The mouse (or a
/// finger, or a pen) works as a finger; the wheel scrolls; typing goes to the app.
/// TODO(phase: phone windows): port windows/App/PhoneWindow.cs (and Recents.cs) on Video/: the
/// engine's session events, the decoder and a view that draws its frames. Stub until then: the
/// entry points App uses, logging that phone windows aren't there yet.
public sealed class PhoneWindow : Window
{
    /// Opens the phone (no package) or one of its apps in a window, once the phone allows it.
    public static Task<PhoneWindow?> OpenAsync(string? package = null, string? activity = null, string? label = null, string? notification = null)
    {
        Log.Info("phone window: not on Linux yet");
        return Task.FromResult<PhoneWindow?>(null);
    }

    /// --demo --app-window: a window as an app's would look (for screenshots).
    public static PhoneWindow ShowDemo(string package, string label)
    {
        var window = new PhoneWindow
        {
            Title = label, Width = 400, Height = 800,
            Content = new TextBlock { Text = $"{label}: phone windows arrive in a later phase.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        window.Show();
        return window;
    }

    /// The engine's "session" events (a stream starting, its frames' size, ending).
    public static void Route(JsonElement e)
    {
    }
}
