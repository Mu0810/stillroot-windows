using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Stillroot.Core;
using Stillroot.Core.Parsing;

namespace Stillroot.App.Pages;

/// <summary>Live status from bin\status.exe --watch --interval=1s, one snapshot a second.</summary>
public sealed partial class DashboardPage : Page
{
    private readonly Ring _ring = new(150, 12);
    private readonly Meter _cpu = new(8);
    private readonly Meter _memory = new(8);
    private readonly List<Meter> _cores = [];
    private readonly Dictionary<string, (Meter Meter, TextBlock Text)> _disks = [];
    private readonly List<double> _traffic = [];
    private StatusWatch? _watch;
    private double _score;
    private double _cpuShown;
    private double _memoryShown;

    public DashboardPage()
    {
        InitializeComponent();
        HealthHost.Children.Insert(0, _ring.Root);
        CpuMeterHost.Children.Add(_cpu.Root);
        MemoryMeterHost.Children.Add(_memory.Root);
        Sparkline.SizeChanged += (_, _) => DrawSparkline();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        StartWatch();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        StopWatch();
    }

    private void StartWatch()
    {
        StopWatch();
        if (!AppServices.EngineOk)
        {
            return;
        }

        _watch = AppServices.Mole.WatchStatus(1);
        _watch.Snapshot += snapshot => DispatcherQueue.TryEnqueue(() => Apply(snapshot));
        _watch.Ended += reason => DispatcherQueue.TryEnqueue(() =>
        {
            StreamInfo.Title = "Live status stopped";
            StreamInfo.Message = reason + " Open the Dashboard again to restart it.";
            StreamInfo.IsOpen = true;
        });
        _watch.Start();
    }

    private void StopWatch()
    {
        _watch?.Dispose(); // cancels the stream: the job object kills status.exe
        _watch = null;
    }

    private void Apply(StatusSnapshot s)
    {
        if (_watch is null)
        {
            return;
        }

        StreamInfo.IsOpen = false;
        HostText.Text = string.Join("  \u00b7  ", new[]
        {
            s.Host,
            s.OsVersion.Length > 0 ? s.OsVersion : s.Platform,
            s.Uptime.Length > 0 ? "up " + s.Uptime : string.Empty,
            s.ProcessCount > 0 ? Format.Count(s.ProcessCount, "process", "processes") : string.Empty,
        }.Where(p => p.Length > 0));

        Brush tone = s.HealthScore >= 80 ? Theme.Success : s.HealthScore >= 50 ? Theme.Caution : Theme.Critical;
        _ring.Set(s.HealthScore / 100.0, tone);
        Motion.Animate(HealthScoreValue, _score, s.HealthScore, v =>
        {
            _score = v;
            HealthScoreValue.Text = Math.Round(v).ToString(CultureInfo.CurrentCulture);
        });
        HealthMessageText.Text = s.HealthMessage.Length > 0 ? s.HealthMessage : " ";

        Motion.Animate(CpuValue, _cpuShown, s.CpuUsage, v =>
        {
            _cpuShown = v;
            CpuValue.Text = Format.Percent(v);
        });
        _cpu.Set(s.CpuUsage / 100);
        CpuDetail.Text = $"{(s.CpuModel.Length > 0 ? s.CpuModel + "  \u00b7  " : string.Empty)}{s.CoreCount} cores, {s.LogicalCpu} threads";
        ApplyCores(s.PerCore);

        Motion.Animate(MemoryValue, _memoryShown, s.MemoryUsedPercent, v =>
        {
            _memoryShown = v;
            MemoryValue.Text = Format.Percent(v);
        });
        _memory.Set(s.MemoryUsedPercent / 100);
        MemoryDetail.Text = $"{Format.Bytes(s.MemoryUsed)} used of {Format.Bytes(s.MemoryTotal)}, {Format.Bytes(s.MemoryAvailable)} free";
        SwapDetail.Text = s.SwapTotal > 0 ? $"Page file: {Format.Bytes(s.SwapUsed)} of {Format.Bytes(s.SwapTotal)}" : " ";

        ApplyDisks(s.Disks);
        DiskIoText.Text = $"Read {Format.Rate(s.DiskReadRate)}  \u00b7  Write {Format.Rate(s.DiskWriteRate)}";

        double rx = s.Network.Sum(n => n.RxMBs);
        double tx = s.Network.Sum(n => n.TxMBs);
        RxValue.Text = Format.Rate(rx);
        TxValue.Text = Format.Rate(tx);
        NetworkDetail.Text = string.Join(", ", s.Network.Select(n => n.Name).Where(n => n.Length > 0));
        _traffic.Add(rx + tx);
        if (_traffic.Count > 60)
        {
            _traffic.RemoveAt(0);
        }

        DrawSparkline();
        ApplyProcesses(s.TopProcesses);
    }

