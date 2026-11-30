using System.Globalization;
using System.Text.RegularExpressions;
using Stillroot.Core.Processes;

namespace Stillroot.Core.Parsing;

public enum LineTone
{
    Plain,
    Success,
    Pending,
    Error,
    Info,
    Muted,
}

/// <summary>One indented result row, such as "Edge Cache (2 items, 142.9MB dry)".</summary>
public sealed class ReportItem
{
    public string Text { get; init; } = string.Empty;
    public LineTone Tone { get; init; }
    public string Name { get; init; } = string.Empty;
    public int? Count { get; init; }
    public string? SizeText { get; init; }
    public long? SizeBytes { get; init; }
    public bool Dry { get; init; }
}

public sealed class ReportSection
{
    public string Title { get; init; } = string.Empty;
    public List<ReportItem> Items { get; } = [];

    public long TotalBytes => Items.Sum(i => i.SizeBytes ?? 0);
}

/// <summary>A row of a "The following will be ..." list (purge projects, installer files).</summary>
public sealed class ListedEntry
{
    public string Name { get; init; } = string.Empty;
    public string? SizeText { get; init; }
    public long? SizeBytes { get; init; }
    public List<ListedEntry> Children { get; } = [];
}

public sealed class SummaryBlock
{
    public string Heading { get; set; } = string.Empty;
    public List<string> Details { get; } = [];

    /// <summary>"Potential space", "Removed", "Tracked cleanup", "Would move to Recycle Bin"...</summary>
    public string? SpaceLabel { get; set; }
    public string? SpaceText { get; set; }
    public long? SpaceBytes { get; set; }
    public int? Items { get; set; }
    public string? FreeSpace { get; set; }
    public string? DetailedListPath { get; set; }
    public int? Optimizations { get; set; }
}

/// <summary>The text output of clean, optimize, purge and installer, dry or real, read line by line.</summary>
public sealed class TextReport
{
    public string Title { get; set; } = string.Empty;
    public string? ModeLine { get; set; }
    public string? SystemLine { get; set; }
    public List<ReportSection> Sections { get; } = [];
    public List<ReportItem> Notes { get; } = [];
    public string? FoundLine { get; set; }
    public int? FoundCount { get; set; }
    public string? FoundSizeText { get; set; }
    public string? ListHeading { get; set; }
    public List<ListedEntry> Listed { get; } = [];
    public SummaryBlock? Summary { get; set; }

    public bool IsDryRun => ModeLine is not null || Summary?.Heading.StartsWith("Dry run", StringComparison.OrdinalIgnoreCase) == true;

    public IEnumerable<ReportItem> AllItems => Sections.SelectMany(s => s.Items);

    /// <summary>The first line a person should read: the summary, else the main note.</summary>
    public string Headline
    {
        get
        {
            if (Summary is { } summary)
            {
                if (summary.SpaceText is not null)
                {
                    return summary.Items is { } items
                        ? $"{summary.SpaceLabel}: {summary.SpaceText} | Items: {items}"
                        : $"{summary.SpaceLabel}: {summary.SpaceText}";
                }

                string? detail = summary.Details.FirstOrDefault(d => !d.StartsWith("Free space", StringComparison.Ordinal));
                return detail ?? summary.Heading;
            }

            return Notes.LastOrDefault(n => n.Tone is LineTone.Success or LineTone.Pending or LineTone.Error)?.Text
                ?? FoundLine
                ?? Notes.LastOrDefault()?.Text
                ?? Title;
        }
    }
}

/// <summary>
/// Reads Mole's coloured text. Structure comes from the SGR spans, not the icon glyphs, because the
/// glyphs depend on the OEM code page (437 turns the dry-run circle into a tab and the arrow into '?').
/// </summary>
public sealed partial class TextReportParser
{
    private readonly TextReport _report = new();
    private ReportSection? _section;
    private ListedEntry? _listParent;
    private bool _inList;
    private int _summaryState; // 0 before, 1 inside the divider block, 2 after

