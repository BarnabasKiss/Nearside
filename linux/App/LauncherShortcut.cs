using Avalonia.Input;

namespace Nearside;

/// The launcher's shortcut from anywhere, as the Mac's: Ctrl+Alt+N unless changed in Settings.
/// Stored as "modifiers,key" (RegisterHotKey's values).
/// Linux: the same stored values as Windows; GlobalShortcut hands it to KDE's kglobalaccel as a Qt
/// key code (QtKey), so it also shows, and can be changed, in System Settings → Shortcuts.
internal readonly record struct LauncherShortcut(uint Modifiers, uint Key)
{
    // Linux: RegisterHotKey's modifier values (Win32.MOD_*), which Linux has no Win32 for.
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4;
    public static readonly LauncherShortcut Default = new(MOD_CONTROL | MOD_ALT, 'N');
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
        (modifiers & (MOD_CONTROL | MOD_ALT)) != 0 && key is not (0x10 or 0x11 or 0x12 or 0x5B or 0x5C);

    /// From a key press in the recorder; null without Ctrl or Alt, or for a modifier on its own.
    /// Linux: Avalonia's Key, turned into the Windows key code; only keys KDE can be given (letters,
    /// digits, F1 to F24, Space): null for others.
    public static LauncherShortcut? From(Key key, bool control, bool alt, bool shift)
    {
        uint modifiers = (control ? MOD_CONTROL : 0) | (alt ? MOD_ALT : 0) | (shift ? MOD_SHIFT : 0);
        uint? code = key switch
        {
            >= Avalonia.Input.Key.A and <= Avalonia.Input.Key.Z => (uint)('A' + (key - Avalonia.Input.Key.A)),
            >= Avalonia.Input.Key.D0 and <= Avalonia.Input.Key.D9 => (uint)('0' + (key - Avalonia.Input.Key.D0)),
            >= Avalonia.Input.Key.F1 and <= Avalonia.Input.Key.F24 => (uint)(0x70 + (key - Avalonia.Input.Key.F1)),
            Avalonia.Input.Key.Space => 0x20,
            _ => null,
        };
        return code is { } k && Valid(modifiers, k) ? new(modifiers, k) : null;
    }

    /// Linux: as a Qt key code (Qt::CTRL | Qt::ALT | Qt::Key_N), for kglobalaccel.
    public int QtKey
    {
        get
        {
            var qt = Key switch
            {
                >= 0x70 and <= 0x87 => 0x01000030 + (int)(Key - 0x70), // Qt::Key_F1...
                _ => (int)Key, // letters, digits and Space are Qt's own
            };
            if ((Modifiers & MOD_CONTROL) != 0) qt |= 0x04000000;
            if ((Modifiers & MOD_ALT) != 0) qt |= 0x08000000;
            if ((Modifiers & MOD_SHIFT) != 0) qt |= 0x02000000;
            return qt;
        }
    }

    /// Linux: back from a Qt key code (what kglobalaccel has in force); null for what this can't store.
    public static LauncherShortcut? FromQt(int qt)
    {
        uint modifiers = ((qt & 0x04000000) != 0 ? MOD_CONTROL : 0) | ((qt & 0x08000000) != 0 ? MOD_ALT : 0)
            | ((qt & 0x02000000) != 0 ? MOD_SHIFT : 0);
        if ((qt & 0x10000000) != 0) return null; // Meta: not one of these
        var key = qt & 0x01FFFFFF;
        uint? code = key switch
        {
            >= 'A' and <= 'Z' or >= '0' and <= '9' or 0x20 => (uint)key,
            >= 0x01000030 and <= 0x01000047 => (uint)(0x70 + key - 0x01000030),
            _ => null,
        };
        return code is { } k && Valid(modifiers, k) ? new(modifiers, k) : null;
    }

    /// "Ctrl+Alt+N".
    public string Title
    {
        get
        {
            var parts = new List<string>();
            if ((Modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
            if ((Modifiers & MOD_ALT) != 0) parts.Add("Alt");
            if ((Modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
            parts.Add(Key switch
            {
                >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)Key).ToString(),
                >= 0x70 and <= 0x87 => $"F{Key - 0x6F}",
                0x20 => "Space",
                _ => $"0x{Key:X2}", // Linux: no VirtualKey names
            });
            return string.Join("+", parts);
        }
    }
}
