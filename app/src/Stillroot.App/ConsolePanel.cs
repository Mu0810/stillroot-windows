using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Stillroot.Console;
using Stillroot.Core.Parsing;
using Stillroot.Core.Runners;

namespace Stillroot.App;

/// <summary>
/// A page's console: a status line that says what Mole's screen shows (read only, in Mole's fixed words), the
/// terminal and a Stop button. The user types into the terminal with the keyboard; the app itself never sends a
/// key to Mole, and Stop (which kills the whole tree) is its only way to end a run. Every view uses the app's one
/// WebView2 user data folder. The status line never repeats a listed name or path.
/// </summary>
public sealed class ConsolePanel : UserControl
{
    private readonly ConsoleRunner _runner;
    private readonly TextBlock _state;
    private readonly Button _stop;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private bool _reading;
    private bool _readProblemLogged;

    /// <param name="automationPrefix">Prefix of the AutomationIds: {prefix}StateText, {prefix}StopButton, {prefix}Terminal.</param>
    public ConsolePanel(ConsoleRunner runner, string automationPrefix)
    {
        _runner = runner;
        View = new ConsoleView { WebView2UserDataFolder = AppServices.ConsoleWebView2Folder, MinHeight = 320 };
        View.Id(automationPrefix + "Terminal", "Cleanup console");
        View.PageProblem += (_, problem) => CrashLog.Write("console", new InvalidOperationException(problem));

        var root = new Grid { RowSpacing = 8 };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _state = Ui.Text("Idle: nothing runs in this console.", "BodyStrongTextBlockStyle", wrap: true).Id(automationPrefix + "StateText");
        _state.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_state);
        _stop = new Button { Content = "Stop", IsEnabled = false }.Id(automationPrefix + "StopButton", "Stop cleanup job");
        _stop.Click += (_, _) => _runner.Stop();
        Grid.SetColumn(_stop, 1);
        header.Children.Add(_stop);
        root.Children.Add(header);

        var frame = new Border { Child = View, CornerRadius = new CornerRadius(6), Padding = new Thickness(2) };
        frame.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 0x1e, 0x1e, 0x1e));
        Grid.SetRow(frame, 1);
        root.Children.Add(frame);

        Content = root;
        _poll.Tick += async (_, _) => await ReadScreenAsync();
        _runner.Starting += request => Show($"Starting {request.Display}...");
        _runner.Started += (_, _) =>
        {
            _stop.IsEnabled = true;
            _readProblemLogged = false;
            _poll.Start();
        };
        _runner.Ended += async run => await OnEndedAsync(run);
    }

    public ConsoleView View { get; }

    public ConsoleRunner Runner => _runner;

    public string StateText => _state.Text;

    private void Show(string text) => _state.Text = text;

    private async Task ReadScreenAsync()
    {
        if (_reading || !_runner.IsBusy)
        {
            return;
        }

        _reading = true;
        try
        {
            string screen = await View.ReadBufferAsync();
            if (_runner.LiveRequest is { } live)
            {
                Show(ConsoleScreen.Read(screen, live.Args.FirstOrDefault()).Describe());
            }
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The terminal did not answer this time; the next tick asks again. Logged once per run for a bug report.
            if (!_readProblemLogged)
            {
                _readProblemLogged = true;
                CrashLog.Write("console read", ex);
            }
        }
        finally
        {
            _reading = false;
        }
    }

    private async Task OnEndedAsync(EngineRun run)
    {
        _poll.Stop();
        _stop.IsEnabled = false;
        if (run.Process?.StartError is { } problem)
        {
            Show(run.Process.Canceled ? "Stopped before the job started." : "Not started: " + problem);
            return;
        }

        int code = run.Process?.ExitCode ?? -1;
        if (run.Process?.Canceled == true)
        {
            Show($"Stopped: the job and everything it started were ended (exit {code}).");
            return;
        }

        string last;
        try
        {
            last = ConsoleScreen.Read(await View.ReadBufferAsync()) is { Kind: not (ConsoleScreenKind.Working or ConsoleScreenKind.Picker or ConsoleScreenKind.Prompt) } state
                ? state.Describe()
                : "see the console";
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            last = "see the console";
        }

        Show($"Ended (exit {code}): {last}");
    }
}
