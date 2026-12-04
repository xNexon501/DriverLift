using Dydus.Engine;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Dydus.App;

/// <summary>The checking panel: the steps of a check and its details log.</summary>
public sealed partial class DriversPage
{
    /// <summary>The steps of the scan and update check, kept to update them from the engine's events.</summary>
    private sealed class ScanSteps(CheckSteps view, CheckStep scan, CheckStep windowsUpdate, CheckStep catalog)
    {
        public CheckSteps View { get; } = view;

        public CheckStep Scan { get; } = scan;

        public CheckStep WindowsUpdate { get; } = windowsUpdate;

        public CheckStep Catalog { get; } = catalog;

        /// <summary>Added when the PC maker's catalog is read; not every PC has one.</summary>
        public CheckStep? Oem { get; set; }
    }

    private sealed record AcerSteps(CheckSteps View, CheckStep Download, CheckStep Read, CheckStep Unpack);

    private CheckSteps? _steps;

    private ScanSteps ShowScanSteps()
    {
        var view = ShowSteps("Check_Title", CheckSteps.Step("Step_Scan"), CheckSteps.Step("Step_WindowsUpdate"), CheckSteps.Step("Step_Catalog"));
        return new ScanSteps(view, view.Items[0], view.Items[1], view.Items[2]);
    }

    private AcerSteps ShowAcerSteps()
    {
        var view = ShowSteps("Check_AcerTitle", CheckSteps.Step("Step_AcerDownload"), CheckSteps.Step("Step_AcerRead"), CheckSteps.Step("Step_AcerUnpack"));
        return new AcerSteps(view, view.Items[0], view.Items[1], view.Items[2]);
    }

    /// <summary>Shows the checking panel with these steps and an empty details log.</summary>
    private CheckSteps ShowSteps(string titleKey, params CheckStep[] steps)
    {
        var view = new CheckSteps(steps);
        _steps = view;
        view.LogChanged += (_, _) =>
        {
            if (ReferenceEquals(_steps, view))
            {
                ShowLog(view);
            }
        };
        CheckTitle.Text = Strings.Get(titleKey);
        StepsList.ItemsSource = view.Items;
        LogText.Text = "";
        CheckStatus.Visibility = Visibility.Collapsed;
        CancelCheckButton.IsEnabled = true;
        Show(CheckingPanel);
        return view;
    }

    private void ShowLog(CheckSteps view)
    {
        LogText.Text = view.LogText;

        // WHY deferred: the new text's height is known only after the next layout pass.
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => LogScroll.ChangeView(null, LogScroll.ScrollableHeight, null, disableAnimation: true));
    }

    /// <summary>
    /// The engine's log callback. WHY through the dispatcher: the engine calls it on worker threads; queued on the UI
    /// thread, its lines keep their order with the progress events, which take the same queue.
    /// </summary>
    private Action<string> LogTo(CheckSteps view) => line => DispatcherQueue.TryEnqueue(() => view.Log(line));

    private void ShowCancelling()
    {
        CancelCheckButton.IsEnabled = false;
        CheckStatus.Text = Strings.Get("Check_Cancelling");
        CheckStatus.Visibility = Visibility.Visible;
    }

    private static void OnCheckEvent(ScanSteps s, CheckEvent e)
    {
        switch (e)
        {
            case WindowsUpdateStarted w:
                s.View.Run(s.WindowsUpdate, Strings.Format("Step_WindowsUpdateDetail", w.DeviceCount));
                s.View.Log($"Windows Update: searching for drivers for {w.DeviceCount} devices");
                break;
            case WindowsUpdateFailed f:
                CheckSteps.Fail(s.WindowsUpdate, f.Message);
                s.View.Log($"Windows Update failed: {f.Message}");
                break;
            case OemCatalogStarted o:
                s.Oem = new CheckStep { Title = Strings.Format("Step_OemCatalog", o.Source) };
                s.View.Items.Insert(s.View.Items.IndexOf(s.Catalog), s.Oem);
                s.View.Run(s.Oem);
                s.View.Log($"{o.Source}: reading the driver catalog for this PC model");
                break;
            case OemCatalogFinished o when s.Oem is { } oem:
                CheckSteps.Done(oem, o.Model ?? Strings.Get("Step_OemNoCatalog"));
                s.View.Log(o.Model is null ? $"{o.Source}: no catalog for this PC model" : $"{o.Source}: catalog for {o.Model}");
                break;
            case OemCatalogFailed f when s.Oem is { } oem:
                CheckSteps.Fail(oem, f.Message);
                s.View.Log($"{f.Source} catalog failed: {f.Message}");
                break;
            case CatalogStarted c:
                s.View.Run(s.Catalog);
                s.Catalog.Progress(0, c.DeviceCount);
                s.View.Log($"Microsoft Update Catalog: up to {c.DeviceCount} devices, {c.RequestsLeft} requests left in its limit");
                break;
            case CatalogDeviceStarted d:
                s.Catalog.Detail = Strings.Format("Step_CatalogDevice", d.Number, d.Total, d.DeviceName);
                s.View.Log($"[{d.Number}/{d.Total}] {d.DeviceName}");
                break;
            case CatalogProgressed p:
                s.Catalog.Progress(p.Done, p.Total);
                break;
            case CatalogFinished:
                CheckSteps.Done(s.Catalog, "");
                break;
        }
    }

    private static void OnAcerPackEvent(AcerSteps s, AcerPackEvent e)
    {
        switch (e)
        {
            case AcerPackDownloadProgressed { Progress: { TotalBytes: > 0 and { } total } p }:
                s.Download.Progress(p.Bytes, total);
                s.Download.Detail = Strings.Format("Step_AcerDownloadDetail", p.Bytes >> 20, total >> 20);
                break;
            case AcerPackReading:
                s.View.Run(s.Read);
                s.View.Log("Acer: reading the INF files in the pack");
                break;
            case AcerPackUnpacking:
                s.View.Run(s.Unpack);
                s.View.Log("Acer: unpacking the folders of the drivers that are newer");
                break;
        }
    }
}
