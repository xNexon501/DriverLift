using System.ComponentModel;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DriverLift.App;

/// <summary>Start screen, then the scan and update check, then the results.</summary>
public sealed partial class DriversPage : Page
{
    private CancellationTokenSource? _cancel;

    public DriversPage()
    {
        InitializeComponent();
        if (!Program.ComSecurityReady)
        {
            WarningBar.Message = Strings.Get("Warning_ComSecurity");
            WarningBar.IsOpen = true;
        }
    }

    private async void OnScanClick(object sender, RoutedEventArgs e)
    {
        ErrorBar.IsOpen = false;
        Show(CheckingPanel);
        CheckStatus.Text = Strings.Get("Check_Scanning");
        CheckProgress.IsIndeterminate = true;
        CancelCheckButton.IsEnabled = true;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        try
        {
            // WHY Task.Run: the SetupAPI scan and the Windows Update search block; the window must stay responsive.
            var dump = await Task.Run(UpdateChecker.TakeDump, cancel.Token);
            if (TargetPlatform.FromSystemInfo(dump.System) is not { } platform)
            {
                ShowError(Strings.Format("Error_Architecture", dump.System.Architecture));
                return;
            }

            var progress = new Progress<CheckEvent>(OnCheckEvent);
            var run = await Task.Run(() => UpdateChecker.CheckAsync(dump, platform, fromDump: false, progress, log: null, cancel.Token), cancel.Token);
            ShowResults(dump, run);
        }
        catch (OperationCanceledException)
        {
            Show(StartPanel);
        }
        catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException or UnauthorizedAccessException or IOException)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _cancel = null;
        }
    }

    private void OnCancelCheckClick(object sender, RoutedEventArgs e)
    {
        CancelCheckButton.IsEnabled = false;
        CheckStatus.Text = Strings.Get("Check_Cancelling");
        _cancel?.Cancel();
    }

    private void OnCheckEvent(CheckEvent e)
    {
        switch (e)
        {
            case WindowsUpdateStarted s:
                CheckStatus.Text = Strings.Format("Check_WindowsUpdate", s.DeviceCount);
                break;
            case CatalogStarted s:
                CheckStatus.Text = Strings.Format("Check_Catalog", s.DeviceCount);
                CheckProgress.IsIndeterminate = false;
                CheckProgress.Maximum = s.DeviceCount;
                CheckProgress.Value = 0;
                break;
            case CatalogProgressed p:
                CheckProgress.Value = p.Done;
                break;
        }
    }

    private void ShowResults(HardwareDump dump, CheckRun run)
    {
        int updates = run.Results.Count(r => r.Status == DeviceStatus.UpdateAvailable);
        ResultsSummary.Text = Strings.Format("Results_Summary", dump.Devices.Count, updates);
        Show(ResultsPanel);
    }

    private void ShowError(string message)
    {
        ErrorBar.Title = Strings.Get("Error_Title");
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
        Show(StartPanel);
    }

    private void Show(FrameworkElement panel)
    {
        foreach (var p in (FrameworkElement[])[StartPanel, CheckingPanel, ResultsPanel])
        {
            p.Visibility = p == panel ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
