using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace Stillroot.Console.Harness;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "Stillroot Console Harness";
        AppWindow.Resize(new SizeInt32(1100, 760));
    }

    internal Stillroot.Console.ConsoleView ConsoleView => Terminal;

    internal void SetStatus(string text) => StatusText.Text = text;
}
