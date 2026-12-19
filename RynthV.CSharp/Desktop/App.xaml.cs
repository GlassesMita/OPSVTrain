using System.Windows;

namespace RynthV.Desktop;

public partial class App : Application
{
    private void Start(object sender, StartupEventArgs e)
    {
        MainWindow = new MainWindow(e.Args.FirstOrDefault());
        MainWindow.Show();
    }
}
