using System.Reflection;
using System.Text.Json;
using Avalonia.Threading;

namespace Nearside;

/// Updates. Windows uses WinSparkle (Sparkle's feed, Ed25519 signatures) and installs by itself.
/// Linux, for now: the Linux fork's newest GitHub release is checked (a minute after starting, then
/// daily) and shown in UpdateWindow; Install opens the release's page to download it. Only in
/// release builds (the build number is set). What Nearside reads from GitHub is only shown, never
/// trusted.
/// TODO(phase: packaging): install in place once there's a package (AppImage/Flatpak/RPM) and a
/// signature to check, as WinSparkle does.
internal static partial class Updates
{
    private const string Feed = "https://api.github.com/repos/BarnabasKiss/Nearside/releases/latest";

    /// The commit count, as the Mac's build number; empty in development builds.
    public static readonly string Build = typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "NearsideBuild")?.Value ?? "";
    /// "0.2.0" (without the "+commit" .NET adds).
    public static readonly string Version = (typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion ?? "0.0.0").Split('+')[0];

    public static bool Available => Build.Length > 0;

    private static Dispatcher? queue;
    private static Action? quit;

    public static void Start(Dispatcher uiQueue, Action quitApp)
    {
        if (!Available) return;
        queue = uiQueue;
        quit = quitApp;
        started = true;
        // A minute after starting, then daily.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(24);
            if (AppSettings.AutomaticUpdates) _ = CheckAsync(manual: false); // Settings → General
        };
        timer.Start();
        checkTimer = timer;
    }

    private static bool started;
    private static DispatcherTimer? checkTimer;
    private const string SkippedKey = "Updates.skipped";
    /// The newest release's page, to download it from.
    private static string? releasePage;

    /// A newer release in the feed: its version, build number and notes (plain text, one per point).
    public sealed record Release(string Version, int Build, List<string> Notes);

    /// "Check for updates": says what it found, even when there's nothing new.
    public static void Check()
    {
        if (started) _ = CheckAsync(manual: true);
    }

    /// Not offered again by itself (Check for updates still shows it).
    public static void Skip(Release release) => AppSettings.Set(SkippedKey, release.Build.ToString());

    /// Linux: the release's page, in the browser (Windows: WinSparkle downloads and installs it).
    public static void Install()
    {
        if (releasePage is { } page) Desktop.Open(page);
    }

    public static void Stop()
    {
        checkTimer?.Stop();
        started = false;
    }
}

/// The feed check.
internal static partial class Updates
{
    private static async Task CheckAsync(bool manual)
    {
        Release? release;
        try
        {
            release = await NewestAsync();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Info($"updates: couldn't read the feed ({e.GetType().Name})");
            if (manual) UpdateWindow.Show(null, "Nearside couldn't reach its update feed. Check your internet connection and try again.");
            return;
        }
        if (release == null)
        {
            if (manual) UpdateWindow.Show(null);
            return;
        }
        if (!manual && AppSettings.Get(SkippedKey) == release.Build.ToString()) return;
        Log.Info($"updates: {release.Version} ({release.Build}) is available");
        UpdateWindow.Show(release);
    }

    /// The newest release, if it's newer than this version. GitHub's releases carry no build
    /// number: one is made from the version (1.2.3 → 10203), for "Skip This Version".
    private static async Task<Release?> NewestAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"Nearside/{Version}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var json = JsonDocument.Parse(await http.GetStringAsync(Feed));
        var root = json.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var text = tag.TrimStart('v', 'V').Split('-', '+')[0];
        if (!System.Version.TryParse(text, out var newest) || !System.Version.TryParse(Version, out var current)) return null;
        if (newest <= current) return null;
        releasePage = root.TryGetProperty("html_url", out var url) && url.GetString() is { } page
            && page.StartsWith("https://github.com/", StringComparison.Ordinal) ? page : null;
        // The release's notes: its "- " points, as plain text.
        var notes = (root.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            .Select(line => line[2..].Trim())
            .Where(line => line.Length > 0)
            .ToList();
        var build = newest.Major * 10000 + Math.Max(0, newest.Minor) * 100 + Math.Max(0, newest.Build);
        return new Release(text, build, notes);
    }
}
