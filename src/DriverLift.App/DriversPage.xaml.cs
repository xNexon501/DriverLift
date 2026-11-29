using System.ComponentModel;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Engine;
using DriverLift.Sources.MicrosoftCatalog;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DriverLift.App;

/// <summary>Start screen, then the scan and update check, then the results.</summary>
public sealed partial class DriversPage : Page
{
    private readonly DispatcherQueueTimer _quotaTimer;
    private CancellationTokenSource? _cancel;
    private List<ResultGroup> _groups = [];
    private CheckResults? _results;
    private bool _updatingSelection;

    public DriversPage()
    {
        InitializeComponent();
        _quotaTimer = DispatcherQueue.CreateTimer();
        _quotaTimer.Interval = TimeSpan.FromSeconds(10);
        _quotaTimer.Tick += (_, _) => RefreshCheckRestButton();
        if (!Program.ComSecurityReady)
        {
            WarningBar.Message = Strings.Get("Warning_ComSecurity");
            WarningBar.IsOpen = true;
        }
    }

    /// <summary>What the last check found; the update plan is made from it.</summary>
    private sealed record CheckResults(HardwareDump Dump, TargetPlatform Platform, CheckRun Run);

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
            ShowResults(dump, platform, run);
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

    private void ShowResults(HardwareDump dump, TargetPlatform platform, CheckRun run)
    {
        _results = new CheckResults(dump, platform, run);
        _groups = DeviceRow.Build(run, dump.Devices);
        foreach (var row in _groups.SelectMany(g => g.Rows))
        {
            row.SelectionChanged += (_, _) => UpdateSelection();
        }

        SectionsList.ItemsSource = _groups;

        int updates = run.Results.Count(r => r.Status == DeviceStatus.UpdateAvailable);
        int upToDate = run.Results.Count(r => r.Status == DeviceStatus.UpToDate);
        int nothing = run.Results.Count(r => r.Status == DeviceStatus.NotFound);
        int failed = run.Results.Count(r => r.Status == DeviceStatus.Error);
        ResultsSummary.Text = updates == 0 ? Strings.Get("Results_NoUpdates") : Strings.Format("Results_Updates", updates);
        ResultsDetail.Text = Strings.Format("Results_Detail", run.Results.Count, upToDate, nothing)
            + (failed > 0 ? " " + Strings.Format("Results_Failed", failed) : "");

        if (run.WuaFailed)
        {
            WarningBar.Message = Strings.Get("Warning_WindowsUpdateFailed");
            WarningBar.IsOpen = true;
        }

        // WHY a bar and no automatic retry: the catalog allows about 18 requests per 5 minutes. Checking again
        // later only asks about the rest; the devices already checked come from the cache.
        int notChecked = run.Results.Count(r => r.Status == DeviceStatus.NotChecked);
        NotCheckedBar.Message = Strings.Format("Results_NotChecked", notChecked);
        NotCheckedBar.IsOpen = notChecked > 0;
        _quotaTimer.Stop();
        if (notChecked > 0)
        {
            RefreshCheckRestButton();
            _quotaTimer.Start();
        }

        UpdateSelection();
        Show(ResultsPanel);
    }

    private void RefreshCheckRestButton()
    {
        bool ready = CatalogQuota.Default().Remaining > 0;
        CheckRestButton.IsEnabled = ready;
        if (ready)
        {
            _quotaTimer.Stop();
        }
    }

    private IEnumerable<DeviceRow> Rows => _groups.SelectMany(g => g.Rows);

    private void UpdateSelection()
    {
        if (_updatingSelection)
        {
            return;
        }

        var selected = Rows.Count(r => r.IsSelected);
        var defaults = Rows.Where(r => r.IsSelectable && ResultSections.SelectedByDefault(r.Section)).ToList();
        SelectionText.Text = Strings.Format("Results_Selected", selected);
        UpdateButton.IsEnabled = selected > 0;
        SelectAllBox.IsEnabled = defaults.Count > 0;
        SelectAllBox.IsChecked = defaults.Count > 0 && defaults.All(r => r.IsSelected);
    }

    /// <summary>
    /// "Select all" covers missing drivers and recommended updates. WHY not optional ones: storage controller
    /// drivers can stop Windows from booting, so they are only ever ticked one by one.
    /// </summary>
    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        bool select = SelectAllBox.IsChecked == true;
        _updatingSelection = true;
        try
        {
            foreach (var row in Rows)
            {
                if (!select)
                {
                    row.IsSelected = false;
                }
                else if (ResultSections.SelectedByDefault(row.Section))
                {
                    row.IsSelected = true;
                }
            }
        }
        finally
        {
            _updatingSelection = false;
        }

        UpdateSelection();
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
        foreach (var p in (FrameworkElement[])[StartPanel, CheckingPanel, ResultsPanel, UpdatePanel])
        {
            p.Visibility = p == panel ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
