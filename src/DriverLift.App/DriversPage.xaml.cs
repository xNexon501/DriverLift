using System.ComponentModel;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Core.Settings;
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

    /// <summary>Acer's driver pack the shown results come from; null for a normal check. Holds an unpacked folder.</summary>
    private AcerPackCheck? _acerPack;

    /// <summary>Completes when a running Acer pack check has ended and cleaned up; null when none runs.</summary>
    private TaskCompletionSource? _acerCheckDone;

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

        if (AppConfig.LoadError is { } settingsError)
        {
            // WHY a warning: with the defaults, updates the user chose to ignore are listed and selected again.
            // WHY appended: both warnings matter, and the bar shows one message.
            string settingsWarning = Strings.Format("Warning_Settings", settingsError);
            WarningBar.Message = WarningBar.IsOpen ? WarningBar.Message + "\n" + settingsWarning : settingsWarning;
            WarningBar.IsOpen = true;
        }

        AppConfig.Changed += (_, _) => RebuildList();
    }

    /// <summary>Raised on the UI thread after a scan and check finished, with the scanned devices.</summary>
    internal event EventHandler<IReadOnlyList<Device>>? ScanFinished;

    /// <summary>The user asked for the Graphics card tab.</summary>
    internal event EventHandler? OpenGpuTabRequested;

    /// <summary>What the last check found; the update plan is made from it.</summary>
    private sealed record CheckResults(HardwareDump Dump, TargetPlatform Platform, CheckRun Run);

    private async void OnScanClick(object sender, RoutedEventArgs e)
    {
        DiscardAcerPack();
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
            var run = await Task.Run(
                () => UpdateChecker.CheckAsync(dump, platform, fromDump: false, graphicsCheckFollows: true, HistoryFile.TryOpen(out _)?.Current, progress, log: null, cancel.Token),
                cancel.Token);
            ShowResults(dump, platform, run);

            // WHY after the driver check, with its devices: one click on "Scan my PC" also checks the graphics cards
            // (their vendors' packages), and the result waits on the Graphics card tab.
            ScanFinished?.Invoke(this, dump.Devices);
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

    private void OnOpenGpuTabClick(object sender, RoutedEventArgs e) => OpenGpuTabRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Downloads and checks Acer's driver pack for this model; its offers then replace the list. WHY only on request:
    /// the pack is about 2 GB, and Acer's catalog says nothing about the drivers in it.
    /// </summary>
    private async void OnCheckAcerPackClick(object sender, RoutedEventArgs e)
    {
        if (_results is not { Run.AcerPack: { } found } results)
        {
            return;
        }

        ErrorBar.IsOpen = false;
        Show(CheckingPanel);
        CheckStatus.Text = Strings.Get("Check_AcerStarting");
        CheckProgress.IsIndeterminate = true;
        CancelCheckButton.IsEnabled = true;
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _acerCheckDone = done;
        try
        {
            var progress = new Progress<AcerPackEvent>(OnAcerPackEvent);
            var history = HistoryFile.TryOpen(out _)?.Current;
            var pack = await Task.Run(() => AcerPacks.CheckAsync(found, results.Dump, results.Platform, history, progress, log: null, cancel.Token), cancel.Token);
            DiscardAcerPack();
            _acerPack = pack;
            ShowResults(results.Dump, results.Platform, pack.Run);
        }
        catch (OperationCanceledException)
        {
            Show(ResultsPanel);
        }
        catch (Exception ex)
        {
            // WHY every exception: an async void handler must not let one escape (download, MD5, unpacking, disk).
            ShowRunError(Strings.Format("Error_AcerPack", ex.Message));
            Show(ResultsPanel);
        }
        finally
        {
            _cancel = null;
            _acerCheckDone = null;
            done.SetResult();
        }
    }

    /// <summary>
    /// Stops a running Acer pack check; the task completes once it has deleted its download. Null when none runs.
    /// WHY the window waits for it: closed halfway, the partial 2 GB download would stay in the work folder.
    /// </summary>
    internal Task? StopAcerPackCheck()
    {
        if (_acerCheckDone is not { } done)
        {
            return null;
        }

        CancelCheckButton.IsEnabled = false;
        CheckStatus.Text = Strings.Get("Check_Cancelling");
        _cancel?.Cancel();
        return done.Task;
    }

    private void OnAcerPackEvent(AcerPackEvent e)
    {
        switch (e)
        {
            case AcerPackDownloadProgressed { Progress: { TotalBytes: > 0 and { } total } p }:
                CheckProgress.IsIndeterminate = false;
                CheckProgress.Maximum = total;
                CheckProgress.Value = p.Bytes;
                CheckStatus.Text = Strings.Format("Check_AcerDownloading", p.Bytes >> 20, total >> 20);
                break;
            case AcerPackReading:
                CheckProgress.IsIndeterminate = true;
                CheckStatus.Text = Strings.Get("Check_AcerReading");
                break;
            case AcerPackUnpacking:
                CheckProgress.IsIndeterminate = true;
                CheckStatus.Text = Strings.Get("Check_AcerUnpacking");
                break;
        }
    }

    /// <summary>Deletes the unpacked Acer pack, if any (a new scan, after its update run, or when the window closes).</summary>
    internal void DiscardAcerPack()
    {
        if (_acerPack is not { } pack)
        {
            return;
        }

        _acerPack = null;
        pack.Dispose();
        if (pack.DeleteError is { } error)
        {
            ShowWarning(Strings.Format("Warning_WorkFolder", pack.WorkFolder, error));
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
            case OemCatalogStarted o:
                CheckStatus.Text = Strings.Format("Check_OemCatalog", o.Source);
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
        BuildList(keepSelection: null);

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

        GpuBar.Message = Strings.Format("Results_Gpus", string.Join(", ", run.Gpus.Select(g => g.Device.DisplayName)))
            + (run.GpuComponents.Count > 0
                ? " " + Strings.Format("Results_GpuComponents", string.Join(", ", run.GpuComponents.Select(d => d.DisplayName)))
                : "");
        GpuBar.IsOpen = run.Gpus.Count > 0;

        bool fromPack = _acerPack is not null && ReferenceEquals(_acerPack.Run, run);
        if (run.AcerPack is { } acer)
        {
            string date = acer.Date.ToString("d", System.Globalization.CultureInfo.CurrentCulture);
            AcerBar.Message = Strings.Format(fromPack ? "Results_FromAcerPack" : "Results_AcerPack", acer.Model, date);
            CheckAcerPackButton.Visibility = fromPack ? Visibility.Collapsed : Visibility.Visible;
        }

        AcerBar.IsOpen = run.AcerPack is not null;

        UpdateSelection();
        Show(ResultsPanel);
    }

    /// <summary>
    /// Fills the sections and the summary from the last check and the current settings. With
    /// <paramref name="keepSelection"/> (instance ID to ticked), rows that were listed before keep their tick.
    /// </summary>
    private void BuildList(IReadOnlyDictionary<string, bool>? keepSelection)
    {
        if (_results is not { } results)
        {
            return;
        }

        var run = results.Run;
        var settings = AppConfig.Settings;
        _groups = DeviceRow.Build(run, results.Dump.Devices, settings, keepSelection);
        foreach (var row in _groups.SelectMany(g => g.Rows))
        {
            row.SelectionChanged += (_, _) => UpdateSelection();
        }

        SectionsList.ItemsSource = _groups;

        int ignored = run.Results.Count(r => ResultSections.Classify(r, settings) == ResultSection.Ignored);
        int updates = run.Results.Count(r => r.Status == DeviceStatus.UpdateAvailable) - ignored;
        int upToDate = run.Results.Count(r => r.Status == DeviceStatus.UpToDate);
        int nothing = run.Results.Count(r => r.Status == DeviceStatus.NotFound);
        int failed = run.Results.Count(r => r.Status == DeviceStatus.Error);
        ResultsSummary.Text = updates switch
        {
            0 => Strings.Get("Results_NoUpdates"),
            1 => Strings.Get("Results_OneUpdate"),
            _ => Strings.Format("Results_Updates", updates),
        };
        ResultsDetail.Text = Strings.Format("Results_Detail", run.Results.Count, upToDate, nothing)
            + (ignored > 0 ? " " + Strings.Format("Results_Ignored", ignored) : "")
            + (failed > 0 ? " " + Strings.Format("Results_Failed", failed) : "");
        UpdateSelection();
    }

    /// <summary>
    /// After a settings change: same check, new sections; ticks stay. Rows without a checkbox (ignored, shared ID)
    /// are not kept, so an update that stops being ignored starts out like a new one. Not during this tab's run (its
    /// list is fixed); a Graphics card run doesn't touch the list.
    /// </summary>
    private void RebuildList()
    {
        if (!_updating)
        {
            BuildList(Rows.Where(r => r.IsSelectable && r.Check is not null).ToDictionary(r => r.Check!.Device.InstanceId, r => r.IsSelected, StringComparer.OrdinalIgnoreCase));
        }
    }

    private void OnIgnoreDeviceClick(object sender, RoutedEventArgs e) => Ignore(sender, wholeDevice: true);

    private void OnIgnoreVersionClick(object sender, RoutedEventArgs e) => Ignore(sender, wholeDevice: false);

    private void Ignore(object sender, bool wholeDevice)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceRow { Check: { Best: { } offer } check })
        {
            return;
        }

        var rule = new IgnoredUpdate(check.Device.InstanceId, check.Device.DisplayName, wholeDevice ? null : offer.Candidate.Version.ToString());
        SaveSettings(AppConfig.Settings.Ignore(rule));
    }

    private void OnStopIgnoringClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DeviceRow { IgnoreRule: { } rule })
        {
            SaveSettings(AppConfig.Settings.StopIgnoring(rule));
        }
    }

    private void SaveSettings(AppSettings next)
    {
        if (!AppConfig.TrySave(next, out string? error))
        {
            ShowRunError(Strings.Format("Error_SaveSettings", error ?? ""));
        }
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
        var defaults = Rows.Where(r => r.IsSelectable && ResultSections.SelectedByDefault(r.Section, AppConfig.Settings)).ToList();
        SelectionText.Text = Strings.Format("Results_Selected", selected);
        UpdateButton.IsEnabled = selected > 0;
        SelectAllBox.IsEnabled = defaults.Count > 0;
        SelectAllBox.IsChecked = defaults.Count > 0 && defaults.All(r => r.IsSelected);
    }

    /// <summary>
    /// "Select all" covers missing drivers and recommended updates. WHY not optional ones: storage controller
    /// drivers can stop Windows from booting, so they are ticked one by one unless the user chose otherwise in Settings.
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
                else if (ResultSections.SelectedByDefault(row.Section, AppConfig.Settings))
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
