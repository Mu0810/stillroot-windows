using Stillroot.Core.Parsing;
using Xunit;

namespace Stillroot.Tests;

/// <summary>
/// The console status line reads Mole's screen. These screens follow Mole 1.47.0's own Write-Host lines
/// (bin\purge.ps1 585-660 and 885-929, bin\installer.ps1 308-350 and 434-469, bin\uninstall.ps1 1095-1156 and 1606-1638)
/// with synthetic entries.
/// </summary>
public sealed class ConsoleScreenTests
{
    private const string PurgePicker = """

        Select Projects to Clean

        Use: ↑↓ navigate | Space select | A select all | Enter confirm | Q quit

          [ ] ~\AppData\Local\Temp\stillroot-qa-1\web-demo        12KB (1 item)
          [ ] ~\Projects\api-demo                                  2.0MB (2 items)

        Page 1 of 1 | Total: 2 projects
        """;

    private const string InstallerPicker = """

        Select Installers to Remove

        Use: ↑↓ navigate | Space select | A select all | Enter confirm | Q quit

          [✓] stillroot-qa-1.msi                                   1KB

        Selected: 1 file (1KB)
        Page 1 of 1 | Total: 1 file
        """;

    private const string UninstallPicker = """

        Select Applications to Uninstall

        Use: ↑↓ navigate | Space select | Enter confirm | Q quit | / search

          [ ] Demo Editor                                          120.0MB
          [✓] Demo Player                                          2.0GB
          [ ] Demo Tool                                            Unknown

        Selected: 1 app (2.0GB)
        Page 1 of 5
        """;

    [Fact]
    public void The_purge_picker_reports_its_total()
    {
        ConsoleScreenState state = ConsoleScreen.Read(PurgePicker);
        Assert.Equal(ConsoleScreenKind.Picker, state.Kind);
        Assert.Equal("Select Projects to Clean", state.Title);
        Assert.Equal(2, state.Count);
        Assert.Equal("Picker open: Select Projects to Clean, 2 projects. Up and Down move, Space selects, Enter confirms, Q quits.", state.Describe());
    }

    [Fact]
    public void The_installer_picker_reports_its_total()
    {
        ConsoleScreenState state = ConsoleScreen.Read(InstallerPicker);
        Assert.Equal(ConsoleScreenKind.Picker, state.Kind);
        Assert.Equal(1, state.Count);
        Assert.StartsWith("Picker open: Select Installers to Remove, 1 file.", state.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_uninstall_picker_counts_the_rows_on_its_page_and_never_names_them()
    {
        ConsoleScreenState state = ConsoleScreen.Read(UninstallPicker);
        Assert.Equal(ConsoleScreenKind.Picker, state.Kind);
        Assert.Equal(3, state.Count);
        Assert.True(state.CountIsPage);
        Assert.Equal("Picker open: Select Applications to Uninstall, 3 apps on page 1 of 5. Up and Down move, Space selects, Enter confirms, Q quits.", state.Describe());
        Assert.DoesNotContain("Demo", state.Describe(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("No projects selected")]
    [InlineData("No files selected")]
    [InlineData("No applications selected")]
    public void Q_leaves_the_picker_on_screen_and_the_nothing_selected_line_wins(string line)
    {
        string screen = (line switch
        {
            "No projects selected" => PurgePicker,
            "No files selected" => InstallerPicker,
            _ => UninstallPicker,
        }) + "\n  \u2139 " + line + "\n";
        ConsoleScreenState state = ConsoleScreen.Read(screen);
        Assert.Equal(ConsoleScreenKind.NothingSelected, state.Kind);
        Assert.Equal(line, state.Describe());
    }

    /// <summary>In a console shorter than the picker (about 23 rows for uninstall) the title scrolls off the top.</summary>
    [Fact]
    public void A_picker_whose_title_scrolled_off_is_still_known_by_its_rows_and_page_line()
    {
        string bottom = string.Join('\n', UninstallPicker.Split('\n').Skip(5));
        Assert.DoesNotContain("Select Applications", bottom, StringComparison.Ordinal);

        ConsoleScreenState state = ConsoleScreen.Read(bottom, "uninstall");
        Assert.Equal(ConsoleScreenKind.Picker, state.Kind);
        Assert.Equal("Select Applications to Uninstall", state.Title);
        Assert.Equal(3, state.Count);

        // Without the job the same rows are not a known picker; with it, the job names the picker.
        Assert.Equal(ConsoleScreenKind.Working, ConsoleScreen.Read(bottom).Kind);
        ConsoleScreenState purge = ConsoleScreen.Read(string.Join('\n', PurgePicker.Split('\n').Skip(5)), "purge");
        Assert.Equal(ConsoleScreenKind.Picker, purge.Kind);
        Assert.Equal(2, purge.Count);
    }

    [Fact]
    public void Mole_s_own_y_N_is_a_prompt_only_while_it_waits()
    {
        const string waiting = "\nThe following will be cleaned (12KB):\n\n  \u2022 ~\\web-demo (12KB)\n      node_modules - 12KB\n\nContinue? (y/N): ";
        Assert.Equal(ConsoleScreenKind.Prompt, ConsoleScreen.Read(waiting).Kind);
        Assert.Equal("The cleanup job asks Continue? (y/N). Type y or n in the console, then Enter.", ConsoleScreen.Read(waiting).Describe());

        Assert.Equal(ConsoleScreenKind.Cancelled, ConsoleScreen.Read(waiting + "n\n  \u2139 Cancelled\n").Kind);
    }

    [Fact]
    public void Colour_codes_are_ignored()
    {
        Assert.Equal(ConsoleScreenKind.NothingFound, ConsoleScreen.Read("\u001b[1;35mInstaller Files\u001b[0m\n\n\u001b[32m\u2713\u001b[0m No old installer files found\n").Kind);
        ConsoleScreenState done = ConsoleScreen.Read("====\n\u001b[0;34mDry run complete - no changes made\u001b[0m\nPotential space: 12KB | Items: 1\n====");
        Assert.Equal(ConsoleScreenKind.Finished, done.Kind);
        Assert.Equal("Dry run complete - no changes made", done.Describe());
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\nPurge Project Artifacts\n\n  Searching in 1 directories...")]
    public void Anything_else_is_work_in_progress(string screen)
    {
        Assert.Equal(ConsoleScreenKind.Working, ConsoleScreen.Read(screen).Kind);
        Assert.Equal("The cleanup job is working...", ConsoleScreen.Read(screen).Describe());
    }
}
