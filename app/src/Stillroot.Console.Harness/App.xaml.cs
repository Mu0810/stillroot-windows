using System;
using Microsoft.UI.Xaml;

namespace Stillroot.Console.Harness;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
    }

    // Stillroot.Console.Harness.exe --selftest <result.json> --mole <mo.exe> [--webview2-data <folder>]
    // Without --selftest the window only hosts an idle ConsoleView (default policy: deny all).
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        string[] argv = Environment.GetCommandLineArgs();
        // The host owns the WebView2 user data folder; set it before the control loads.
        if (ArgAfter(argv, "--webview2-data") is { } dataFolder) _window.ConsoleView.WebView2UserDataFolder = dataFolder;
        string? resultPath = ArgAfter(argv, "--selftest");
        if (resultPath is null)
        {
            _window.Activate();
            return;
        }

        // Show without taking focus: another worker drives UI Automation on this desktop.
        _window.AppWindow.Show(false);
        string mole = ArgAfter(argv, "--mole") ?? "";
        bool pass = await new SelfTest(_window, mole).RunAsync(resultPath);
        Environment.Exit(pass ? 0 : 1);
    }

    private static string? ArgAfter(string[] argv, string name)
    {
        int i = Array.FindIndex(argv, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < argv.Length ? argv[i + 1] : null;
    }
}
