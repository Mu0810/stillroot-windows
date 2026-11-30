using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Stillroot.App.Pages;
using Stillroot.Core.Engine;

namespace Stillroot.App;

public sealed partial class MainWindow : Window
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        ["dashboard"] = typeof(DashboardPage),
        ["analyze"] = typeof(AnalyzePage),
        ["history"] = typeof(HistoryPage),
        ["uninstall"] = typeof(UninstallPage),
        ["clean"] = typeof(CleanPage),
        ["optimize"] = typeof(OptimizePage),
        ["purge"] = typeof(PurgePage),
        ["installer"] = typeof(InstallerPage),
        ["console"] = typeof(ConsolePage),
        ["settings"] = typeof(SettingsPage),
    };

    private NavigationViewItem? _shown;
    private bool _reverting;
    private bool _asking;
    private bool _closeApproved;

    public MainWindow()
    {
        InitializeComponent();
        Title = "Stillroot";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        // 1280 x 860 effective pixels, so the console fits Mole's pickers (about 23 rows) at any display scale,
        // but never more than 95% of the work area. AppWindow sizes are physical pixels.
        double scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        Windows.Graphics.RectInt32 work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        AppWindow.Resize(new Windows.Graphics.SizeInt32(
            (int)Math.Min(1280 * Math.Max(scale, 1), work.Width * 0.95),
            (int)Math.Min(860 * Math.Max(scale, 1), work.Height * 0.95)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 620;
        }

        // Mica on Windows 11; Windows 10 gets the solid page background instead.
        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
        else
        {
            RootGrid.Background = Theme.Brush("SolidBackgroundFillColorBaseBrush", "ApplicationPageBackgroundThemeBrush");
        }

        Nav.IsEnabled = false;
        RootGrid.Loaded += async (_, _) => await StartAsync();
        AppWindow.Closing += OnClosing;
    }

    public void ShowError(string message)
    {
        GlobalInfo.Severity = InfoBarSeverity.Error;
        GlobalInfo.Title = "Something went wrong";
        GlobalInfo.Message = message;
        GlobalInfo.IsOpen = true;
    }

    private async Task StartAsync()
    {
        if (AppServices.SafeMode)
        {
            SafeModeBadge.Visibility = Visibility.Visible;
        }

        EngineStatus status;
        try
        {
            status = await EngineCheck.RunAsync(AppServices.Mole);
        }
        catch (Exception ex)
        {
            status = new EngineStatus(false, AppServices.Layout, null, null, 0, [$"The engine check failed: {ex.Message}"]);
        }

        AppServices.Engine = status;
        StartupOverlay.Visibility = Visibility.Collapsed;
        Nav.IsEnabled = true;
        if (status.Ok)
        {
            Nav.SelectedItem = Nav.MenuItems[0];
            return;
        }

        // Without a verified engine only Settings & About stays open; the error page says what to do.
        foreach (object item in Nav.MenuItems)
        {
            if (item is NavigationViewItem navItem)
            {
                navItem.IsEnabled = false;
            }
        }

        ContentFrame.Navigate(typeof(EngineErrorPage), status, Motion.PageTransition);
    }

    private async void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_reverting || args.SelectedItemContainer is not NavigationViewItem target || target.Tag is not string tag ||
            !Pages.TryGetValue(tag, out Type? page) || ContentFrame.CurrentSourcePageType == page)
        {
            return;
        }

        // r4-review #4: a real console run keeps its page. Leaving asks first; only Yes (or Stop) ends Mole.
        if (ConsoleRunner.LiveRealRun is { } real)
        {
            _reverting = true;
            Nav.SelectedItem = _shown;
            _reverting = false;
            if (await AskToStopAsync(real, "leave"))
            {
                Nav.SelectedItem = target;
            }

            return;
        }

        // A dry run may end on navigate: nothing is removed, and a picker must not wait unseen.
        foreach (ConsoleRunner dryRun in ConsoleRunner.Live)
        {
            dryRun.Stop();
        }

        _shown = target;
        ContentFrame.Navigate(page, null, Motion.PageTransition);
    }

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_closeApproved && ConsoleRunner.LiveRealRun is { } real)
        {
            args.Cancel = true;
            if (await AskToStopAsync(real, "close Stillroot"))
            {
                _closeApproved = true;
                Close();
            }

            return;
        }

        foreach (ConsoleRunner run in ConsoleRunner.Live)
        {
            run.Stop();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    /// <summary>Asks before a live real run is stopped; Yes stops it and waits for Mole to end.</summary>
    private async Task<bool> AskToStopAsync(ConsoleRunner real, string action)
    {
        if (_asking)
        {
            return false;
        }

        _asking = true;
        try
        {
            string command = real.LiveRequest?.Args.FirstOrDefault() ?? "job";
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                Title = $"Stop the real {command}?",
                Content = new TextBlock
                {
                    Text = $"A real {command} is still running in the console. It may be removing files or running an app's own uninstaller right now. " +
                           $"Stopping ends the job and everything it started at once, which can leave that work half done.",
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = action == "leave" ? "Stop it and leave" : "Stop it and close",
                CloseButtonText = "Keep it running",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return false;
            }

            real.Stop();
            return await real.WaitIdleAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Another dialog is open (only one ContentDialog at a time): keep the run.
            return false;
        }
        finally
        {
            _asking = false;
        }
    }
}
