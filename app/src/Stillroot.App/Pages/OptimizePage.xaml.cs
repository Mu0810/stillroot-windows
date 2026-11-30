using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stillroot.Core;
using Stillroot.Core.Parsing;

namespace Stillroot.App.Pages;

/// <summary>mo optimize --dry-run, then (after the confirm dialog) the real piped mo optimize.</summary>
public sealed partial class OptimizePage : Page
{
    private CancellationTokenSource? _run;
    private TextReport? _preview;

    public OptimizePage()
    {
        InitializeComponent();
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        Outcome<TextReport>? outcome = await RunAsync("Previewing: health, disks, network and startup checks take about half a minute...",
            (onLine, token) => AppServices.Mole.OptimizePreviewAsync(onLine, token));
        if (outcome is null)
        {
            return;
        }

        if (!outcome.Ok)
        {
            _preview = null;
            SummaryHeading.Text = "Preview failed";
            SummaryText.Text = outcome.Canceled ? "Stopped." : "No preview";
            if (!outcome.Canceled)
            {
                ShowInfo(InfoBarSeverity.Error, "Preview failed", outcome.Error);
            }

            return;
        }

        _preview = outcome.Value!;
        SummaryHeading.Text = "Preview (dry run, nothing changed)";
        SummaryText.Text = _preview.Headline;
        ReportRenderer.Render(_preview, ReportHost);
        RunButton.IsEnabled = (_preview.Summary?.Optimizations ?? 0) > 0;
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_preview is null)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Run these optimizations?",
            Content = ReportRenderer.ConfirmList(_preview, _preview.Headline,
                "Stillroot runs every step below that it can do without administrator rights, in one go."),
            PrimaryButtonText = "Optimize now",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        Outcome<TextReport>? outcome = await RunAsync("Optimizing...", (onLine, token) =>
            AppServices.Mole.OptimizeRunAsync(userConfirmed: true, onLine, token));
        if (outcome is null)
        {
            return;
        }

        _preview = null;
        RunButton.IsEnabled = false;
        if (outcome.Refused)
        {
            SummaryHeading.Text = "Not run";
            SummaryText.Text = AppServices.SafeMode ? "Safe mode refused the real optimize." : "The real optimize was refused.";
            ShowInfo(InfoBarSeverity.Warning, AppServices.SafeMode ? "Safe mode: nothing was changed" : "Refused", outcome.SafeModeLine ?? outcome.Error);
            return;
        }

        if (outcome.Value is { } report)
        {
            SummaryHeading.Text = "Optimize result";
            SummaryText.Text = report.Headline;
            ReportRenderer.Render(report, ReportHost);
        }

        if (outcome.Ok)
        {
            ShowInfo(InfoBarSeverity.Success, "Optimize finished", outcome.Value!.Headline);
        }
        else
        {
            ShowInfo(InfoBarSeverity.Error, "Optimize did not finish", outcome.Error);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _run?.Cancel();

    private void ShowInfo(InfoBarSeverity severity, string title, string? message)
    {
        Info.Severity = severity;
        Info.Title = title;
        Info.Message = message ?? string.Empty;
        Info.IsOpen = true;
    }

    private async Task<Outcome<TextReport>?> RunAsync(string busyText, Func<Action<string>, CancellationToken, Task<Outcome<TextReport>>> start)
    {
        if (_run is not null)
        {
            return null;
        }

        var run = new CancellationTokenSource();
        _run = run;
        var live = new TextReportParser();
        Info.IsOpen = false;
        PreviewButton.IsEnabled = false;
        RunButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = busyText;
        SummaryHeading.Text = "Working";
        SummaryText.Text = busyText;
        try
        {
            return await start(line => DispatcherQueue.TryEnqueue(() =>
            {
                live.Add(line);
                if (live.CurrentSection is { } section)
                {
                    ProgressText.Text = "Checking: " + section;
                }
            }), run.Token);
        }
        finally
        {
            _run = null;
            run.Dispose();
            ProgressPanel.Visibility = Visibility.Collapsed;
            PreviewButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }
}