    public TextReport Report => _report;

    /// <summary>The section the last line belonged to, for live progress.</summary>
    public string? CurrentSection => _section?.Title;

    public static TextReport Parse(string text)
    {
        var parser = new TextReportParser();
        foreach (string line in TextDecoding.Lines(text))
        {
            parser.Add(line);
        }

        return parser.Report;
    }

    public void Add(string rawLine)
    {
        string raw = rawLine.TrimEnd('\r');
        string plain = TextDecoding.StripSgr(raw);
        string trimmed = plain.Trim();

        if (trimmed.Length >= 10 && trimmed.All(c => c == '='))
        {
            if (_summaryState == 0)
            {
                _report.Summary = new SummaryBlock();
                _summaryState = 1;
            }
            else
            {
                _summaryState = 2;
            }

            _inList = false;
            return;
        }

        if (trimmed.Length == 0)
        {
            return;
        }

        if (_summaryState == 1 && _report.Summary is { } summary)
        {
            AddSummaryLine(summary, trimmed);
            return;
        }

        if (trimmed.Contains("dry run mode", StringComparison.OrdinalIgnoreCase) && _report.ModeLine is null)
        {
            _report.ModeLine = CleanGlyphs(trimmed);
            return;
        }

        Match header = HeaderPattern().Match(raw);
        if (header.Success)
        {
            StartSection(CleanGlyphs(header.Groups["title"].Value));
            return;
        }

        Match title = TitlePattern().Match(raw);
        if (title.Success)
        {
            string text = title.Groups["text"].Value.Trim();
            if (text.StartsWith("The following will be", StringComparison.Ordinal))
            {
                StartList(text);
            }
            else if (_report.Title.Length == 0)
            {
                _report.Title = text;
            }
            else
            {
                // A later bold title (purge's "Cleaning Project Artifacts") opens a new phase.
                _inList = false;
                _section = null;
            }

            return;
        }

        Match marker = MarkerPattern().Match(raw);
        if (marker.Success)
        {
            string text = CleanGlyphs(TextDecoding.StripSgr(marker.Groups["text"].Value).Trim());
            string color = marker.Groups["color"].Value;
            if (color.EndsWith("34", StringComparison.Ordinal))
            {
                if (_report.SystemLine is null && _report.Sections.Count == 0 && text.Contains('|', StringComparison.Ordinal))
                {
                    _report.SystemLine = text;
                }
                else
                {
                    StartSection(text);
                }
            }
            else
            {
                _report.Notes.Add(MakeItem(text, ToneOf(color)));
            }

            return;
        }

        if (plain.StartsWith("  ", StringComparison.Ordinal))
        {
            AddIndented(raw, plain);
            return;
        }

        if (raw.StartsWith("\u001b[90m", StringComparison.Ordinal))
        {
            _report.Notes.Add(MakeItem(CleanGlyphs(trimmed), LineTone.Muted));
            return;
        }

        Match found = FoundPattern().Match(trimmed);
        if (found.Success)
        {
            _report.FoundLine = trimmed;
            _report.FoundCount = int.Parse(found.Groups["count"].Value, CultureInfo.InvariantCulture);
            _report.FoundSizeText = found.Groups["size"].Value;
            return;
        }

        if (trimmed.StartsWith("The following will be", StringComparison.Ordinal))
        {
            StartList(trimmed);
            return;
        }

        _report.Notes.Add(MakeItem(CleanGlyphs(trimmed), LineTone.Plain));
    }

    public static long? ParseSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        Match match = SizePattern().Match(text.Trim());
        if (!match.Success)
        {
            return null;
        }

