using Avalonia.Controls;
using Avalonia.Layout;

namespace Nearside;

/// Text messages (SMS): conversations on the left, the selected one on the right. Nothing is kept
/// on this PC: it's all fetched from the phone while the window is open.
/// TODO(phase: messages): port windows/App/MessagesWindow.cs. Stub until then: a window that says so.
public sealed class MessagesWindow : Window
{
    public MessagesWindow()
    {
        Title = "Messages";
        Content = new TextBlock { Text = "Text messages arrive in a later phase.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    }

    public void ShowCentered()
    {
        Width = 860;
        Height = 620;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Show();
        Activate();
    }
}
