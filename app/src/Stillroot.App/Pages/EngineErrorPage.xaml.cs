using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Stillroot.Core.Engine;

namespace Stillroot.App.Pages;

public sealed partial class EngineErrorPage : Page
{
    public EngineErrorPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is EngineStatus status)
        {
            ProblemsText.Text = string.Join(Environment.NewLine, status.Problems.Select(p => "\u2022 " + p));
            EnginePathText.Text = "Engine: " + status.Layout.MoleDir + (status.Layout.FromOverride ? " (from STILLROOT_ENGINE_DIR)" : string.Empty);
            ManifestPathText.Text = "Hash list: " + status.Layout.ManifestFile;
        }
    }
}