        string number = match.Groups["n"].Value;
        if (!double.TryParse(number, NumberStyles.Number, CultureInfo.CurrentCulture, out double value) &&
            !double.TryParse(number, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
        {
            return null;
        }

        double scale = match.Groups["u"].Value.ToUpperInvariant() switch
        {
            "KB" => 1024d,
            "MB" => 1024d * 1024,
            "GB" => 1024d * 1024 * 1024,
            "TB" => 1024d * 1024 * 1024 * 1024,
            _ => 1d,
        };
        return (long)Math.Round(value * scale);
    }

    private void StartSection(string title)
    {
        _inList = false;
        _section = new ReportSection { Title = title };
        _report.Sections.Add(_section);
    }

    private void StartList(string heading)
    {
        _report.ListHeading = heading.TrimEnd(':');
        _inList = true;
        _listParent = null;
        _section = null;
    }

    private void AddIndented(string raw, string plain)
    {
        if (_inList && ItemPattern().IsMatch(raw))
        {
            // List rows carry no colour on their bullet; a coloured icon means the results have started.
            _inList = false;
        }

        if (_inList)
        {
            string body = plain.Trim();
            int indent = plain.Length - plain.TrimStart().Length;
            Match child = ArtifactPattern().Match(body);
            if (indent >= 6 && _listParent is not null && child.Success)
            {
                _listParent.Children.Add(new ListedEntry
                {
                    Name = child.Groups["name"].Value,
                    SizeText = child.Groups["size"].Value,
                    SizeBytes = ParseSize(child.Groups["size"].Value),
                });
                return;
            }

            // "  <bullet> name (size)": the bullet glyph depends on the code page, so drop the first token.
            string entry = body.Length > 2 && body[1] == ' ' ? body[2..] : body;
            Match sized = SizedPattern().Match(entry);
            _listParent = new ListedEntry
            {
                Name = sized.Success ? sized.Groups["name"].Value : entry,
                SizeText = sized.Success ? sized.Groups["size"].Value : null,
                SizeBytes = sized.Success ? ParseSize(sized.Groups["size"].Value) : null,
            };
            _report.Listed.Add(_listParent);
            return;
        }

        ReportItem item;
        Match iconItem = ItemPattern().Match(raw);
        if (iconItem.Success)
        {
            item = MakeItem(CleanGlyphs(TextDecoding.StripSgr(iconItem.Groups["text"].Value).Trim()), ToneOf(iconItem.Groups["color"].Value));
        }
        else
        {
            Match muted = MutedPattern().Match(raw);
            item = muted.Success
                ? MakeItem(CleanGlyphs(TextDecoding.StripSgr(muted.Groups["text"].Value).Trim()), LineTone.Muted)
                : MakeItem(CleanGlyphs(plain.Trim()), LineTone.Plain);
        }

        if (_section is null)
        {
            _report.Notes.Add(item);
        }
        else
        {
            _section.Items.Add(item);
        }
    }

    private static void AddSummaryLine(SummaryBlock summary, string line)
    {
        if (summary.Heading.Length == 0)
        {
            summary.Heading = line;
            return;
        }

        summary.Details.Add(line);
        if (line.StartsWith("Free space:", StringComparison.Ordinal))
        {
            summary.FreeSpace = line["Free space:".Length..].Trim();
            return;
        }

        if (line.StartsWith("Detailed file list:", StringComparison.Ordinal))
        {
            summary.DetailedListPath = line["Detailed file list:".Length..].Trim();
            return;
        }

        if (OptimizationsPattern().Match(line) is { Success: true } optimizations)
        {
            summary.Optimizations = int.Parse(optimizations.Groups["n"].Value, CultureInfo.InvariantCulture);
            return;
        }

        Match space = SpacePattern().Match(line);
        if (space.Success && summary.SpaceText is null)
        {
            summary.SpaceLabel = space.Groups["label"].Value;
            summary.SpaceText = space.Groups["size"].Value;
            summary.SpaceBytes = ParseSize(summary.SpaceText);
            if (space.Groups["items"].Success)
            {
                summary.Items = int.Parse(space.Groups["items"].Value, CultureInfo.InvariantCulture);
            }
        }
    }

    private static ReportItem MakeItem(string text, LineTone tone)
    {
        Match match = SizedPattern().Match(text);
        if (!match.Success)
        {
            return new ReportItem { Text = text, Tone = tone, Name = text };
        }

        return new ReportItem
        {
            Text = text,
            Tone = tone,
            Name = match.Groups["name"].Value,
            Count = match.Groups["count"].Success ? int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture) : null,
            SizeText = match.Groups["size"].Value,
            SizeBytes = ParseSize(match.Groups["size"].Value),
            Dry = match.Groups["dry"].Success,
        };
    }

