using Dydus.Core.Hardware;
using Dydus.Engine;
using Dydus.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Dydus.App;

/// <summary>The Tools tab: devices that report a problem, and the fixes for each.</summary>
public sealed partial class ToolsPage : Page
{
    private bool _busy;
    private bool _loading;

    public ToolsPage()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Reads the devices again; called each time the tab is shown and by "Refresh". WHY not at startup: nothing is
    /// read about the PC until the user asks. It is a local SetupAPI read, never the network.
    /// </summary>
    internal async void Load()
    {
        if (_busy || _loading)
        {
            return;
        }

        _loading = true;
        RefreshButton.IsEnabled = false;
        try
        {
            var problems = await Task.Run(() => DeviceFixes.Problems(DeviceScanner.Scan()));
            ShowList(problems);
        }
        catch (Exception ex)
        {
            // WHY every exception: this runs from a tab switch without an await; anything escaping would end the app.
            ShowResult(InfoBarSeverity.Error, Strings.Get("Error_Title"), Strings.Format("Tools_ReadFailed", ex.Message));
        }
        finally
        {
            _loading = false;
            RefreshButton.IsEnabled = !_busy;
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = false;
        Load();
    }

    private async void OnFixClick(object sender, RoutedEventArgs e)
    {
        if (_busy || sender is not FrameworkElement { DataContext: ProblemRow row, Tag: string tag }
            || !Enum.TryParse(tag, out DeviceFix fix))
        {
            return;
        }

        var device = row.Device;
        if (!await ConfirmAsync(fix, device.DisplayName))
        {
            return;
        }

        if (fix == DeviceFix.RestartWindows)
        {
            RunDialogs.Restart(message => ShowResult(InfoBarSeverity.Error, Strings.Get("Error_Title"), message));
            return;
        }

        ResultBar.IsOpen = false;
        using var runLock = TakeLock();
        if (runLock is null)
        {
            return;
        }

        SetBusy(true, Strings.Format(fix switch
        {
            DeviceFix.Enable => "Tools_Enabling",
            DeviceFix.RestartDevice => "Tools_Restarting",
            _ => "Tools_Reinstalling",
        }, device.DisplayName));
        try
        {
            var outcome = await Task.Run(() => DeviceFixer.Run(device.InstanceId, fix));
            ShowOutcome(outcome, device.DisplayName);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            ShowResult(InfoBarSeverity.Error, Strings.Get("Tools_Failed"), ex.Message);
        }
        finally
        {
            SetBusy(false, "");
        }

        Load();
    }

    private async Task<bool> ConfirmAsync(DeviceFix fix, string name)
    {
        string key = fix switch
        {
            DeviceFix.Enable => "Tools_ConfirmEnable",
            DeviceFix.RestartDevice => "Tools_ConfirmRestart",
            DeviceFix.ReinstallDriver => "Tools_ConfirmReinstall",
            _ => "Tools_ConfirmRestartWindows",
        };
        var dialog = Dialogs.Create(
            XamlRoot,
            Strings.Get(key + "Title"),
            Dialogs.Text(Strings.Format(key + "Body", name)),
            primary: Strings.Get(key + "Button"),
            secondary: null,
            close: Strings.Get("Dialog_Cancel"));
        dialog.DefaultButton = fix == DeviceFix.RestartWindows ? ContentDialogButton.Close : ContentDialogButton.Primary;
        return !Dialogs.AnyOpen && await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary;
    }

    private void ShowOutcome(DeviceFixOutcome outcome, string name)
    {
        switch (outcome.Result)
        {
            case DeviceFixResult.Works:
                ShowResult(InfoBarSeverity.Success, Strings.Get("Tools_Works"), Strings.Format("Tools_WorksBody", name));
                break;
            case DeviceFixResult.StillProblem:
                ShowResult(InfoBarSeverity.Warning, Strings.Get("Tools_StillProblem"), Strings.Format("Tools_StillProblemBody", name, outcome.Message ?? ""));
                break;
            case DeviceFixResult.RestartWindows:
                ShowResult(InfoBarSeverity.Warning, Strings.Get("Tools_RestartToFinish"), Strings.Format("Tools_RestartToFinishBody", name), showRestart: true);
                break;
            case DeviceFixResult.NotBack:
                ShowResult(InfoBarSeverity.Warning, Strings.Get("Tools_NotBack"), Strings.Format("Tools_NotBackBody", name), showRestart: true);
                break;
            default:
                // NotAllowed (the device changed since the list was read) or Failed: the engine's own text.
                ShowResult(InfoBarSeverity.Error, Strings.Get("Tools_Failed"), outcome.Message ?? "");
                break;
        }
    }

    private void OnRestartClick(object sender, RoutedEventArgs e) =>
        RunDialogs.Restart(message => ShowResult(InfoBarSeverity.Error, Strings.Get("Error_Title"), message));

    /// <summary>The run lock, or null after showing why not (another run holds it, or the work folder can't be trusted).</summary>
    private FileStream? TakeLock()
    {
        try
        {
            if (RunLock.TryTake() is { } runLock)
            {
                return runLock;
            }

            ShowResult(InfoBarSeverity.Error, Strings.Get("Error_Title"), Strings.Get("Error_LockHeld"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // WHY caught here: this runs in a UI event handler, where an exception would end the app.
            ShowResult(InfoBarSeverity.Error, Strings.Get("Error_Title"), ex.Message);
        }

        return null;
    }

    private void ShowList(IReadOnlyList<Device> problems)
    {
        ProblemList.ItemsSource = problems.Select(d => new ProblemRow(d)).ToList();
        EmptyText.Visibility = problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The window was closed during a fix: say it will close when the fix ends.</summary>
    internal void ShowClosingNote()
    {
        if (_busy && !BusyText.Text.EndsWith(Strings.Get("Restore_ClosingNote"), StringComparison.Ordinal))
        {
            BusyText.Text += " " + Strings.Get("Restore_ClosingNote");
        }
    }

    private void SetBusy(bool busy, string text)
    {
        _busy = busy;
        Activity.Fixing = busy;
        BusyText.Text = text;
        BusyPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        // WHY disable the list: one fix at a time, and the rows are read again when it ends.
        ProblemList.IsEnabled = !busy;
        RefreshButton.IsEnabled = !busy;
        if (busy && Activity.CloseWhenDone)
        {
            ShowClosingNote();
        }
    }

    private void ShowResult(InfoBarSeverity severity, string title, string message, bool showRestart = false)
    {
        ResultBar.Severity = severity;
        ResultBar.Title = title;
        ResultBar.Message = message;
        RestartButton.Visibility = showRestart ? Visibility.Visible : Visibility.Collapsed;
        ResultBar.IsOpen = true;
    }
}
