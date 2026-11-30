using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Stillroot.Core;
using Stillroot.Core.Parsing;

namespace Stillroot.App.Pages;

/// <summary>
/// Installed apps from mo uninstall --list, a search box, an inspector, a dry-run preview and, after it and the
/// confirm dialog, the real uninstall with Mole's own picker and y/N in a console on this page.
/// </summary>
public sealed partial class UninstallPage : Page
{
    private readonly PickerJob _job;
    private IReadOnlyList<UninstallApp> _apps = [];
    private UninstallApp? _selected;
    private UninstallApp? _previewed;
    private bool _loaded;

    public UninstallPage()
    {
        InitializeComponent();
        _job = new PickerJob(this, "uninstall", "Uninstall", ConsoleHost, RunInfo, RunHeading, RunText, RunDetail);
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!_loaded && AppServices.EngineOk)
        {
            _loaded = true;
            _ = LoadAsync(rescan: false);
        }
    }

    private async Task LoadAsync(bool rescan)
    {
        Busy.IsActive = true;
        RescanButton.IsEnabled = false;
        Info.IsOpen = false;
        CountText.Text = rescan ? "Rescanning installed apps (this can take half a minute)..." : "Reading installed apps...";
        Outcome<IReadOnlyList<UninstallApp>> outcome = await AppServices.Mole.UninstallListAsync(rescan);
        Busy.IsActive = false;
        RescanButton.IsEnabled = true;
        if (!outcome.Ok)
        {
            CountText.Text = "The app list could not be read.";
            Info.Title = "Uninstall list";
            Info.Message = outcome.Error;
            Info.IsOpen = true;
            return;
        }

        _apps = outcome.Value!;
        long total = _apps.Sum(a => a.SizeBytes ?? 0);
        CountText.Text = $"{Format.Count(_apps.Count, "app")}  \u00b7  {Format.Bytes(total)} known size";
        Fill();
    }

    private void Fill()
    {
        string query = SearchBox.Text.Trim();
        IEnumerable<UninstallApp> shown = query.Length == 0
            ? _apps
            : _apps.Where(a => a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                               a.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                               a.InstallPath.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        AppsList.Items.Clear();
        int index = 0;
        foreach (UninstallApp app in shown)
        {
            AppsList.Items.Add(BuildRow(app, index++));
        }

        if (index == 0 && _apps.Count > 0)
        {
            AppsList.Items.Add(new ListViewItem { Content = Ui.Text("No app matches the search.", foreground: Theme.Muted), IsEnabled = false });
        }
    }

    private static ListViewItem BuildRow(UninstallApp app, int index)
    {
        var grid = new Grid { ColumnSpacing = 12, Padding = new Thickness(6, 6, 6, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(Ui.Icon(app.Source == "WindowsStore" ? "\uE719" : "\uECAA", 18));
        var names = new StackPanel();
        names.Children.Add(Ui.Text(app.Name));
        names.Children.Add(Ui.Text(PublisherName(app), "CaptionTextBlockStyle", Theme.Muted));
        Grid.SetColumn(names, 1);
        grid.Children.Add(names);
        TextBlock size = Ui.Text(app.SizeBytes is { } bytes ? Format.Bytes(bytes) : "Unknown size", foreground: Theme.Muted);
        size.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(size, 2);
        grid.Children.Add(size);
        return new ListViewItem { Content = grid, Tag = app, HorizontalContentAlignment = HorizontalAlignment.Stretch }.Id("UninstallApp_" + index, app.Name);
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => Fill();

    /// <summary>Store packages give a certificate subject ("CN=..., O=..."); show its name part.</summary>
    private static string PublisherName(UninstallApp app)
    {
        string publisher = app.Publisher.Trim();
        if (publisher.Length == 0)
        {
            return app.Source;
        }

        if (!publisher.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
        {
            return publisher;
        }

        string value = publisher[3..];
        if (value.StartsWith('"'))
        {
            int close = value.IndexOf('"', 1);
            return close > 1 ? value[1..close] : value.Trim('"');
        }

        int comma = value.IndexOf(',');
        return comma > 0 ? value[..comma] : value;
    }

    private void OnRescan(object sender, RoutedEventArgs e) => _ = LoadAsync(rescan: true);

    private void OnAppSelected(object sender, SelectionChangedEventArgs e)
    {
        _selected = (AppsList.SelectedItem as ListViewItem)?.Tag as UninstallApp;
        InspectorFields.Children.Clear();
        PreviewText.Text = " ";
        _previewed = null;
        RunButton.IsEnabled = false;
        RevealButton.IsEnabled = _selected is { InstallPath.Length: > 0 } && Directory.Exists(_selected.InstallPath);
        PreviewButton.IsEnabled = _selected is not null && !_job.IsBusy;
        if (_selected is null)
        {
            InspectorName.Text = "Select an app";
            return;
        }

        InspectorName.Text = _selected.Name;
        AddField("Version", _selected.Version);
        AddField("Publisher", PublisherName(_selected));
        AddField("Source", _selected.Source == "WindowsStore" ? "Microsoft Store package" : "Installed program (registry)");
        AddField("Size", _selected.SizeBytes is { } bytes ? $"{Format.Bytes(bytes)} ({_selected.SizeText})" : "Unknown");
        AddField("Install folder", _selected.InstallPath.Length > 0 ? _selected.InstallPath : "Not registered");
        AddField("Engine id", _selected.Id);
        Motion.Reveal(InspectorFields);
    }

    private void AddField(string label, string value)
    {
        var field = new StackPanel { Spacing = 1 };
        field.Children.Add(Ui.Text(label, "CaptionTextBlockStyle", Theme.Muted));
        TextBlock text = Ui.Text(value.Length > 0 ? value : "\u2014", wrap: true);
        text.IsTextSelectionEnabled = true;
        field.Children.Add(text);
        InspectorFields.Children.Add(field);
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if (_selected is not null && Ui.RevealInExplorer(_selected.InstallPath) is { } problem)
        {
            PreviewText.Text = problem;
        }
    }

    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        UninstallApp? app = _selected;
        if (app is null)
        {
            return;
        }

        PreviewButton.IsEnabled = false;
        RunButton.IsEnabled = false;
        _previewed = null;
        PreviewText.Text = "Running mo uninstall --dry-run...";
        Outcome<IReadOnlyList<UninstallApp>> outcome = await AppServices.Mole.UninstallPreviewAsync();
        PreviewButton.IsEnabled = !_job.IsBusy;
        if (!outcome.Ok)
        {
            PreviewText.Text = "Preview failed: " + outcome.Error;
            return;
        }

        UninstallApp? seen = outcome.Value!.FirstOrDefault(a => a.Id == app.Id);
        PreviewText.Text = seen is null
            ? $"Dry run complete, nothing changed. The engine no longer lists {app.Name}; press Rescan."
            : $"Dry run complete, nothing changed. The picker would offer {app.Name} ({(seen.SizeBytes is { } b ? Format.Bytes(b) : "size unknown")}), with {Format.Count(outcome.Value!.Count, "app")} in all.";
        if (seen is not null && ReferenceEquals(app, _selected))
        {
            _previewed = seen;
            RunButton.IsEnabled = !_job.IsBusy;
        }
    }

    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_previewed is not { } app || _job.IsBusy)
        {
            return;
        }

        string size = app.SizeBytes is { } bytes ? Format.Bytes(bytes) : "size unknown";
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(Ui.Text($"{app.Name} ({size})", "BodyStrongTextBlockStyle", wrap: true));
        content.Children.Add(Ui.Text(
            $"The picker lists every installed app and starts with none chosen. Find {app.Name} there (press / to search), " +
            "select it with Space and press Enter. The app's own uninstaller may then start. " + PickerConfirm.HowItRuns,
            foreground: Theme.Muted, wrap: true));
        bool ran = await _job.ConfirmAndRunAsync("Uninstall with the picker?", content, busy =>
        {
            PreviewButton.IsEnabled = !busy && _selected is not null;
            RunButton.IsEnabled = !busy && _previewed is not null;
            RescanButton.IsEnabled = !busy;
        });
        if (ran)
        {
            // What Mole removed is no longer what the list shows: read it again.
            _previewed = null;
            RunButton.IsEnabled = false;
            _ = LoadAsync(rescan: false);
        }
    }
}
