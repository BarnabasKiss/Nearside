using Avalonia;

namespace Nearside;

public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // One Nearside per user: a second start opens the running one's panel instead, or hands it
        // its `nearside:` link (a phone-app shortcut, a link from another launcher).
        // `Nearside --launcher` (Linux, for a shortcut bound in the desktop's settings) opens its
        // launcher instead.
        // Files from Explorer's Send to go to the running one the same way (Linux: Dolphin's
        // service menu, SendToPhone).
        var openLauncher = args is ["--launcher"];
        if (!SingleInstance.Claim(wake: App.LinkArgument() == null && SendToPhone.Arguments() == null && !openLauncher))
        {
            if (App.LinkArgument() is { } link) SingleInstance.SendLink(link);
            else if (openLauncher) SingleInstance.SendLauncher();
            if (SendToPhone.Arguments() is { Length: > 0 } files) SingleInstance.SendFiles(files);
            return;
        }
        // The engine's main actor is the process's main thread (Swift's main queue is tied to it),
        // so Avalonia's UI thread must be this one: started here, from Main.
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    /// Avalonia's entry point (also the previewer's).
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .With(new X11PlatformOptions { WmClass = "Nearside" })
        .LogToTrace();
}
