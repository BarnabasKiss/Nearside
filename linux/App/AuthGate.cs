using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Nearside;

/// Windows Hello before phone apps show. Phone apps work while the phone is locked, and their
/// display is always unlocked, so this PC has to be the lock: by default once after each wake or
/// unlock of the PC. Where Hello can't ask (not set up), it allows, as the Mac does without Touch ID.
/// Linux: no Windows Hello; polkit asks for the user's own password (KDE's authentication agent
/// draws the prompt), through Nearside's polkit action dev.nearside.unlock (auth_self_keep:
/// linux/polkit/dev.nearside.unlock.policy, installed into /usr/share/polkit-1/actions). Without
/// the action installed (or without polkit), it allows, as Windows does without Hello.
internal static partial class AuthGate
{
    public enum Mode { Never, AfterWake, EveryOpen }

    private const string Key = "PhoneAppsAuthentication";
    /// Linux: Nearside's polkit action (its prompt's text is in the policy file).
    private const string Action = "dev.nearside.unlock";
    private static bool unlocked;
    private static (string Reason, Task<bool> Task)? asking;
    /// Hello verified someone in this run: from then on, it being unavailable never lets anyone in.
    /// Linux: polkit verified someone.
    private static bool helloWorked;

    /// Windows' lock notifications couldn't be had: without them "after a wake or unlock" can't
    /// be told, so it asks every time.
    /// Linux: logind's Lock and PrepareForSleep signals (TrayIcon).
    public static bool NoLockSignal { get; set; }

    /// The PC locked or went to sleep: open windows cover themselves.
    public static event Action? Locked;

    public static Mode Current
    {
        get => Enum.TryParse<Mode>(AppSettings.Get(Key), out var mode) ? mode : Mode.AfterWake;
        set => AppSettings.Set(Key, value.ToString());
    }

    public static bool IsLocked => Current != Mode.Never && !unlocked;

    public static void Lock()
    {
        unlocked = false;
        if (Current != Mode.Never) Locked?.Invoke();
    }

    /// True once the person has shown it's them (or nothing is asked). `opening`: a new app
    /// window is about to open.
    public static async Task<bool> AuthenticateAsync(Window? window, bool opening)
    {
        switch (Current)
        {
            case Mode.Never: return true;
            case Mode.AfterWake when unlocked && !NoLockSignal: return true;
            case Mode.EveryOpen when unlocked && !opening: return true;
        }
        var ok = await AskAsync(window, "Show your phone's apps");
        if (ok) unlocked = true;
        return ok;
    }

    /// Always asks: for turning the protection down in settings.
    public static Task<bool> ConfirmAsync(Window? window, string reason) => AskAsync(window, reason);

    /// One prompt at a time: the same question shares the prompt up; another waits for it, then asks.
    private static async Task<bool> AskAsync(Window? window, string reason)
    {
        while (asking is { } pending && !pending.Task.IsCompleted)
        {
            if (pending.Reason == reason) return await pending.Task;
            await pending.Task;
        }
        var task = Ask(window, reason);
        asking = (reason, task);
        return await task;
    }

    /// Linux: `pkcheck --allow-user-interaction` on this process, for Nearside's action. polkit's
    /// prompt is the authentication agent's own window (not tied to `window`), and its text is
    /// the policy file's, not `reason`.
    private static async Task<bool> Ask(Window? window, string reason)
    {
        if (await RunAsync("pkaction", ["--action-id", Action]) is not { Exit: 0 })
        {
            // No polkit, or Nearside's action isn't installed (as Windows without Hello, it
            // allows); polkit vanishing after it worked keeps phone apps hidden.
            var allow = !helloWorked;
            Log.Info($"polkit can't ask (the {Action} action isn't installed; see linux/polkit); {(allow ? "allowing" : "refusing")}");
            return allow;
        }
        var result = await RunAsync("pkcheck", ["--action-id", Action, "--process", Subject(), "--allow-user-interaction"]);
        if (result is not { } exit)
        {
            Log.Info($"polkit can't ask (no pkcheck); {(helloWorked ? "refusing" : "allowing")}");
            return !helloWorked;
        }
        // 0: authorized; 1: not (or an error); 3: the prompt was dismissed.
        if (exit.Exit == 0) helloWorked = true;
        else Log.Info($"polkit: not verified ({exit.Exit}{(exit.Error.Length > 0 ? $": {exit.Error}" : "")})");
        return exit.Exit == 0;
    }

    /// This process as polkit names it: pid, start time and uid (so a new process can't take
    /// its pid's place).
    private static string Subject()
    {
        var pid = Environment.ProcessId;
        try
        {
            // /proc/self/stat: the start time is field 22, counted after the command's closing ")".
            var stat = File.ReadAllText("/proc/self/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
            return $"{pid},{fields[19]},{GetUid()}";
        }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or UnauthorizedAccessException)
        {
            return pid.ToString();
        }
    }

    [LibraryImport("libc", EntryPoint = "getuid")]
    private static partial uint GetUid();

    /// Runs a tool and waits for it (the prompt may stay up a while). Null if it isn't there.
    private static async Task<(int Exit, string Error)?> RunAsync(string program, string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process == null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await output;
            return (process.ExitCode, (await error).Trim());
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
