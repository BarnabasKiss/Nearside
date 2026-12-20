using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Nearside;

/// The keyboard layout phone apps use for what's typed here, as the Mac's: "name\nlanguage" of
/// this PC's layout ("Danish\nda", "US\nen"), from which the phone picks the Android layout that
/// types the same characters; or the Android layout chosen in Settings.
internal static partial class KeyboardLayout
{
    /// What to send the phone now.
    public static string Hint()
    {
        var chosen = AppSettings.KeyboardLayout;
        if (chosen.Length > 0) return chosen + "\n";
        try
        {
            var layout = GetKeyboardLayout(0); // this thread's: a phone window has the keyboard
            var language = (int)(layout & 0xFFFF);
            var code = language == 0 ? "" : CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName;
            return $"{Name()}\n{code}";
        }
        catch (Exception e) when (e is CultureNotFoundException or ArgumentException)
        {
            return "";
        }
    }

    /// The active layout's English name, as Windows lists it ("Danish", "US", "United Kingdom").
    private static unsafe string Name()
    {
        var id = stackalloc char[9];
        if (!GetKeyboardLayoutNameW(id)) return "";
        var klid = new string(id, 0, 8);
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Keyboard Layouts\{klid}");
        return key?.GetValue("Layout Text") as string ?? "";
    }

    [LibraryImport("user32.dll")] private static partial nint GetKeyboardLayout(uint thread);
    [LibraryImport("user32.dll", EntryPoint = "GetKeyboardLayoutNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetKeyboardLayoutNameW(char* name);
}
