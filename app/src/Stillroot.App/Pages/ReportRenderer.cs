using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Stillroot.Core;
using Stillroot.Core.Parsing;

namespace Stillroot.App.Pages;

/// <summary>Turns a parsed clean, optimize, purge or installer report into cards.</summary>
public static class ReportRenderer
{
    public static void Render(TextReport report, Panel host)
    {
        host.Children.Clear();
        if (report.SystemLine is not null)
        {
            host.Children.Add(Ui.Text(report.SystemLine, "CaptionTextBlockStyle", Theme.Muted, wrap: true));
        }

        foreach (ReportItem note in report.Notes.Where(n => n.Tone is not LineTone.Muted && !n.Dry))
        {
            host.Children.Add(Row(note));
        }

        if (report.Listed.Count > 0)
        {
            var list = new StackPanel { Spacing = 8 };
            list.Children.Add(Ui.Text(report.ListHeading ?? "Found", "BodyStrongTextBlockStyle"));
            foreach (ListedEntry entry in report.Listed)
            {
                list.Children.Add(Pair(entry.Name, entry.SizeText, bold: true));
                foreach (ListedEntry child in entry.Children)
                {
                    var childRow = Pair(child.Name, child.SizeText, bold: false);
                    childRow.Margin = new Thickness(20, 0, 0, 0);
                    list.Children.Add(childRow);
                }
            }

            host.Children.Add(Ui.Card(list));
        }

        foreach (ReportSection section in report.Sections)
        {
            var panel = new StackPanel { Spacing = 6 };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(Ui.Text(section.Title, "BodyStrongTextBlockStyle"));
            if (section.TotalBytes > 0)
            {
                TextBlock total = Ui.Text(Format.Bytes(section.TotalBytes), foreground: Theme.Muted);
                Grid.SetColumn(total, 1);
                header.Children.Add(total);
            }

            panel.Children.Add(header);
            foreach (ReportItem item in section.Items)
            {
                panel.Children.Add(Row(item));
            }

            host.Children.Add(Ui.Card(panel));
        }

        Motion.Reveal(host);
    }

    /// <summary>The confirm dialog body: every row that goes, with sizes, then the total.</summary>
    public static UIElement ConfirmList(TextReport preview, string totalLine, string warning)
    {
        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(Ui.Text(warning, foreground: Theme.Muted, wrap: true));
        foreach (ReportSection section in preview.Sections.Where(s => s.Items.Any(i => i.Dry || i.Tone == LineTone.Pending)))
        {
            panel.Children.Add(Ui.Text(section.Title, "BodyStrongTextBlockStyle"));
            foreach (ReportItem item in section.Items.Where(i => i.Dry || i.Tone == LineTone.Pending))
            {
                var row = Pair(item.Name, item.Count is { } count ? $"{item.SizeText}  ({Format.Count(count, "item")})" : item.SizeText, bold: false);
                row.Margin = new Thickness(12, 0, 0, 0);
                panel.Children.Add(row);
            }
        }

        panel.Children.Add(new Border { Height = 1, Background = Theme.Brush("DividerStrokeColorDefaultBrush"), Margin = new Thickness(0, 6, 0, 2) });
        panel.Children.Add(Ui.Text(totalLine, "BodyStrongTextBlockStyle", wrap: true).Id("ConfirmTotal"));
        return new ScrollViewer { Content = panel, MaxHeight = 380, Padding = new Thickness(0, 0, 12, 0) };
    }

    private static Grid Pair(string name, string? value, bool bold)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Ui.Text(name, bold ? "BodyStrongTextBlockStyle" : null));
        if (value is not null)
        {
            TextBlock size = Ui.Text(value, foreground: Theme.Muted);
            Grid.SetColumn(size, 1);
            grid.Children.Add(size);
        }

        return grid;
    }

    private static Grid Row(ReportItem item)
    {
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        (string glyph, Brush brush) = item.Tone switch
        {
            LineTone.Success => ("\uE73E", Theme.Success),
            LineTone.Pending when item.Dry => ("\uE91F", Theme.Accent),
            LineTone.Pending => ("\uE7BA", Theme.Caution),
            LineTone.Error => ("\uEA39", Theme.Critical),
            LineTone.Info => ("\uE946", Theme.Accent),
            _ => ("\uE9AE", Theme.Muted),
        };
        grid.Children.Add(Ui.Icon(glyph, 14, brush));
        string label = item.Count is { } count ? $"{item.Name}  \u00b7  {Format.Count(count, "item")}" : item.Name;
        TextBlock text = Ui.Text(label, foreground: item.Tone == LineTone.Muted ? Theme.Muted : null, wrap: true);
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (item.SizeText is not null)
        {
            TextBlock size = Ui.Text(item.SizeText, foreground: Theme.Muted);
            Grid.SetColumn(size, 2);
            grid.Children.Add(size);
        }

        return grid;
    }
}
