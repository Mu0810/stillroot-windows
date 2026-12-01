using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Stillroot.Core.Config;
using Stillroot.Core.Engine;

namespace Stillroot.App.Pages;

/// <summary>Engine facts, safe mode, the two Mole config editors and the credits.</summary>
public sealed partial class SettingsPage : Page
{
    private const string XtermLicense =
        "Copyright (c) 2017-2019, The xterm.js authors (https://github.com/xtermjs/xterm.js/graphs/contributors)\n" +
        "Copyright (c) 2014-2016, SourceLair Private Company (https://www.sourcelair.com)\n" +
        "Copyright (c) 2012-2013, Christopher Jeffrey (https://github.com/chjj/)\n\n" +
        "Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the \"Software\"), " +
        "to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, " +
        "and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:\n\n" +
        "The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.\n\n" +
        "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, " +
        "FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER " +
        "LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.";

    private readonly string _configFolder = MoleConfigFiles.DefaultFolder;

    public SettingsPage()
    {
        InitializeComponent();
        XtermLicenseText.Text = XtermLicense;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        EngineStatus? engine = AppServices.Engine;
        EngineLayout layout = AppServices.Layout;
        EngineVersionText.Text = engine?.Version ?? "not read";
        EnginePathText.Text = layout.MoleDir + (layout.FromOverride ? "  (STILLROOT_ENGINE_DIR)" : string.Empty);
        EngineSignerText.Text = (engine?.Signer ?? EngineCheck.ReadSigner(layout.MoExe) ?? "No signature found") + "  (embedded certificate; files are pinned by SHA-256)";
        EngineIntegrityText.Text = engine is null
            ? "Not checked yet."
            : engine.Ok
                ? $"{engine.FilesVerified} files match {Path.GetFileName(layout.ManifestFile)}"
                : "Failed: " + string.Join("; ", engine.Problems);

        bool safe = AppServices.SafeMode;
        ModeBadgeText.Text = safe ? "SAFE MODE" : "NORMAL";
        ModeBadge.Background = Theme.Brush(safe ? "SystemFillColorCautionBackgroundBrush" : "SystemFillColorSuccessBackgroundBrush");
        ModeBadge.BorderBrush = safe ? Theme.Caution : Theme.Success;
        ModeBadgeText.Foreground = safe ? Theme.Caution : Theme.Success;
        ModeText.Text = safe
            ? "STILLROOT_SAFE=1: only reads and dry runs run. Real clean and optimize are refused and logged."
            : "Real clean and optimize run after their confirm dialog. Set STILLROOT_SAFE=1 to allow previews only.";
        ShowSafeLog();

        string version = typeof(SettingsPage).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.3";
        AboutText.Text = $"Stillroot for Windows {version.Split('+')[0]}. Stillroot app made by Manish.";
        MoleLicenseText.Text = File.Exists(layout.LicenseFile) ? File.ReadAllText(layout.LicenseFile) : "LICENSE not found in the engine folder.";

        LoadEditor(MoleConfigFiles.Whitelist, WhitelistEditor, WhitelistStatus);
        LoadEditor(MoleConfigFiles.PurgePaths, PurgePathsEditor, PurgePathsStatus);
    }

    private void ShowSafeLog()
    {
        IReadOnlyList<string> lines = AppServices.Policy.Log.ReadLast(8);
        SafeLogText.Text = lines.Count == 0 ? "None yet." : string.Join(Environment.NewLine, lines);
        SafeLogPath.Text = AppServices.Policy.Log.Path;
    }

    private void LoadEditor(string fileName, TextBox editor, TextBlock status)
    {
        try
        {
            ConfigText text = MoleConfigFiles.Load(_configFolder, fileName);
            editor.Text = text.Text.Replace("\r\n", "\r", StringComparison.Ordinal);
            status.Text = text.Exists
                ? $"{Path.Combine(_configFolder, fileName)}  \u00b7  {text.EncodingName}  \u00b7  {MoleConfigFiles.Entries(text.Text).Count} entries"
                : $"{Path.Combine(_configFolder, fileName)} does not exist yet; saving creates it.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status.Text = "Cannot read: " + ex.Message;
        }
    }

    private void Save(string fileName, TextBox editor, TextBlock status)
    {
        try
        {
            ConfigSaveResult result = MoleConfigFiles.Save(_configFolder, fileName, editor.Text.Replace("\r", "\r\n", StringComparison.Ordinal));
            string backup = result.BackupPath is null ? "no earlier file" : "backup " + Path.GetFileName(result.BackupPath);
            string warnings = result.Warnings.Count == 0 ? string.Empty : "  Check: " + string.Join("; ", result.Warnings);
            status.Text = $"Saved {result.Entries} entries ({backup}).{warnings}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            status.Text = "Not saved: " + ex.Message;
        }
    }

    private void OnSaveWhitelist(object sender, RoutedEventArgs e) => Save(MoleConfigFiles.Whitelist, WhitelistEditor, WhitelistStatus);

    private void OnRevertWhitelist(object sender, RoutedEventArgs e) => LoadEditor(MoleConfigFiles.Whitelist, WhitelistEditor, WhitelistStatus);

    private void OnSavePurgePaths(object sender, RoutedEventArgs e) => Save(MoleConfigFiles.PurgePaths, PurgePathsEditor, PurgePathsStatus);

    private void OnRevertPurgePaths(object sender, RoutedEventArgs e) => LoadEditor(MoleConfigFiles.PurgePaths, PurgePathsEditor, PurgePathsStatus);
}
