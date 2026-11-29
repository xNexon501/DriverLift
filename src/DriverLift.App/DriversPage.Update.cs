using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.History;
using DriverLift.Engine;
using DriverLift.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DriverLift.App;

/// <summary>The update run: confirm, restore point question, progress per package, summary, restart.</summary>
public sealed partial class DriversPage
{
    private const int RestartCountdownSeconds = 60;

    private List<UpdateItem> _items = [];
    private bool _restorePointSettled;
    private int _installing = -1;

    private async void OnUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_results is not { } results)
        {
            return;
        }

        var ids = Rows.Where(r => r.IsSelected && r.Check is not null).Select(r => r.Check!.Device.InstanceId).ToList();
        if (ids.Count == 0)
        {
            return;
        }

        // Named devices: storage controllers the user ticked one by one are included. Shared-ID offers are left out
        // again here; their rows have no checkbox, so this only matters if the list changes in between.
        var plan = UpdatePlanner.Plan(results.Run, results.Dump.Devices, ids);
        if (plan.Items.Count == 0)
        {
            return;
        }

        if (await ConfirmAsync(plan.Items) is not { } autoRestart)
        {
            return;
        }

        ErrorBar.IsOpen = false;
        FileStream? runLock;
        try
        {
            runLock = RunLock.TryTake();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // WHY catch: the work folder is refused when it can't be trusted, and an exception here would end the app.
            ShowRunError(ex.Message);
            return;
        }

        using var _ = runLock;
        if (runLock is null)
        {
            ShowRunError(Strings.Get("Error_LockHeld"));
            return;
        }

        if (HistoryFile.TryOpen(out string? historyError) is not { } history)
        {
            ShowRunError(Strings.Format("Error_History", historyError ?? ""));
            return;
        }

        StartUpdateView(plan.Items);
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        UpdateOutcome outcome;
        Activity.Updating = true;
        try
        {
            var options = new UpdateOptions(AskWhenRestoreOff: AskRestoreOffAsync);
            var progress = new Progress<UpdateEvent>(OnUpdateEvent);
            outcome = await Task.Run(() => Updater.RunAsync(plan.Items, results.Platform, history, options, progress, log: null, cancel.Token), CancellationToken.None);
        }
        catch (Exception ex)
        {
            // WHY every exception: this is an async void handler, so anything escaping it ends the app mid-run.
            ShowRunError(ex.Message);
            ShowSummaryButtons(rebootRequired: false);
            return;
        }
        finally
        {
            _cancel = null;
            Activity.Updating = false;
        }

        ShowSummary(outcome);
        if (autoRestart && outcome.RebootRequired && !Activity.CloseWhenDone)
        {
            await CountdownRestartAsync();
        }
    }

    /// <summary>The confirm dialog. Null when the user cancelled, otherwise whether to restart automatically.</summary>
    private async Task<bool?> ConfirmAsync(IReadOnlyList<DeviceUpdateCheck> items)
    {
        const int Listed = 8;
        var content = new StackPanel { Spacing = 12, MaxWidth = 520 };
        var names = items.Take(Listed).Select(i => "- " + i.Device.DisplayName).ToList();
        if (items.Count > Listed)
        {
            names.Add(Strings.Format("Confirm_More", items.Count - Listed));
        }

        content.Children.Add(Text(string.Join('\n', names)));
        content.Children.Add(Text(Strings.Get("Confirm_Body")));
        if (items.Any(i => i.ManualOnly))
        {
            // WHY a warning: a storage controller driver that doesn't work can stop Windows from booting.
            content.Children.Add(new InfoBar
            {
                Severity = InfoBarSeverity.Warning,
                IsOpen = true,
                IsClosable = false,
                Message = Strings.Get("Confirm_StorageWarning"),
            });
        }

        var restart = new CheckBox { Content = Strings.Get("Confirm_AutoRestart"), IsChecked = false };
        content.Children.Add(restart);

        var dialog = Dialog(
            Strings.Format("Confirm_Title", items.Count),
            content,
            primary: Strings.Get("Confirm_Install"),
            secondary: null,
            close: Strings.Get("Dialog_Cancel"));
        dialog.DefaultButton = ContentDialogButton.Primary;
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary ? restart.IsChecked == true : null;
    }

    /// <summary>Called by the engine from a worker thread when System Restore is off.</summary>
    private Task<RestorePointChoice> AskRestoreOffAsync(bool byPolicy, CancellationToken ct)
    {
        var answer = new TaskCompletionSource<RestorePointChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                RestorePointText.Text = Strings.Get(byPolicy ? "RestorePoint_OffByPolicy" : "RestorePoint_Off");

                // WHY wait: the "close while installing" question may be open, and a second dialog can't open.
                // Its "Stop and close" cancels the run, and then there is nothing to ask.
                await Dialogs.WaitUntilNoneOpenAsync();
                if (ct.IsCancellationRequested)
                {
                    answer.TrySetCanceled(ct);
                    return;
                }

                var dialog = Dialog(
                    Strings.Get("RestoreOff_Title"),
                    Text(Strings.Get(byPolicy ? "RestoreOff_PolicyBody" : "RestoreOff_Body")),
                    primary: byPolicy ? null : Strings.Get("RestoreOff_TurnOn"),
                    secondary: Strings.Get("RestoreOff_Without"),
                    close: Strings.Get("Dialog_Cancel"));
                dialog.DefaultButton = byPolicy ? ContentDialogButton.Close : ContentDialogButton.Primary;

                // WHY: the run may end (Stop clicked) while the question is open; the dialog must not stay.
                // WHY the Opened check: Hide() is ignored while the dialog is still opening (seen live), so a cancel
                // that comes before Opened closes it from there.
                bool opened = false;
                dialog.Opened += (_, _) =>
                {
                    opened = true;
                    if (ct.IsCancellationRequested)
                    {
                        dialog.Hide();
                    }
                };
                using var registration = ct.Register(() => DispatcherQueue.TryEnqueue(() =>
                {
                    if (opened)
                    {
                        dialog.Hide();
                    }
                }));
                var result = await Dialogs.ShowAsync(dialog);
                if (ct.IsCancellationRequested)
                {
                    answer.TrySetCanceled(ct);
                    return;
                }

                answer.TrySetResult(result switch
                {
                    ContentDialogResult.Primary => RestorePointChoice.TurnOn,
                    ContentDialogResult.Secondary => RestorePointChoice.ContinueWithout,
                    _ => RestorePointChoice.Cancel,
                });
            }
            catch (Exception ex)
            {
                // WHY catch all: an exception escaping this callback would end the app; the run gets it instead.
                answer.TrySetException(ex);
            }
        });
        if (!queued)
        {
            answer.TrySetResult(RestorePointChoice.Cancel);
        }

        return answer.Task;
    }

    private void StartUpdateView(IReadOnlyList<DeviceUpdateCheck> items)
    {
        _quotaTimer.Stop();
        _items = [.. items.Select(UpdateItem.From)];
        UpdateList.ItemsSource = _items;
        UpdateTitle.Text = Strings.Format("Update_Title", items.Count);
        UpdateStatus.Text = Strings.Get("Update_Starting");
        RestorePointText.Text = "";
        _restorePointSettled = false;
        _installing = -1;
        UpdateProgress.Visibility = Visibility.Visible;
        UpdateProgress.Maximum = items.Count;
        UpdateProgress.Value = 0;
        StopButton.Visibility = Visibility.Visible;
        StopButton.IsEnabled = true;
        RestartButton.Visibility = Visibility.Collapsed;
        DoneButton.Visibility = Visibility.Collapsed;
        Show(UpdatePanel);
    }

    private void OnUpdateEvent(UpdateEvent e)
    {
        switch (e)
        {
            case DownloadStarted d:
                _items[d.Index].Busy(Strings.Get("Item_Downloading"));
                break;
            case DownloadProgressed p:
                _items[p.Index].Downloading(p.Progress);
                break;
            case DownloadFinished f:
                _items[f.Index].IsBusy = false;
                _items[f.Index].Status = Strings.Get("Item_Downloaded");
                break;
            case VerifyStarted v:
                _items[v.Index].Busy(Strings.Get("Item_Verifying"));
                break;
            case WaitingForDownloads w:
                _items[w.Index].Busy(Strings.Get("Item_WaitingForDownloads"));
                break;
            case InstallStarted s:
                _items[s.Index].Busy(Strings.Get("Item_Installing"));
                UpdateStatus.Text = Strings.Format("Update_Installing", s.Device.DisplayName);
                _installing = s.Index;
                break;
            case EntryRecorded r:
                _items[r.Index].Done(r.Entry);
                UpdateProgress.Value = Math.Min(UpdateProgress.Maximum, UpdateProgress.Value + 1);

                // WHY: "Installing X..." must not stay up once X is done; a disabled Stop means "Stopping..." is shown.
                if (r.Index == _installing && StopButton.IsEnabled)
                {
                    UpdateStatus.Text = Strings.Get("Update_Working");
                }

                break;
            case RestorePointStarted:
                RestorePointText.Text = Strings.Get("RestorePoint_Creating");
                break;
            case RestorePointOff off:
                // The question itself comes once the first package has passed verification.
                RestorePointText.Text = Strings.Get(off.ByPolicy ? "RestorePoint_OffByPolicy" : "RestorePoint_Off");
                break;
            case RestorePointTurningOn:
                RestorePointText.Text = Strings.Get("RestorePoint_TurningOn");
                break;
            case RestorePointReady:
                _restorePointSettled = true;
                RestorePointText.Text = Strings.Get("RestorePoint_Created");
                break;
            case RestorePointReused u:
                _restorePointSettled = true;
                RestorePointText.Text = u.Point.CreationTime is { } time
                    ? Strings.Format("RestorePoint_Reused", time.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture))
                    : Strings.Get("RestorePoint_ReusedNoTime");
                break;
            case RestorePointSkipped:
                _restorePointSettled = true;
                RestorePointText.Text = Strings.Get("RestorePoint_Skipped");
                break;
            case RestorePointNotClosed:
                ShowWarning(Strings.Get("Warning_RestorePointNotClosed"));
                break;
            case WorkFolderNotDeleted w:
                ShowWarning(Strings.Format("Warning_WorkFolder", w.Path, w.Error));
                break;
        }
    }

    private void ShowSummary(UpdateOutcome outcome)
    {
        var parts = new List<string>();
        void Count(InstallResult result, string key)
        {
            int n = outcome.Entries.Count(e => e.Result == result);
            if (n > 0)
            {
                parts.Add(Strings.Format(key, n));
            }
        }

        Count(InstallResult.Installed, "Summary_Installed");
        Count(InstallResult.RebootRequired, "Summary_RebootRequired");
        Count(InstallResult.KeptCurrent, "Summary_KeptCurrent");
        Count(InstallResult.Failed, "Summary_Failed");
        string counts = string.Join(", ", parts);

        UpdateTitle.Text = outcome.Stop switch
        {
            UpdateStop.NoRestorePoint => Strings.Get("Summary_NoRestorePoint"),
            UpdateStop.Cancelled => Strings.Format("Summary_Stopped", counts),
            _ => Strings.Format("Summary_Done", counts),
        };
        UpdateStatus.Text = outcome.Stop == UpdateStop.NoRestorePoint
            ? Strings.Format("Summary_NoRestorePointWhy", outcome.RestorePointError ?? "")
            : outcome.RebootRequired ? Strings.Get("Summary_RestartToFinish") : "";
        if (!_restorePointSettled)
        {
            // The run ended before a restore point was made (cancelled, or System Restore unavailable).
            RestorePointText.Text = Strings.Get("RestorePoint_None");
        }

        ShowSummaryButtons(outcome.RebootRequired);
    }

    private void ShowSummaryButtons(bool rebootRequired)
    {
        UpdateProgress.Visibility = Visibility.Collapsed;
        StopButton.Visibility = Visibility.Collapsed;
        RestartButton.Visibility = rebootRequired ? Visibility.Visible : Visibility.Collapsed;
        DoneButton.Visibility = Visibility.Visible;
    }

    private void OnStopClick(object sender, RoutedEventArgs e) => StopUpdate();

    /// <summary>Same as "Stop": downloads stop, the current install finishes, the rest is recorded as cancelled.</summary>
    internal void StopUpdate()
    {
        StopButton.IsEnabled = false;
        UpdateStatus.Text = Strings.Get("Update_Stopping");
        _cancel?.Cancel();
    }

    private void OnRestartClick(object sender, RoutedEventArgs e) => Restart();

    /// <summary>Never restarts without a visible countdown the user can cancel.</summary>
    private async Task CountdownRestartAsync()
    {
        int left = RestartCountdownSeconds;
        var text = Text(Strings.Format("Restart_Countdown", left));
        var dialog = Dialog(Strings.Get("Restart_Title"), text, primary: Strings.Get("Restart_Now"), secondary: null, close: Strings.Get("Dialog_Cancel"));
        dialog.DefaultButton = ContentDialogButton.Close;
        bool expired = false;
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(1);
        timer.Tick += (_, _) =>
        {
            left--;
            text.Text = Strings.Format("Restart_Countdown", left);
            if (left <= 0)
            {
                expired = true;
                timer.Stop();
                dialog.Hide();
            }
        };
        timer.Start();
        var result = await Dialogs.ShowAsync(dialog);
        timer.Stop();
        if (result == ContentDialogResult.Primary || expired)
        {
            Restart();
        }
    }

    private void Restart()
    {
        if (SystemRestart.Restart() is { } error)
        {
            ShowRunError(Strings.Format("Error_Restart", error));
        }
    }

    /// <summary>An error during or around a run; stays on the current panel (unlike <see cref="ShowError"/>).</summary>
    private void ShowRunError(string message)
    {
        ErrorBar.Title = Strings.Get("Error_Title");
        ErrorBar.Message = message;
        ErrorBar.IsOpen = true;
    }

    private void ShowWarning(string message)
    {
        WarningBar.Message = message;
        WarningBar.IsOpen = true;
    }

    private ContentDialog Dialog(string title, object content, string? primary, string? secondary, string close) =>
        Dialogs.Create(XamlRoot, title, content, primary, secondary, close);

    private static TextBlock Text(string text) => Dialogs.Text(text);
}
