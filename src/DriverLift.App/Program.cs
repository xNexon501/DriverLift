using DriverLift.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DriverLift.App;

/// <summary>
/// Own entry point instead of the one XAML generates (DISABLE_XAML_GENERATED_MAIN), for one reason: System Restore
/// needs process-wide COM security, and COM security can only be set before anything in the process uses COM,
/// which WinUI does as soon as it starts.
/// </summary>
public static class Program
{
    /// <summary>False when COM security was already set; creating a restore point may then fail.</summary>
    internal static bool ComSecurityReady { get; private set; }

    [STAThread]
    private static int Main()
    {
        // On this STA thread the MTA CoInitializeEx inside returns RPC_E_CHANGED_MODE, which it accepts; the
        // security settings themselves are per process, not per thread.
        ComSecurityReady = RestorePoint.InitializeComSecurity();

        // WHY here: the override must be set before any resource loads, and an unpackaged app has to set it on every
        // launch (Windows keeps it only for packaged apps). It also switches WinUI's own control strings.
        AppConfig.Load();
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = AppConfig.LanguageTag(AppConfig.Settings.Language);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });
        return 0;
    }
}