    private void ApplyCores(IReadOnlyList<double> perCore)
    {
        if (_cores.Count != perCore.Count)
        {
            CoresHost.Children.Clear();
            _cores.Clear();
            for (int i = 0; i < perCore.Count; i++)
            {
                var meter = new Meter(4, Theme.Brush("AccentFillColorSecondaryBrush", "AccentFillColorDefaultBrush"));
                _cores.Add(meter);
                CoresHost.Children.Add(meter.Root);
            }
        }

        for (int i = 0; i < perCore.Count; i++)
        {
            _cores[i].Set(perCore[i] / 100);
        }
    }

    private void ApplyDisks(IReadOnlyList<DiskStatus> disks)
    {
        string key = string.Join("|", disks.Select(d => d.Mount));
        if (!string.Equals((string?)DisksHost.Tag, key, StringComparison.Ordinal))
        {
            DisksHost.Children.Clear();
            _disks.Clear();
            foreach (DiskStatus disk in disks)
            {
                var meter = new Meter(8);
                var detail = Ui.Text(string.Empty, "CaptionTextBlockStyle", Theme.Muted);
                var row = new StackPanel { Spacing = 4 };
                var title = new Grid();
                title.Children.Add(Ui.Text(disk.Mount + (disk.External ? "  (external)" : string.Empty), "BodyStrongTextBlockStyle"));
                row.Children.Add(title);
                row.Children.Add(meter.Root);
                row.Children.Add(detail);
                DisksHost.Children.Add(row);
                _disks[disk.Mount] = (meter, detail);
            }

            DisksHost.Tag = key;
        }

        foreach (DiskStatus disk in disks)
        {
            (Meter meter, TextBlock text) = _disks[disk.Mount];
            meter.Set(disk.UsedPercent / 100, disk.UsedPercent >= 90 ? Theme.Critical : Theme.Accent);
            text.Text = $"{Format.Bytes(disk.Used)} used of {Format.Bytes(disk.Total)} ({Format.Percent(disk.UsedPercent)}) \u00b7 {disk.FileSystem}";
        }
    }

    private void ApplyProcesses(IReadOnlyList<ProcessStatus> processes)
    {
        ProcessesHost.Children.Clear();
        foreach (ProcessStatus process in processes.Take(5))
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.Children.Add(Ui.Text(process.Name));
            TextBlock cpu = Ui.Text(Format.Percent(process.Cpu), foreground: Theme.Muted);
            Grid.SetColumn(cpu, 1);
            row.Children.Add(cpu);
            TextBlock memory = Ui.Text(Format.Bytes(process.MemoryBytes), foreground: Theme.Muted);
            memory.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(memory, 2);
            row.Children.Add(memory);
            ProcessesHost.Children.Add(row);
        }

        if (processes.Count == 0)
        {
            ProcessesHost.Children.Add(Ui.Text("No process data yet.", foreground: Theme.Muted));
        }
    }

    private void DrawSparkline()
    {
        Sparkline.Children.Clear();
        double width = Sparkline.ActualWidth;
        double height = Sparkline.Height;
        if (width <= 0 || _traffic.Count < 2)
        {
            return;
        }

        double max = Math.Max(_traffic.Max(), 0.05);
        var line = new Polyline { Stroke = Theme.Accent, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        var area = new Polygon { Fill = Theme.Accent, Opacity = 0.15 };
        double step = width / 59;
        double x0 = width - ((_traffic.Count - 1) * step);
        area.Points.Add(new Windows.Foundation.Point(x0, height));
        for (int i = 0; i < _traffic.Count; i++)
        {
            var point = new Windows.Foundation.Point(x0 + (i * step), height - 2 - ((_traffic[i] / max) * (height - 6)));
            line.Points.Add(point);
            area.Points.Add(point);
        }

        area.Points.Add(new Windows.Foundation.Point(width, height));
        Sparkline.Children.Add(area);
        Sparkline.Children.Add(line);
    }
}
