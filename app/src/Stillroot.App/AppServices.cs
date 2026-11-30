using Stillroot.Core;
using Stillroot.Core.Engine;
using Stillroot.Core.Policy;

namespace Stillroot.App;

/// <summary>The engine, its policy and the start-up check, shared by every page.</summary>
public static class AppServices
{
    private static MoleService? _mole;

    public static MoleService Mole => _mole ??= MoleService.CreateDefault(EngineLayout.Locate());

    public static EngineLayout Layout => Mole.Layout;

    public static CommandPolicy Policy => Mole.Policy;

    public static bool SafeMode => Policy.SafeMode;

    public static EngineStatus? Engine { get; set; }

    /// <summary>
    /// %LOCALAPPDATA%\Stillroot\WebView2: the one WebView2 user data folder of every console view in the app.
    /// Views on one folder share one WebView2 environment with the default options (ConsoleView).
    /// </summary>
    public static string ConsoleWebView2Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stillroot", "WebView2");

    public static bool EngineOk => Engine?.Ok == true;

    /// <summary>Raised on the policy's thread whenever safe mode refuses a command; the line is what was logged.</summary>
    public static event Action<string>? SafeModeRefusal
    {
        add => Policy.Log.LineAppended += value;
        remove => Policy.Log.LineAppended -= value;
    }
}
