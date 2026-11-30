using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Stillroot.Core;
using Stillroot.Core.History;

namespace Stillroot.App.Pages;

/// <summary>A timeline of real runs from operations.log and operations.log.old (UTF-8), newest first.</summary>
public sealed partial class HistoryPage : Page
{
    private const int MaxRecordsShown = 200;

    public HistoryPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = LoadAsync();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = LoadAsync();

    private async Task LoadAsync()
    {
        string folder = OperationsLog.DefaultFolder;
        Info.IsOpen = false;
        HistoryTimeline timeline;
        try
        {
            timeline = await Task.Run(() => OperationsLog.Read(folder));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryText.Text = "The operation log could not be read.";
            Info.Title = "History";
            Info.Message = ex.Message;
            Info.IsOpen = true;
            return;
        }

        SummaryText.Text = $"{Format.Count(timeline.Sessions.Count, "session")}  \u00b7  {Format.Count(timeline.OperationCount, "operation")}";
        SourceText.Text = timeline.FilesRead.Count == 0
            ? $"No log yet in {folder}"
            : "From " + string.Join(" and ", timeline.FilesRead.Select(System.IO.Path.GetFileName)) + " in " + folder;
        EmptyCard.Visibility = timeline.Sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        TimelineHost.Children.Clear();
        OperationSession[] sessions = timeline.NewestFirst.ToArray();
        for (int i = 0; i < sessions.Length; i++)
        {
            TimelineHost.Children.Add(BuildSession(sessions[i], i == sessions.Length - 1));
        }

        Motion.Reveal(TimelineHost);
    }

    private static UIElement BuildSession(OperationSession session, bool last)
    {
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // The rail: a dot per session and a line down to the next one.
        var rail = new Grid();
        if (!last)
        {
            rail.Children.Add(new Rectangle { Width = 2, Fill = Theme.Brush("DividerStrokeColorDefaultBrush"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) });
        }

        bool failed = session.Count("failed") > 0;
        rail.Children.Add(new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = failed ? Theme.Caution : Theme.Accent,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 16, 0, 0),
        });
        grid.Children.Add(rail);

        var header = new StackPanel { Spacing = 2 };
        string when = session.StartedAt?.ToString("f", CultureInfo.CurrentCulture) ?? session.StartedAtText;
        header.Children.Add(Ui.Text($"{Title(session.Command)}  \u00b7  {when}", "BodyStrongTextBlockStyle"));
        header.Children.Add(Ui.Text($"{Format.Count(session.Records.Count, "item")}: {session.ActionSummary}", "CaptionTextBlockStyle", Theme.Muted));

        var records = new StackPanel { Spacing = 6 };
        foreach (OperationRecord record in session.Records.Take(MaxRecordsShown))
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Ui.Text(record.Timestamp?.ToString("T", CultureInfo.CurrentCulture) ?? record.TimestampText, "CaptionTextBlockStyle", Theme.Muted));
            TextBlock action = Ui.Text(record.Action, "CaptionTextBlockStyle", record.Action == "failed" ? Theme.Critical : null);
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
            TextBlock path = Ui.Text(record.Path, "CaptionTextBlockStyle");
            path.IsTextSelectionEnabled = true;
            ToolTipService.SetToolTip(path, record.Path);
            Grid.SetColumn(path, 2);
            row.Children.Add(path);
            TextBlock detail = Ui.Text(record.Detail, "CaptionTextBlockStyle", Theme.Muted);
            Grid.SetColumn(detail, 3);
            row.Children.Add(detail);
            records.Children.Add(row);
        }

        if (session.Records.Count > MaxRecordsShown)
        {
            records.Children.Add(Ui.Text($"...and {session.Records.Count - MaxRecordsShown} more in the log file.", "CaptionTextBlockStyle", Theme.Muted));
        }

        var expander = new Expander
        {
            Header = header,
            Content = records,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 6, 0, 6),
        };
        Grid.SetColumn(expander, 1);
        grid.Children.Add(expander);
        return grid;
    }

    private static string Title(string command) =>
        command.Length == 0 ? "Run" : char.ToUpperInvariant(command[0]) + command[1..];
}
