using Windows.System;

namespace Nearside;

/// The launcher's shortcut from anywhere, as the Mac's: Ctrl+Alt+N unless changed in Settings.
/// Stored as "modifiers,key" (RegisterHotKey's values).
internal readonly record struct LauncherShortcut(uint Modifiers, uint Key)
{
    public static readonly LauncherShortcut Default = new(Win32.MOD_CONTROL | Win32.MOD_ALT, 'N');
    private const string SettingKey = "LauncherShortcut";

    public static LauncherShortcut Current
    {
        get
        {
            var parts = (AppSettings.Get(SettingKey) ?? "").Split(',');
            return parts.Length == 2 && uint.TryParse(parts[0], out var modifiers) && uint.TryParse(parts[1], out var key)
                && Valid(modifiers, key) ? new(modifiers, key) : Default;
        }
        set => AppSettings.Set(SettingKey, $"{value.Modifiers},{value.Key}");
    }

    /// Ctrl or Alt with a key, so it doesn't take typing from other apps.
    public static bool Valid(uint modifiers, uint key) =>
        (modifiers & (Win32.MOD_CONTROL | Win32.MOD_ALT)) != 0 && key is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C);

    /// From a key press in the recorder; null without Ctrl or Alt, or for a modifier on its own.
    public static LauncherShortcut? From(VirtualKey key, bool control, bool alt, bool shift)
    {
        uint modifiers = (control ? Win32.MOD_CONTROL : 0) | (alt ? Win32.MOD_ALT : 0) | (shift ? Win32.MOD_SHIFT : 0);
        return Valid(modifiers, (uint)key) && key is not (VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift
            or VirtualKey.LeftControl or VirtualKey.RightControl or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftShift or VirtualKey.RightShift or VirtualKey.LeftWindows or VirtualKey.RightWindows)
            ? new(modifiers, (uint)key) : null;
    }

    /// "Ctrl+Alt+N".
    public string Title
    {
        get
        {
            var parts = new List<string>();
            if ((Modifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & Win32.MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
            parts.Add(Key switch
            {
                >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)Key).ToString(),
                >= 0x70 and <= 0x87 => $"F{Key - 0x6F}",
                0x20 => "Space",
                _ => ((VirtualKey)Key).ToString(),
            });
            return string.Join("+", parts);
        }
    }
}
