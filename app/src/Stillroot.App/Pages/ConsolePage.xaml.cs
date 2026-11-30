using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stillroot.Core.Policy;
using Stillroot.Core.Runners;

namespace Stillroot.App.Pages;

/// <summary>
/// The three picker jobs as console dry runs (mo uninstall|purge|installer --dry-run): Mole's real picker, nothing
/// removed. The page offers nothing else; a real run starts from its own page after the preview and the confirm
/// dialog. Leaving the page stops a dry run that is still open (r4-review #4 allows it for dry runs).
/// </summary>
public sealed partial class ConsolePage : Page
{
    private readonly ConsoleRunner _runner;
    private readonly ConsolePanel _panel;

    public ConsolePage()
    {
        InitializeComponent();
        _runner = new ConsoleRunner(AppServices.Layout, AppServices.Policy, () => _panel!.View);
        _panel = new ConsolePanel(_runner, "Console");
        PanelHost.Child = _panel;
        _runner.Ended += _ => SetButtons(true);
    }

    private void OnUninstall(object sender, RoutedEventArgs e) => _ = RunAsync("uninstall");

    private void OnPurge(object sender, RoutedEventArgs e) => _ = RunAsync("purge");

    private void OnInstaller(object sender, RoutedEventArgs e) => _ = RunAsync("installer");

    private void SetButtons(bool enabled)
    {
        UninstallButton.IsEnabled = enabled;
        PurgeButton.IsEnabled = enabled;
        InstallerButton.IsEnabled = enabled;
    }

    private async Task RunAsync(string command)
    {
        if (_runner.IsBusy || !AppServices.EngineOk)
        {
            return;
        }

        Info.IsOpen = false;
        SetButtons(false);
        try
        {
            EngineRun run = await _runner.RunAsync(MoleCommands.Picker(command, dryRun: true), CancellationToken.None);
            if (run.Refused)
            {
                Info.Severity = InfoBarSeverity.Warning;
                Info.Title = "Not started";
                Info.Message = run.Decision.SafeModeLogLine ?? run.Describe();
                Info.IsOpen = true;
            }
            else if (run.Process?.StartError is { } problem && run.Process.Canceled == false)
            {
                Info.Severity = InfoBarSeverity.Error;
                Info.Title = "The console could not start the cleanup job";
                Info.Message = problem;
                Info.IsOpen = true;
            }
        }
        finally
        {
            SetButtons(true);
        }
    }
}
