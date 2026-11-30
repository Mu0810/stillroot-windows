using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stillroot.Core;
using Stillroot.Core.Parsing;
using Stillroot.Core.Policy;

namespace Stillroot.App.Pages;

/// <summary>
/// mo clean --dry-run [--game-media] [--gpu-shaders], then (after a confirm dialog that lists every row and
/// the total) the real piped mo clean with the same options. Mole cleans the whole previewed set: it takes
/// no target and asks nothing when piped (r3-review #1).
/// </summary>
public sealed partial class CleanPage : Page
{
    private CancellationTokenSource? _run;
    private TextReport? _preview;
    private CleanOptions? _previewOptions;

    public CleanPage()
    {
        InitializeComponent();
    }

    private CleanOptions Options => new(GameMediaToggle.IsOn, GpuShadersToggle.IsOn);

    private void OnOptionsChanged(object sender, RoutedEventArgs e)
    {
        bool matches = _preview is not null && _previewOptions == Options;
        RunButton.IsEnabled = matches && CanRun(_preview!) && _run is null;
        if (_preview is not null && !matches)
        {
            ShowInfo(InfoBarSeverity.Informational, "Options changed", "Preview again: a clean runs only what its preview showed.");
        }
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        CleanOptions options = Options;
        Outcome<TextReport>? outcome = await RunAsync("Previewing: the cleanup engine walks every cache it knows; this takes about a minute...", (onLine, token) =>
            AppServices.Mole.CleanPreviewAsync(options, onLine, token));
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
        _previewOptions = options;
        Show(_preview, "Preview (dry run, nothing removed)");
        RunButton.IsEnabled = CanRun(_preview);
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_preview?.Summary is not { } summary || _previewOptions != Options)
        {
            return;
        }

        string total = $"Total: {summary.SpaceText ?? "unknown size"} in {Format.Count(summary.Items ?? _preview.AllItems.Count(i => i.Dry), "item")}";
        if (summary.DetailedListPath is { } listPath && CleanList.Read(listPath) is { Count: > 0 } groups)
        {
            total += $"\nThe detailed list names {Format.Count(groups.Sum(g => g.Paths.Count), "path")}: {listPath}";
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Clean these items?",
            Content = ReportRenderer.ConfirmList(_preview, total,
                "Stillroot removes the whole set below in one run and does not ask again. The list can change a little if apps write new files in the meantime."),
            PrimaryButtonText = "Clean now",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        CleanOptions options = _previewOptions;
        Outcome<TextReport>? outcome = await RunAsync("Cleaning...", (onLine, token) =>
            AppServices.Mole.CleanRunAsync(options, userConfirmed: true, onLine, token));
        if (outcome is null)
        {
            return;
        }

        _preview = null;
        RunButton.IsEnabled = false;
        if (outcome.Refused)
        {
            SummaryHeading.Text = "Not cleaned";
            SummaryText.Text = AppServices.SafeMode ? "Safe mode refused the real clean." : "The real clean was refused.";
            SummaryDetail.Text = outcome.SafeModeLine ?? outcome.Error ?? " ";
            ReportHost.Children.Clear();
            ShowInfo(InfoBarSeverity.Warning, AppServices.SafeMode ? "Safe mode: nothing was removed" : "Refused",
                outcome.SafeModeLine ?? outcome.Error, "CleanSafeModeLine");
            return;
        }

        if (outcome.Value is { } report)
        {
            Show(report, "Clean result");
        }

        if (outcome.Ok)
        {
            ShowInfo(InfoBarSeverity.Success, "Clean finished", outcome.Value!.Headline);
        }
        else
        {
            ShowInfo(InfoBarSeverity.Error, "The clean did not finish", outcome.Error);
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _run?.Cancel();

    private static bool CanRun(TextReport preview) => (preview.Summary?.SpaceBytes ?? 0) > 0 || preview.AllItems.Any(i => i.Dry);

    private void Show(TextReport report, string heading)
    {
        SummaryHeading.Text = heading;
        SummaryText.Text = report.Headline;
        SummaryDetail.Text = string.Join("   ", new[]
        {
            report.Summary?.FreeSpace is { } free ? "Free space: " + free : null,
            report.Summary?.DetailedListPath is { } list ? "File list: " + list : null,
        }.Where(s => s is not null));
        ReportRenderer.Render(report, ReportHost);
    }

    private void ShowInfo(InfoBarSeverity severity, string title, string? message, string automationId = "CleanInfo")
    {
        Info.Severity = severity;
        Info.Title = title;
        Info.Message = message ?? string.Empty;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(Info, automationId);
        Info.IsOpen = true;
    }

    /// <summary>Runs one engine job with live progress; null when another job is already running.</summary>
    private async Task<Outcome<TextReport>?> RunAsync(string busyText, Func<Action<string>, CancellationToken, Task<Outcome<TextReport>>> start)
    {
        if (_run is not null)
        {
            return null;
        }

        var run = new CancellationTokenSource();
        _run = run;
        var live = new TextReportParser();
        int rows = 0;
        Info.IsOpen = false;
        PreviewButton.IsEnabled = false;
        RunButton.IsEnabled = false;
        GameMediaToggle.IsEnabled = false;
        GpuShadersToggle.IsEnabled = false;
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
                int count = live.Report.AllItems.Count();
                if (count != rows || live.CurrentSection is not null)
                {
                    rows = count;
                    ProgressText.Text = $"{live.CurrentSection ?? "Starting"}  \u00b7  {Format.Count(rows, "row")} so far";
                }
            }), run.Token);
        }
        finally
        {
            _run = null;
            run.Dispose();
            ProgressPanel.Visibility = Visibility.Collapsed;
            PreviewButton.IsEnabled = true;
            GameMediaToggle.IsEnabled = true;
            GpuShadersToggle.IsEnabled = true;
            CancelButton.IsEnabled = false;
        }
    }
}
