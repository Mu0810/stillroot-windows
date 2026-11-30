using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stillroot.Console;
using Stillroot.Core;
using Stillroot.Core.Parsing;
using Stillroot.Core.Policy;
using Stillroot.Core.Runners;

namespace Stillroot.App.Pages;

/// <summary>Shared preview logic for pages whose real run needs Mole's picker (purge, installer).</summary>
internal sealed class PreviewRunner
{
    private readonly Button _preview;
    private readonly Button _cancel;
    private readonly ProgressBar _progress;
    private readonly InfoBar _info;
    private readonly TextBlock _heading;
    private readonly TextBlock _summary;
    private readonly Panel _host;
    private CancellationTokenSource? _run;

    public PreviewRunner(Button preview, Button cancel, ProgressBar progress, InfoBar info, TextBlock heading, TextBlock summary, Panel host)
    {
        (_preview, _cancel, _progress, _info, _heading, _summary, _host) = (preview, cancel, progress, info, heading, summary, host);
    }

    public bool IsBusy => _run is not null;

    public void Cancel() => _run?.Cancel();

    /// <summary>Runs the piped dry run and shows it; returns the report, or null when it failed or was stopped.</summary>
    public async Task<TextReport?> RunAsync(Func<CancellationToken, Task<Outcome<TextReport>>> start)
    {
        if (_run is not null)
        {
            return null;
        }

        var run = new CancellationTokenSource();
        _run = run;
        _info.IsOpen = false;
        _preview.IsEnabled = false;
        _cancel.IsEnabled = true;
        _progress.Visibility = Visibility.Visible;
        _heading.Text = "Working";
        _summary.Text = "Previewing...";
        try
        {
            Outcome<TextReport> outcome = await start(run.Token);
            if (!outcome.Ok)
            {
                _heading.Text = "Preview failed";
                _summary.Text = outcome.Canceled ? "Stopped." : "No preview";
                if (!outcome.Canceled)
                {
                    _info.Severity = InfoBarSeverity.Error;
                    _info.Title = "Preview failed";
                    _info.Message = outcome.Error ?? string.Empty;
                    _info.IsOpen = true;
                }

                return null;
            }

            TextReport report = outcome.Value!;
            _heading.Text = "Preview (dry run, nothing removed)";
            _summary.Text = report.Headline;
            ReportRenderer.Render(report, _host);
            return report;
        }
        finally
        {
            _run = null;
            run.Dispose();
            _progress.Visibility = Visibility.Collapsed;
            _preview.IsEnabled = true;
            _cancel.IsEnabled = false;
        }
    }
}

/// <summary>
/// A real uninstall, purge or installer run (r4-review #2): after the piped preview and the app's confirm dialog,
/// Mole's own picker and Mole's own y/N open in a console on the page, and the user picks and answers there. The
/// app never types into it. Safe mode refuses the start and shows the logged command, like the Clean page.
/// The console is made only when the policy allowed a start.
/// </summary>
internal sealed class PickerJob
{
    private readonly Page _page;
    private readonly string _command;
    private readonly string _prefix;
    private readonly Border _host;
    private readonly InfoBar _info;
    private readonly TextBlock _heading;
    private readonly TextBlock _summary;
    private readonly TextBlock _detail;
    private ConsolePanel? _panel;

    public PickerJob(Page page, string command, string automationPrefix, Border host, InfoBar info, TextBlock heading, TextBlock summary, TextBlock detail)
    {
        (_page, _command, _prefix, _host, _info, _heading, _summary, _detail) = (page, command, automationPrefix, host, info, heading, summary, detail);
        Runner = new ConsoleRunner(AppServices.Layout, AppServices.Policy, ShowConsole);
    }

    public ConsoleRunner Runner { get; }

    public bool IsBusy => Runner.IsBusy;