    private static LineTone ToneOf(string color)
    {
        string last = color.Split(';').LastOrDefault() ?? string.Empty;
        return last switch
        {
            "32" => LineTone.Success,
            "33" => LineTone.Pending,
            "31" => LineTone.Error,
            "36" or "34" => LineTone.Info,
            "90" or "37" => LineTone.Muted,
            _ => LineTone.Plain,
        };
    }

    /// <summary>Drops control characters left by OEM icon bytes (0x07, 0x09).</summary>
    private static string CleanGlyphs(string text) => new string(text.Where(c => !char.IsControl(c)).ToArray()).Trim();

    // "\e[1;35m? User essentials\e[0m": one icon and a title inside one colour span.
    [GeneratedRegex(@"^\x1b\[(?<color>1;35|0;34|34|1;34)m(?<icon>[^\s\x1b]) (?<title>[^\x1b]+?)\s*\x1b\[0m\s*$")]
    private static partial Regex HeaderPattern();

    // "\e[1;35mClean Your Windows\e[0m": a bold line with no icon.
    [GeneratedRegex(@"^\x1b\[(?:1;35|33)m(?<text>[^\x1b]+)\x1b\[0m:?\s*$")]
    private static partial Regex TitlePattern();

    // "\e[34m?\e[0m Microsoft Windows | Free space": an icon alone in its span at column 0.
    [GeneratedRegex(@"^\x1b\[(?<color>[0-9;]*)m(?<icon>[^\x1b]{1,2})\x1b\[0m ?(?<text>.*)$")]
    private static partial Regex MarkerPattern();

    // "  \e[0;33m\t \e[0mEdge Cache ...": an indented icon in its own span.
    [GeneratedRegex(@"^ {2,}\x1b\[(?<color>[0-9;]*)m(?<icon>[^\x1b]) ?\x1b\[0m ?(?<text>.*)$")]
    private static partial Regex ItemPattern();

    // "  \e[90m4 startup programs\e[0m": a muted indented line.
    [GeneratedRegex(@"^ {2,}\x1b\[90m(?<text>.*?)\x1b\[0m\s*$")]
    private static partial Regex MutedPattern();

    [GeneratedRegex(@"^(?<name>.+?) \((?:(?<count>\d+) items?, )?(?<size>[\d.,]+ ?(?:B|KB|MB|GB|TB))(?<dry> dry)?\)$")]
    private static partial Regex SizedPattern();

    [GeneratedRegex(@"^(?<name>.+) - (?<size>[\d.,]+ ?(?:B|KB|MB|GB|TB))$")]
    private static partial Regex ArtifactPattern();

    [GeneratedRegex(@"^Found (?<count>\d+) (?:projects?|installers?|applications?)(?: with (?<size>[\d.,]+ ?(?:B|KB|MB|GB|TB)))?")]
    private static partial Regex FoundPattern();

    [GeneratedRegex(@"^(?<label>[A-Za-z][A-Za-z ]+?): (?<size>[\d.,]+ ?(?:B|KB|MB|GB|TB))(?: \| Items: (?<items>\d+))?$")]
    private static partial Regex SpacePattern();

    [GeneratedRegex(@"^(?:Would apply (?<n>\d+) optimizations?|Optimizations applied: (?<n>\d+))$")]
    private static partial Regex OptimizationsPattern();

    [GeneratedRegex(@"^(?<n>[\d.,]+) ?(?<u>B|KB|MB|GB|TB)$", RegexOptions.IgnoreCase)]
    private static partial Regex SizePattern();
}
