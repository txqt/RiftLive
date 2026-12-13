using System.Windows;

namespace RiftLive;

public partial class ReadyWindow : Window
{
    public event Action<bool>? Answer;
    public ReadyWindow() => InitializeComponent();
    void Reply(object sender, RoutedEventArgs e)
    {
        if (!Actions.IsEnabled) return;
        Actions.IsEnabled = false;
        Message.Text = "Checking the match…";
        Answer?.Invoke(sender == Accept);
    }
}