    /// <summary>The confirm dialog, then the real run in the console. True when Mole ran (the preview is stale now).</summary>
    public async Task<bool> ConfirmAndRunAsync(string title, UIElement content, Action<bool> busy)
    {
        if (Runner.IsBusy)
        {
            return false;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = _page.XamlRoot,
            Title = title,
            Content = content,
            PrimaryButtonText = "Open the picker",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return false;
        }

        busy(true);
        try
        {
            EngineRun run = await Runner.RunAsync(MoleCommands.Picker(_command, dryRun: false, userConfirmed: true), CancellationToken.None);
            if (run.Refused)
            {
                _heading.Text = "Not started";
                _summary.Text = AppServices.SafeMode ? $"Safe mode refused the real {_command}." : $"The real {_command} was refused.";
                _detail.Text = run.Decision.SafeModeLogLine ?? run.Describe();
                ShowInfo(InfoBarSeverity.Warning, AppServices.SafeMode ? "Safe mode: nothing was started" : "Refused", run.Decision.SafeModeLogLine ?? run.Describe());
                return false;
            }

            if (run.Process?.StartError is { } problem)
            {
                _heading.Text = "Not started";
                _summary.Text = run.Process.Canceled ? "Stopped before the job started." : "The console could not start the job.";
                _detail.Text = problem;
                if (!run.Process.Canceled)
                {
                    ShowInfo(InfoBarSeverity.Error, "The job did not start", problem);
                }

                return false;
            }

            _heading.Text = $"Real {_command} in the console";
            _summary.Text = run.Process?.Canceled == true
                ? "Stopped. Preview again to see what is left."
                : $"The job finished (exit code {run.Process?.ExitCode}). Preview again to see what is left.";
            _detail.Text = _panel?.StateText ?? " ";
            return true;
        }
        finally
        {
            busy(false);
        }
    }

    private ConsoleView ShowConsole()
    {
        _panel ??= new ConsolePanel(Runner, _prefix + "Console");
        _host.Child ??= _panel;
        _host.Visibility = Visibility.Visible;
        return _panel.View;
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string message)
    {
        _info.Severity = severity;
        _info.Title = title;
        _info.Message = message;
        _info.IsOpen = true;
    }
}

/// <summary>The confirm dialog body for a picker job: the preview rows, then what happens in the console.</summary>
internal static class PickerConfirm
{
    public const string HowItRuns =
        "The picker opens in the console on this page. Choose there with the arrow keys and Space, press Enter, " +
        "then answer its Continue? (y/N) yourself. Stillroot never types for you. Stop ends the job at once; " +
        "leaving the page or closing Stillroot while it runs asks first.";

    public static UIElement For(TextReport preview) =>
        ReportRenderer.ConfirmList(preview, preview.Headline,
            HowItRuns + (preview.AllItems.Any(i => i.Dry) ? string.Empty : " The preview found nothing, so the picker will probably offer nothing either."));
}

public sealed partial class PurgePage : Page
{
    private readonly PreviewRunner _runner;
    private readonly PickerJob _job;
    private TextReport? _preview;

    public PurgePage()
    {
        InitializeComponent();
        _runner = new PreviewRunner(PreviewButton, CancelButton, Progress, Info, SummaryHeading, SummaryText, ReportHost);
        _job = new PickerJob(this, "purge", "Purge", ConsoleHost, Info, SummaryHeading, SummaryText, SummaryDetail);
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (_job.IsBusy)
        {
            return;
        }

        RunButton.IsEnabled = false;
        SummaryDetail.Text = " ";
        _preview = await _runner.RunAsync(token => AppServices.Mole.PurgePreviewAsync(null, token));
        RunButton.IsEnabled = _preview is not null;
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_preview is not { } preview || _runner.IsBusy)
        {
            return;
        }

        bool ran = await _job.ConfirmAndRunAsync("Purge with the picker?", PickerConfirm.For(preview), busy =>
        {
            PreviewButton.IsEnabled = !busy;
            RunButton.IsEnabled = !busy;
        });
        if (ran)
        {
            _preview = null;
            RunButton.IsEnabled = false;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _runner.Cancel();
}

public sealed partial class InstallerPage : Page
{
    private readonly PreviewRunner _runner;
    private readonly PickerJob _job;
    private TextReport? _preview;

    public InstallerPage()
    {
        InitializeComponent();
        _runner = new PreviewRunner(PreviewButton, CancelButton, Progress, Info, SummaryHeading, SummaryText, ReportHost);
        _job = new PickerJob(this, "installer", "Installer", ConsoleHost, Info, SummaryHeading, SummaryText, SummaryDetail);
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        if (_job.IsBusy)
        {
            return;
        }

        RunButton.IsEnabled = false;
        SummaryDetail.Text = " ";
        _preview = await _runner.RunAsync(token => AppServices.Mole.InstallerPreviewAsync(null, token));
        RunButton.IsEnabled = _preview is not null;
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_preview is not { } preview || _runner.IsBusy)
        {
            return;
        }

        bool ran = await _job.ConfirmAndRunAsync("Remove installers with the picker?", PickerConfirm.For(preview), busy =>
        {
            PreviewButton.IsEnabled = !busy;
            RunButton.IsEnabled = !busy;
        });
        if (ran)
        {
            _preview = null;
            RunButton.IsEnabled = false;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _runner.Cancel();
}
