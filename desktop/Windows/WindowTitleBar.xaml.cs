using System.Windows;

namespace Slick.Windows;

public partial class WindowTitleBar : System.Windows.Controls.UserControl
{
    public WindowTitleBar() => InitializeComponent();

    public string Caption
    {
        get => CaptionText.Text;
        set => CaptionText.Text = value;
    }

    public bool ShowMinimize
    {
        get => MinimizeButton.Visibility == Visibility.Visible;
        set => MinimizeButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(Window.GetWindow(this));
    private void OnClose(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(Window.GetWindow(this));
}
