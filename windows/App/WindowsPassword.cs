using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Nearside;

/// The Windows account's password, where Windows Hello can't ask (no PIN, fingerprint or face set
/// up): the same as the Mac, which asks for its password without Touch ID. Windows' own sign-in
/// dialog, checked against this account only; the password never leaves this process and is
/// cleared once checked. An account with no password lets you in, as the Mac does.
internal static class WindowsPassword
{
    public enum Outcome { Verified, Cancelled, NoPassword }

    /// Shows the dialog until the right password or Cancel. Blocks: call it off the UI thread.
    public static Outcome Ask(nint owner, string reason)
    {
        if (HasNoPassword()) return Outcome.NoPassword;
        uint error = 0;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var info = new CREDUI_INFO
            {
                cbSize = Marshal.SizeOf<CREDUI_INFO>(), hwndParent = owner, pszCaptionText = "Nearside",
                pszMessageText = $"{reason}: enter your Windows password. With Windows Hello set up, your PIN or fingerprint works instead.",
            };
            uint package = 0;
            var save = false;
            var result = CredUIPromptForWindowsCredentials(ref info, error, ref package, 0, 0, out var buffer, out var size, ref save,
                CREDUIWIN_ENUMERATE_CURRENT_USER);
            if (result != 0) return Outcome.Cancelled; // 1223: Cancel
            try
            {
                var user = new StringBuilder(514);
                var domain = new StringBuilder(338);
                var password = new StringBuilder(256);
                int userLength = user.Capacity, domainLength = domain.Capacity, passwordLength = password.Capacity;
                if (!CredUnPackAuthenticationBuffer(0, buffer, size, user, ref userLength, domain, ref domainLength, password, ref passwordLength))
                {
                    error = (uint)Marshal.GetLastWin32Error();
                    continue;
                }
                var verified = IsThisAccount(user.ToString(), domain.ToString(), password.ToString());
                password.Clear();
                if (verified) return Outcome.Verified;
                error = 1326; // "The user name or password is incorrect."
            }
            finally
            {
                // The packed password, wiped before it's freed.
                if (buffer != 0)
                {
                    Marshal.Copy(new byte[size], 0, buffer, (int)size);
                    CoTaskMemFree(buffer);
                }
            }
        }
        return Outcome.Cancelled;
    }

    /// The name and password sign in to this PC's current account (not just any account).
    private static bool IsThisAccount(string user, string domain, string password)
    {
        // "PC\name", or "MicrosoftAccount\name@example.com" (signed in with its full address).
        if (user.Contains('\\'))
        {
            var slash = user.IndexOf('\\');
            domain = user[..slash];
            user = user[(slash + 1)..];
        }
        string? logonDomain = domain.Equals("MicrosoftAccount", StringComparison.OrdinalIgnoreCase) || domain.Length == 0 ? null : domain;
        if (!LogonUser(user, logonDomain, password, LOGON32_LOGON_INTERACTIVE, LOGON32_PROVIDER_DEFAULT, out var token)) return false;
        try
        {
            using var identity = new WindowsIdentity(token);
            using var current = WindowsIdentity.GetCurrent();
            return identity.User != null && identity.User == current.User;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// The account signs in with no password at all (Windows then refuses a blank one for this
    /// kind of sign-in, error 1327, or accepts it).
    private static bool HasNoPassword()
    {
        if (LogonUser(Environment.UserName, Environment.UserDomainName, "", LOGON32_LOGON_INTERACTIVE, LOGON32_PROVIDER_DEFAULT, out var token))
        {
            CloseHandle(token);
            return true;
        }
        return Marshal.GetLastWin32Error() == 1327;
    }

    private const int LOGON32_LOGON_INTERACTIVE = 2;
    private const int LOGON32_PROVIDER_DEFAULT = 0;
    private const uint CREDUIWIN_ENUMERATE_CURRENT_USER = 0x200;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDUI_INFO
    {
        public int cbSize;
        public nint hwndParent;
        public string pszMessageText;
        public string pszCaptionText;
        public nint hbmBanner;
    }

    [DllImport("credui.dll", CharSet = CharSet.Unicode)]
    private static extern uint CredUIPromptForWindowsCredentials(ref CREDUI_INFO info, uint authError, ref uint authPackage,
        nint inBuffer, uint inBufferSize, out nint outBuffer, out uint outBufferSize, ref bool save, uint flags);

    [DllImport("credui.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredUnPackAuthenticationBuffer(uint flags, nint buffer, uint size, StringBuilder user, ref int userLength,
        StringBuilder domain, ref int domainLength, StringBuilder password, ref int passwordLength);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LogonUser(string user, string? domain, string password, int logonType, int provider, out nint token);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(nint pointer);
}
