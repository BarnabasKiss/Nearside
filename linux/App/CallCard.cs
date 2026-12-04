using Avalonia.Controls;

namespace Nearside;

/// The call in progress, in a small card above the taskbar's corner for as long as it goes on
/// (not while its app is open in a window, which shows the call itself): who, for how long, where
/// it's talked, and Mute and Hang up.
/// TODO(phase: calls): port windows/App/CallCard.cs (a borderless card in the work area's bottom
/// right, as ArrivalCard). Stub until then: ringing calls show as a notification (Notifications).
public sealed class CallCard
{
    private readonly Window? window = null; // set once the card is ported
    /// The card's window while a call is shown (for the demo's screenshots).
    public Window? Window => window;
}
