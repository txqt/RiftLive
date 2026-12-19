using System.Windows;

namespace RiftLive;

public partial class ReadyWindow : Window
{
    public event Action<bool>? Answer;
    public ReadyWindow()
    {
        InitializeComponent();
        Lang.Changed += () => { if (!Actions.IsEnabled) Message.Text = Lang.T("Ready.Checking"); };
    }
    void Reply(object sender, RoutedEventArgs e)
    {
        if (!Actions.IsEnabled) return;
        Actions.IsEnabled = false;
        Message.Text = Lang.T("Ready.Checking");
        Answer?.Invoke(sender == Accept);
    }
}
