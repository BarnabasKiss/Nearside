using System.Diagnostics;

namespace Nearside;

/// The keyboard layout phone apps use for what's typed here, as the Mac's: "name\nlanguage" of
/// this PC's layout ("Danish\nda", "US\nen"), from which the phone picks the Android layout that
/// types the same characters; or the Android layout chosen in Settings.
/// Linux: this PC's layout is XKB's, read from KDE's keyboard settings (kxkbrc's first layout and
/// variant), else from `localectl status`, else XKB_DEFAULT_LAYOUT; its code ("at", "dk", "us")
/// is named as Android names its layouts ("German", "Danish", "English (US)").
internal static class KeyboardLayout
{
    private static (string Layout, string Variant) cached;
    private static long readAt = long.MinValue / 2;

    /// What to send the phone now.
    public static string Hint()
    {
        var chosen = AppSettings.KeyboardLayout;
        if (chosen.Length > 0) return chosen + "\n";
        // Linux: phone windows ask on every activation (no WM_INPUTLANGCHANGE), and reading the
        // layout starts a process: keep the answer for a few seconds.
        if (Environment.TickCount64 - readAt > 5000) { cached = Current(); readAt = Environment.TickCount64; }
        var (layout, variant) = cached;
        if (layout.Length == 0) return "";
        var (name, code) = Name(layout, variant);
        return $"{name}\n{code}";
    }

    /// Linux: the active XKB layout and variant ("at", ""), or empty when none can be read.
    private static (string Layout, string Variant) Current()
    {
        var layouts = Run("kreadconfig6", "--file", "kxkbrc", "--group", "Layout", "--key", "LayoutList");
        if (!string.IsNullOrWhiteSpace(layouts))
        {
            var variants = Run("kreadconfig6", "--file", "kxkbrc", "--group", "Layout", "--key", "VariantList") ?? "";
            return (First(layouts), First(variants));
        }
        // Not KDE, or KDE's default (the system's): what localectl says X11 uses.
        string layout = "", variant = "";
        foreach (var line in (Run("localectl", "status") ?? "").Split('\n'))
        {
            var parts = line.Split(':', 2);
            if (parts.Length != 2) continue;
            if (parts[0].Trim() == "X11 Layout") layout = First(parts[1]);
            else if (parts[0].Trim() == "X11 Variant") variant = First(parts[1]);
        }
        if (layout.Length > 0) return (layout, variant);
        return (First(Environment.GetEnvironmentVariable("XKB_DEFAULT_LAYOUT") ?? ""),
                First(Environment.GetEnvironmentVariable("XKB_DEFAULT_VARIANT") ?? ""));
    }

    private static string First(string list) => list.Split(',')[0].Trim();

    /// Linux: an XKB layout as Android names it, and its language. Android's own names where they
    /// differ by country; elsewhere the language picks (the phone falls back to it).
    private static (string Name, string Language) Name(string layout, string variant) => (layout, variant) switch
    {
        ("us", "intl" or "alt-intl") => ("English (US), International style", "en"),
        ("us", "dvorak") => ("English (US), Dvorak style", "en"),
        ("us", "colemak") => ("English (US), Colemak style", "en"),
        ("us", _) => ("English (US)", "en"),
        ("gb", _) => ("English (UK)", "en"),
        ("ie", _) => ("English (UK)", "en"),
        ("de", _) => ("German", "de"),
        ("at", _) => ("German", "de"), // Austria's keys are Germany's
        ("ch", "fr" or "fr_nodeadkeys" or "fr_mac") => ("French (Switzerland)", "fr"),
        ("ch", _) => ("German (Switzerland)", "de"),
        ("fr", _) => ("French", "fr"),
        ("be", _) => ("Belgian", "fr"),
        ("ca", "multix") => ("English (Canada)", "en"),
        ("ca", _) => ("French (Canada)", "fr"),
        ("dk", _) => ("Danish", "da"),
        ("no", _) => ("Norwegian", "nb"),
        ("se", _) => ("Swedish", "sv"),
        ("fi", _) => ("Finnish", "fi"),
        ("is", _) => ("Icelandic", "is"),
        ("es", _) => ("Spanish", "es"),
        ("latam", _) => ("Spanish (Latin)", "es"),
        ("pt", _) => ("Portuguese", "pt"),
        ("br", _) => ("Portuguese (Brazil)", "pt"),
        ("it", _) => ("Italian", "it"),
        ("nl", _) => ("Dutch", "nl"),
        ("pl", _) => ("Polish", "pl"),
        ("cz", _) => ("Czech", "cs"),
        ("sk", _) => ("Slovak", "sk"),
        ("hu", _) => ("Hungarian", "hu"),
        ("si", _) => ("Slovenian", "sl"),
        ("hr", _) => ("Croatian", "hr"),
        ("rs", _) => ("Serbian", "sr"),
        ("ro", _) => ("Romanian", "ro"),
        ("bg", _) => ("Bulgarian", "bg"),
        ("gr", _) => ("Greek", "el"),
        ("tr", _) => ("Turkish", "tr"),
        ("ru", _) => ("Russian", "ru"),
        ("ua", _) => ("Ukrainian", "uk"),
        ("by", _) => ("Belarusian", "be"),
        ("lt", _) => ("Lithuanian", "lt"),
        ("lv", _) => ("Latvian", "lv"),
        ("ee", _) => ("Estonian", "et"),
        ("il", _) => ("Hebrew", "iw"),
        ("ara", _) => ("Arabic", "ar"),
        ("ge", _) => ("Georgian", "ka"),
        ("am", _) => ("Armenian", "hy"),
        ("mk", _) => ("Macedonian", "mk"),
        ("mn", _) => ("Mongolian", "mn"),
        ("az", _) => ("Azerbaijani", "az"),
        ("kz", _) => ("Kazakh", "kk"),
        ("th", _) => ("Thai", "th"),
        _ => (layout, layout.Length == 2 ? layout : ""), // many XKB codes are the language's
    };

    /// Linux: a tool's output, or null if it isn't there or fails.
    private static string? Run(string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(2000)) { process.Kill(); return null; }
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
