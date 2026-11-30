using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Stillroot.Core;
using Stillroot.Core.Parsing;

namespace Stillroot.App.Pages;

/// <summary>Disk explorer on bin\analyze.exe --json: the overview first, then any folder (MO_ANALYZE_PATH).</summary>
public sealed partial class AnalyzePage : Page
{
    private readonly List<(string Label, string? Path)> _trail = [("Overview", null)];
    private readonly ObservableCollection<string> _crumbs = ["Overview"];
    private CancellationTokenSource? _scan;
    private bool _loaded;

    public AnalyzePage()
    {
        InitializeComponent();
        Crumbs.ItemsSource = _crumbs;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!_loaded && AppServices.EngineOk)
        {
            _loaded = true;
            _ = ScanAsync();
        }
    }

    private string? CurrentPath => _trail[^1].Path;

    private async Task ScanAsync()
    {
        _scan?.Cancel();
        var scan = new CancellationTokenSource();
        _scan = scan;
        Info.IsOpen = false;
        Busy.IsActive = true;
        CancelButton.IsEnabled = true;
        RefreshButton.IsEnabled = false;
        UpButton.IsEnabled = _trail.Count > 1;
        SummaryText.Text = CurrentPath is null ? "Scanning drives and common folders..." : $"Scanning {CurrentPath}...";

        Outcome<AnalyzeResult> outcome = await AppServices.Mole.AnalyzeAsync(CurrentPath, scan.Token);
        if (!ReferenceEquals(scan, _scan))
        {
            return; // a newer scan replaced this one
        }

        Busy.IsActive = false;
        CancelButton.IsEnabled = false;
        RefreshButton.IsEnabled = true;
        if (!outcome.Ok)
        {
            SummaryText.Text = outcome.Canceled ? "Scan stopped." : "The scan did not finish.";
            if (!outcome.Canceled)
            {
                Info.Title = "Analyze failed";
                Info.Message = outcome.Error;
                Info.IsOpen = true;
            }

            return;
        }

        Show(outcome.Value!);
    }

    private void Show(AnalyzeResult result)
    {
        IReadOnlyList<AnalyzeEntry> entries = result.Entries;
        long total = result.Overview ? entries.Where(e => e.Path.Length <= 3).Sum(e => e.Size) : result.TotalSize;
        string files = result.TotalFiles is { } count ? $"  \u00b7  {Format.Count((int)Math.Min(count, int.MaxValue), "file")}" : string.Empty;
        string scan = result.ScanStatus is "partial" ? "  \u00b7  partial scan (some folders were not readable)" : string.Empty;
        SummaryText.Text = $"{Format.Count(entries.Count, "item")}  \u00b7  {Format.Bytes(result.Overview ? total : result.TotalSize)}{files}{scan}";

        ChartTitle.Text = result.Overview ? "Largest places" : "Size breakdown";
        if (result.Overview)
        {
            DrawBars(entries);
        }
        else
        {
            DrawDonut(entries, Math.Max(result.TotalSize, 1));
        }

        long largest = Math.Max(1, entries.Count == 0 ? 1 : entries.Max(e => e.Size));
        EntriesList.Items.Clear();
        for (int i = 0; i < entries.Count; i++)
        {
            EntriesList.Items.Add(BuildRow(entries[i], (double)entries[i].Size / largest, i));
        }

        if (entries.Count == 0)
        {
            EntriesList.Items.Add(new ListViewItem { Content = Ui.Text("This folder is empty.", foreground: Theme.Muted), IsEnabled = false });
        }

        Motion.Reveal(EntriesList);
        Motion.Reveal(ChartHost);
    }

    private ListViewItem BuildRow(AnalyzeEntry entry, double fraction, int index)
    {
        // [icon] [name / path / bar] [size and actions]: the middle column takes the room that is left.
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 2, Padding = new Thickness(4, 8, 4, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string glyph = entry.Insight ? "\uE9F9" : entry.Path.Length <= 3 ? "\uEDA2" : entry.IsDirectory ? "\uE8B7" : "\uE7C3";
        FontIcon icon = Ui.Icon(glyph, 18, entry.Insight ? Theme.Caution : null);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        Grid.SetRowSpan(icon, 3);
        grid.Children.Add(icon);

        TextBlock name = Ui.Text(entry.Name + (entry.Insight ? "  (cache)" : string.Empty));
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);
        TextBlock path = Ui.Text(entry.Path, "CaptionTextBlockStyle", Theme.Muted);
        ToolTipService.SetToolTip(path, entry.Path);
        Grid.SetColumn(path, 1);
        Grid.SetRow(path, 1);
        grid.Children.Add(path);
        var meter = new Meter(4, new SolidColorBrush(Theme.Palette[index % Theme.Palette.Length]));
        meter.Root.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetColumn(meter.Root, 1);
        Grid.SetRow(meter.Root, 2);
        grid.Children.Add(meter.Root);
        meter.Set(fraction);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        TextBlock sizeText = Ui.Text(Format.Bytes(entry.Size), "BodyStrongTextBlockStyle");
        sizeText.MinWidth = 72;
        sizeText.TextAlignment = TextAlignment.Right;
        sizeText.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(sizeText);
        if (entry.IsDirectory)
        {
            var open = new Button { Content = Ui.Icon("\uE76C", 12) }.Id("AnalyzeOpen_" + index, "Open " + entry.Name);
            ToolTipService.SetToolTip(open, "Open");
            open.Click += (_, _) => Drill(entry);
            actions.Children.Add(open);
        }

        var reveal = new Button { Content = Ui.Icon("\uEC50", 12) }.Id("AnalyzeReveal_" + index, "Reveal " + entry.Name + " in Explorer");
        ToolTipService.SetToolTip(reveal, "Reveal in Explorer");
        reveal.Click += (_, _) =>
        {
            if (Ui.RevealInExplorer(entry.Path) is { } problem)
            {
                Info.Severity = InfoBarSeverity.Warning;
                Info.Title = "Cannot reveal " + entry.Name;
                Info.Message = problem;
                Info.IsOpen = true;
            }
        };
        actions.Children.Add(reveal);
        Grid.SetColumn(actions, 2);
        Grid.SetRowSpan(actions, 3);
        grid.Children.Add(actions);

        return new ListViewItem { Content = grid, Tag = entry, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    }

    private void DrawBars(IReadOnlyList<AnalyzeEntry> entries)
    {
        ChartHost.Children.Clear();
        LegendHost.Children.Clear();
        var top = entries.OrderByDescending(e => e.Size).Take(8).ToList();
        long largest = Math.Max(1, top.Count == 0 ? 1 : top[0].Size);
        var stack = new StackPanel { Spacing = 8 };
        for (int i = 0; i < top.Count; i++)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(Ui.Text(top[i].Name, "CaptionTextBlockStyle"));
            var bar = new Meter(10, new SolidColorBrush(Theme.Palette[i % Theme.Palette.Length]));
            Grid.SetColumn(bar.Root, 1);
            row.Children.Add(bar.Root);
            ToolTipService.SetToolTip(row, $"{top[i].Name}: {Format.Bytes(top[i].Size)}");
            stack.Children.Add(row);
            bar.Set((double)top[i].Size / largest);
        }

        ChartHost.Children.Add(stack);
        LegendHost.Children.Add(Ui.Text("Places overlap (a drive holds its folders), so bars compare sizes instead of adding up.", "CaptionTextBlockStyle", Theme.Muted, wrap: true));
    }

    /// <summary>A donut of the largest children, drawn with Path arcs; the rest go to "Other".</summary>
    private void DrawDonut(IReadOnlyList<AnalyzeEntry> entries, long total)
    {
        ChartHost.Children.Clear();
        LegendHost.Children.Clear();
        var slices = entries.OrderByDescending(e => e.Size).Take(7).Select(e => (e.Name, e.Size)).ToList();
        long rest = total - slices.Sum(s => s.Size);
        if (rest > total / 200)
        {
            slices.Add(("Other", rest));
        }

        const double size = 200;
        const double outer = 96;
        const double inner = 62;
        var canvas = new Canvas { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        double start = 0;
        for (int i = 0; i < slices.Count; i++)
        {
            double sweep = Math.Max(0, (double)slices[i].Size / total) * 360;
            if (sweep <= 0.2)
            {
                continue;
            }

            var brush = new SolidColorBrush(Theme.Palette[i % Theme.Palette.Length]);
            Microsoft.UI.Xaml.Shapes.Path slice = Slice(size / 2, outer, inner, start, Math.Min(sweep, 359.99), brush);
            ToolTipService.SetToolTip(slice, $"{slices[i].Name}: {Format.Bytes(slices[i].Size)} ({(double)slices[i].Size / total:P0})");
            canvas.Children.Add(slice);
            start += sweep;

            var legend = new Grid { ColumnSpacing = 8 };
            legend.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            legend.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            legend.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            legend.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
            TextBlock name = Ui.Text(slices[i].Name, "CaptionTextBlockStyle");
            Grid.SetColumn(name, 1);
            legend.Children.Add(name);
            TextBlock amount = Ui.Text(Format.Bytes(slices[i].Size), "CaptionTextBlockStyle", Theme.Muted);
            Grid.SetColumn(amount, 2);
            legend.Children.Add(amount);
            LegendHost.Children.Add(legend);
        }

        var center = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        TextBlock totalText = Ui.Text(Format.Bytes(total), "SubtitleTextBlockStyle");
        totalText.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(totalText);
        var host = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };
        host.Children.Add(canvas);
        host.Children.Add(center);
        ChartHost.Children.Add(host);
    }

    private static Microsoft.UI.Xaml.Shapes.Path Slice(double c, double outer, double inner, double startDegrees, double sweepDegrees, Brush fill)
    {
        static Windows.Foundation.Point At(double c, double r, double degrees)
        {
            double radians = (degrees - 90) * Math.PI / 180;
            return new Windows.Foundation.Point(c + (r * Math.Cos(radians)), c + (r * Math.Sin(radians)));
        }

        double end = startDegrees + sweepDegrees;
        bool large = sweepDegrees > 180;
        var figure = new PathFigure { StartPoint = At(c, outer, startDegrees), IsClosed = true, IsFilled = true };
        figure.Segments.Add(new ArcSegment { Point = At(c, outer, end), Size = new Windows.Foundation.Size(outer, outer), IsLargeArc = large, SweepDirection = SweepDirection.Clockwise });
        figure.Segments.Add(new LineSegment { Point = At(c, inner, end) });
        figure.Segments.Add(new ArcSegment { Point = At(c, inner, startDegrees), Size = new Windows.Foundation.Size(inner, inner), IsLargeArc = large, SweepDirection = SweepDirection.Counterclockwise });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Fill = fill, Stroke = Theme.Brush("CardBackgroundFillColorDefaultBrush"), StrokeThickness = 1.5 };
    }

    private void Drill(AnalyzeEntry entry)
    {
        if (!entry.IsDirectory || Busy.IsActive)
        {
            return;
        }

        string label = _trail.Count == 1 ? entry.Name : System.IO.Path.GetFileName(entry.Path.TrimEnd('\\'));
        _trail.Add((label.Length > 0 ? label : entry.Path, entry.Path));
        _crumbs.Add(_trail[^1].Label);
        _ = ScanAsync();
    }

    private void OnEntryClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ListViewItem { Tag: AnalyzeEntry entry })
        {
            Drill(entry);
        }
        else if (e.ClickedItem is FrameworkElement { Parent: ListViewItem { Tag: AnalyzeEntry parentEntry } })
        {
            Drill(parentEntry);
        }
    }

    private void OnCrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index < _trail.Count - 1)
        {
            TrimTrail(args.Index + 1);
            _ = ScanAsync();
        }
    }

    private void OnUp(object sender, RoutedEventArgs e)
    {
        if (_trail.Count > 1)
        {
            TrimTrail(_trail.Count - 1);
            _ = ScanAsync();
        }
    }

    private void TrimTrail(int count)
    {
        while (_trail.Count > count)
        {
            _trail.RemoveAt(_trail.Count - 1);
            _crumbs.RemoveAt(_crumbs.Count - 1);
        }
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => _ = ScanAsync();

    private void OnCancel(object sender, RoutedEventArgs e) => _scan?.Cancel();
}
