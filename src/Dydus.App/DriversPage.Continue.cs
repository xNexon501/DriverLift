using System.Globalization;
using Dydus.Engine;
using Dydus.Sources.MicrosoftCatalog;

namespace Dydus.App;

/// <summary>
/// Devices the Microsoft Update Catalog's request budget didn't reach: checked automatically once the budget is free
/// again, while the results stay on screen. WHY automatic: the catalog answers only about 18 requests per 5 minutes,
/// so a PC with many devices can't be covered at once, and the user shouldn't have to come back and click.
/// </summary>
public sealed partial class DriversPage
{
    private CancellationTokenSource? _continueCancel;
    private Task? _continuing;
    private int _pendingCount;

    /// <summary>Shows the not-checked bar and starts the countdown, or hides the bar when nothing is left.</summary>
    private void ScheduleContinue(int notChecked)
    {
        _quotaTimer.Stop();
        _pendingCount = notChecked;
        NotCheckedBar.IsOpen = notChecked > 0;
        ContinueProgress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        if (notChecked > 0)
        {
            OnQuotaTick();
            _quotaTimer.Start();
        }
    }

    private void OnQuotaTick()
    {
        if (_updating || _results is null || _continuing is not null)
        {
            _quotaTimer.Stop();
            return;
        }

        var wait = CatalogQuota.Default().UntilFull;
        if (wait > TimeSpan.Zero)
        {
            // Rounded up: "0:00" would show while there is still a moment to wait.
            var shown = TimeSpan.FromSeconds(Math.Ceiling(wait.TotalSeconds));
            string time = string.Create(CultureInfo.CurrentCulture, $"{(int)shown.TotalMinutes}:{shown.Seconds:00}");
            NotCheckedBar.Message = _pendingCount == 1
                ? Strings.Format("Results_NotCheckedWaitingOne", time)
                : Strings.Format("Results_NotCheckedWaiting", _pendingCount, time);
            return;
        }

        _quotaTimer.Stop();
        _continuing = ContinueAsync();
    }

    private async Task ContinueAsync()
    {
        if (_results is not { } results)
        {
            return;
        }

        NotCheckedBar.Message = _pendingCount == 1
            ? Strings.Get("Results_NotCheckedCheckingOne")
            : Strings.Format("Results_NotCheckedChecking", _pendingCount);
        ContinueProgress.Value = 0;
        ContinueProgress.Visibility = Microsoft.UI.Xaml.Visibility.Visible;
        using var cancel = new CancellationTokenSource();
        _continueCancel = cancel;
        int? left = null;
        try
        {
            var progress = new Progress<CheckEvent>(e =>
            {
                if (e is CatalogProgressed p)
                {
                    ContinueProgress.Maximum = p.Total;
                    ContinueProgress.Value = p.Done;
                }
            });
            // WHY into the shown check's log: "Check details" then tells what each background round asked and found.
            results.Log.Log($"Microsoft Update Catalog: checking the {_pendingCount} devices not checked yet");
            var log = LogTo(results.Log);
            var run = await Task.Run(() => UpdateChecker.ContinueAsync(results.Run, results.Platform, progress, log, cancel.Token), cancel.Token);
            if (!ReferenceEquals(_results, results))
            {
                return;
            }

            LogSummary(results.Log, run);
            _results = results with { Run = run };
            BuildList(Rows.Where(r => r.IsSelectable && r.Check is not null).ToDictionary(r => r.Check!.Device.InstanceId, r => r.IsSelected, StringComparer.OrdinalIgnoreCase));
            left = run.Results.Count(r => r.Status == DeviceStatus.NotChecked);
        }
        catch (OperationCanceledException)
        {
            // Stopped for a new scan, an Acer pack check or an update run; they take over the list.
        }
        catch (Exception ex)
        {
            // WHY every exception: this runs unobserved from a timer, so nothing may escape it. The list stays usable.
            NotCheckedBar.IsOpen = false;
            ShowWarning(Strings.Format("Warning_ContinueFailed", ex.Message));
        }
        finally
        {
            _continueCancel = null;
            _continuing = null;
            ContinueProgress.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        }

        // After the finally: the next round must not start while this one still counts as running.
        if (left is { } n)
        {
            ScheduleContinue(n);
        }
    }

    /// <summary>Stops the countdown and a running continuation, and waits until it has ended.</summary>
    private async Task StopContinuingAsync()
    {
        _quotaTimer.Stop();
        NotCheckedBar.IsOpen = false;
        if (_continuing is not { } running)
        {
            return;
        }

        await (_continueCancel?.CancelAsync() ?? Task.CompletedTask);
        await running;
    }
}
