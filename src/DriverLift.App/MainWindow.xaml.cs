using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace DriverLift.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Resize(new SizeInt32(1100, 760));
    }
}
