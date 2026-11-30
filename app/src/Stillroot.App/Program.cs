using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Stillroot.Core;
using Stillroot.Core.Engine;
using Stillroot.Core.Policy;

namespace Stillroot.App;

public static class Program
{
    /// <summary>
    /// Stillroot.exe starts the app. Stillroot.exe --selftest &lt;result file&gt; runs the engine selftest
    /// without a window (a WinExe has no console), writes the file and returns 0 for PASS, 1 for FAIL.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 1 && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
        {
            return RunSelfTest(args.Length >= 2 ? args[1] : null);
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }

    private static int RunSelfTest(string? resultFile)
    {
        string path = Path.GetFullPath(resultFile ?? Path.Combine(AppContext.BaseDirectory, "selftest-result.txt"));
        string report;
        bool pass;
        try
        {
            (pass, report) = SelfTest.RunAsync(EngineLayout.Locate(), new SafeModeLog(SafeModeLog.DefaultPath)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            pass = false;
            report = $"Stillroot selftest\r\nFAIL crashed: {ex.GetType().Name}: {ex.Message}\r\nRESULT: FAIL\r\n";
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, report);
        }
        catch (Exception)
        {
            return 2;
        }

        return pass ? 0 : 1;
    }
}
