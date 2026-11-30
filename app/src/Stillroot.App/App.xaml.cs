using Microsoft.UI.Xaml;

namespace Stillroot.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            // Keep the window up and say what happened instead of closing on a stray error.
            CrashLog.Write("ui", e.Exception);
            e.Handled = true;
            _window?.ShowError(e.Exception?.Message ?? e.Message);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write("fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("task", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}

/// <summary>%LOCALAPPDATA%\Stillroot\errors.log: what went wrong, for a bug report. Never throws.</summary>
internal static class CrashLog
{
    public static void Write(string kind, Exception? exception)
    {
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stillroot");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "errors.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {kind}: {exception}\r\n");
        }
        catch (Exception)
        {
            // Logging must never be the second failure.
        }
    }
}
