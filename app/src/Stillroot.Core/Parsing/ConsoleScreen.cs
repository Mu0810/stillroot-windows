using System.Globalization;
using System.Text.RegularExpressions;
using Stillroot.Core.Processes;

namespace Stillroot.Core.Parsing;

public enum ConsoleScreenKind
{
    /// <summary>Nothing known on screen yet: Mole is starting or scanning.</summary>
    Working,

    /// <summary>Mole's picker is open and waits for the user's keys.</summary>
    Picker,

    /// <summary>Mole asks its own Continue? (y/N) and waits for the user's answer.</summary>
    Prompt,

    /// <summary>The user left the picker without choosing anything (Q or Esc).</summary>
    NothingSelected,

    /// <summary>Mole found nothing to offer.</summary>
    NothingFound,

    /// <summary>The user answered no at Mole's y/N.</summary>
    Cancelled,

    /// <summary>Mole printed its closing summary.</summary>
    Finished,
}

/// <summary>What the console screen shows, in Mole's own fixed words only (never a listed name or path).</summary>
public sealed record ConsoleScreenState(ConsoleScreenKind Kind, string? Title = null, int? Count = null, string? Noun = null,
    bool CountIsPage = false, string? Page = null, string? Message = null)
{
    /// <summary>One line for the app's console status; it holds no screen text beyond Mole's fixed messages.</summary>
    public string Describe() => Kind switch
    {
        ConsoleScreenKind.Picker => $"Picker open: {Title}, {CountText()}. Up and Down move, Space selects, Enter confirms, Q quits.",
        ConsoleScreenKind.Prompt => "The cleanup job asks Continue? (y/N). Type y or n in the console, then Enter.",
        ConsoleScreenKind.Working => "The cleanup job is working...",
        _ => Message ?? Kind.ToString(),
    };

    private string CountText()
    {
        if (Count is not { } count)
        {
            return "list shown";
        }

        string noun = Format.Count(count, Noun ?? "item");
        return CountIsPage ? $"{noun} on page {Page ?? "1"}" : noun;
    }
}

/// <summary>
/// Reads the console screen (ConsoleView.ReadBufferAsync text) for the three picker jobs. The texts come from
/// Mole 1.47.0: bin\uninstall.ps1 (Show-AppSelectionMenu, Main), bin\purge.ps1 (Show-ProjectSelectionMenu, Main
/// 885-929) and bin\installer.ps1 (Show-InstallerSelectionMenu, Main 434-469). The app only reads: it never answers.
/// </summary>
public static partial class ConsoleScreen
{
    private static readonly (string Title, string Noun)[] Pickers =
    [
        ("Select Applications to Uninstall", "app"),
        ("Select Projects to Clean", "project"),
        ("Select Installers to Remove", "file"),
    ];

    private static readonly string[] NothingSelectedLines = ["No applications selected", "No projects selected", "No files selected"];

    private static readonly string[] NothingFoundLines =
    [
        "No cleanable artifacts found", "No old installer files found", "No applications found",
        "No projects with cleanable artifacts found", "No valid search paths found",
    ];

    private static readonly string[] FinishedLines =
    [
        "Dry run complete - no changes made", "Purge complete", "Installer cleanup complete", "Uninstall complete",
    ];

    /// <param name="screen">The visible screen text.</param>
    /// <param name="command">uninstall, purge or installer: names the picker when its title has scrolled off a short
    /// console (the uninstall picker needs about 23 rows) and only its rows and page line are still visible.</param>
    public static ConsoleScreenState Read(string screen, string? command = null)
    {
        List<string> lines = TextDecoding.Lines(TextDecoding.StripSgr(screen ?? string.Empty))
            .Select(l => l.TrimEnd())
            .Where(l => l.Length > 0)
            .ToList();
        string last = lines.Count > 0 ? lines[^1].Trim() : string.Empty;

        // Read-Host leaves the cursor after "Continue? (y/N): ", so the prompt is the last line while Mole waits.
        if (PromptPattern().IsMatch(last))
        {
            return new ConsoleScreenState(ConsoleScreenKind.Prompt);
        }

        // After Q the picker stays on screen and Mole prints its line below it, so these win over the picker title.
        if (Find(lines, NothingSelectedLines) is { } nothing)
        {
            return new ConsoleScreenState(ConsoleScreenKind.NothingSelected, Message: nothing);
        }

        if (lines.Any(l => l.Trim().EndsWith("Cancelled", StringComparison.Ordinal)))
        {
            return new ConsoleScreenState(ConsoleScreenKind.Cancelled, Message: "Cancelled");
        }

        if (Find(lines, FinishedLines) is { } finished)
        {
            return new ConsoleScreenState(ConsoleScreenKind.Finished, Message: finished);
        }

        if (Find(lines, NothingFoundLines) is { } none)
        {
            return new ConsoleScreenState(ConsoleScreenKind.NothingFound, Message: none);
        }

        string all = string.Join('\n', lines);
        Match page = PagePattern().Match(all);
        int rows = lines.Count(l => RowPattern().IsMatch(l));
        foreach ((string title, string noun) in Pickers)
        {
            bool titled = lines.Any(l => l.Contains(title, StringComparison.Ordinal));

            // The picker's own footer and rows, when its title has already scrolled off the top.
            bool scrolled = !titled && page.Success && rows > 0 && string.Equals(CommandOf(title), command, StringComparison.Ordinal);
            if (!titled && !scrolled)
            {
                continue;
            }

            // purge and installer: "Page 1 of 1 | Total: 3 projects"; uninstall: "Page 1 of 5" and one row per app.
            string? pageText = page.Success ? $"{page.Groups[1].Value} of {page.Groups[2].Value}" : null;
            Match total = TotalPattern().Match(all);
            if (total.Success)
            {
                return new ConsoleScreenState(ConsoleScreenKind.Picker, title, int.Parse(total.Groups[1].Value, CultureInfo.InvariantCulture), noun, Page: pageText);
            }

            return new ConsoleScreenState(ConsoleScreenKind.Picker, title, rows, noun, CountIsPage: true, Page: pageText);
        }

        return new ConsoleScreenState(ConsoleScreenKind.Working);
    }

    private static string CommandOf(string title) => title switch
    {
        "Select Applications to Uninstall" => "uninstall",
        "Select Projects to Clean" => "purge",
        _ => "installer",
    };

    private static string? Find(List<string> lines, string[] known) =>
        known.FirstOrDefault(k => lines.Any(l => l.Contains(k, StringComparison.Ordinal)));

    [GeneratedRegex(@"\(y/N\):?$")]
    private static partial Regex PromptPattern();

    [GeneratedRegex(@"Page (\d+) of (\d+)")]
    private static partial Regex PagePattern();

    [GeneratedRegex(@"Total: (\d+) (?:projects?|files?)\b")]
    private static partial Regex TotalPattern();

    // A picker row: two spaces, a checkbox "[ ]" or "[<tick>]", a space, then the entry.
    [GeneratedRegex(@"^\s{1,4}\[[^\[\]]{1,3}\]\s+\S")]
    private static partial Regex RowPattern();
}
