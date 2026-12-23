using System.Windows;
using Kalibr.App.Interop;

namespace Kalibr.App.Shell;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DarkWindow.Attach(this);
    }
}
