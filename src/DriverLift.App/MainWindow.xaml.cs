using System.Security.Principal;
using Microsoft.UI.Xaml;

namespace DriverLift.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        StatusText.Text = elevated ? "Running as administrator" : "Not elevated";
    }
}
