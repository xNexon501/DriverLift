using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Engine;
using Microsoft.UI.Xaml;

namespace DriverLift.App;

/// <summary>One device in the result list.</summary>
public sealed partial class DeviceRow : INotifyPropertyChanged
{
    private bool _isSelected;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when the user ticks or unticks the row.</summary>
    internal event EventHandler? SelectionChanged;

    public required string Name { get; init; }

    public required string Versions { get; init; }

    public string Source { get; init; } = "";

    public string Note { get; init; } = "";

    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public required string Details { get; init; }

    public bool IsSelectable { get; init; }

    public Visibility CheckBoxVisibility => IsSelectable ? Visibility.Visible : Visibility.Collapsed;

    internal ResultSection Section { get; init; }

    /// <summary>The update to install when selected; null for rows without an offer.</summary>
    internal DeviceUpdateCheck? Check { get; init; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value && (IsSelectable || !value))
            {
                _isSelected = value;
                OnPropertyChanged();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Rows for every listed device of a check, grouped by section in display order. Empty sections are left out.</summary>
    internal static List<ResultGroup> Build(CheckRun run, IReadOnlyList<Device> present)
    {
        var groups = new Dictionary<ResultSection, List<DeviceRow>>();
        foreach (var result in run.Results)
        {
            if (ResultSections.Classify(result) is not { } section)
            {
                continue;
            }

            var row = Create(result, section, present);
            if (!groups.TryGetValue(section, out var rows))
            {
                groups[section] = rows = [];
            }

            rows.Add(row);
        }

        return [.. groups
            .OrderBy(g => g.Key)
            .Select(g => new ResultGroup(g.Key, [.. g.Value.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)]))];
    }

    private static DeviceRow Create(DeviceResult result, ResultSection section, IReadOnlyList<Device> present)
    {
        var device = result.Device;
        var installed = device.Driver is { } d ? $"{d.Version ?? "?"} ({Date(d.Date)})" : Strings.Get("Row_NoDriver");
        var offer = result.Check?.Best;
        string note = "";
        bool selectable = offer is not null;
        if (offer is not null && InstallPlan.SharingId(device, offer.MatchedId, present).Count is > 0 and var shared)
        {
            // WHY not selectable: Windows would put the new driver on the other devices too, without a backup.
            note = Strings.Format("Row_SharedId", shared);
            selectable = false;
        }
        else if (section == ResultSection.Optional)
        {
            note = Strings.Get("Row_ManualOnly");
        }
        else if (section is ResultSection.MissingDriver or ResultSection.NoDriverFound)
        {
            note = device.StatusText;
            if (result.Error is not null)
            {
                note += ". " + Strings.Format("Row_CheckFailed", result.Error);
            }
            else if (result.NotChecked)
            {
                note += ". " + Strings.Get("Row_NotChecked");
            }
        }

        var row = new DeviceRow
        {
            Name = device.DisplayName,
            Versions = offer is null ? installed : $"{installed}  ->  {offer.Candidate.Version} ({Date(offer.Candidate.Date)})",
            Source = offer is null ? "" : string.Join("  |  ", new[] { offer.Candidate.Source, Size(offer.Candidate.SizeBytes) }.Where(s => s.Length > 0)),
            Note = note,
            Details = DetailsOf(device, offer),
            IsSelectable = selectable,
            Section = section,
            Check = offer is null ? null : result.Check,
        };
        row._isSelected = selectable && ResultSections.SelectedByDefault(section);
        return row;
    }

    private static string DetailsOf(Device device, DriverOffer? offer)
    {
        var lines = new List<string>
        {
            $"{Strings.Get("Details_Device")}: {device.InstanceId}",
            $"{Strings.Get("Details_Class")}: {device.ClassDescription ?? device.ClassName ?? "?"}",
        };
        if (device.Driver is { } d)
        {
            lines.Add($"{Strings.Get("Details_Installed")}: {d.Provider ?? "?"}, {d.InfPath ?? "?"}, {d.MatchingDeviceId ?? "?"}");
        }

        if (offer is not null)
        {
            lines.Add($"{Strings.Get("Details_Package")}: {offer.Candidate.Title}");
            lines.Add($"{Strings.Get("Details_MatchedId")}: {offer.MatchedId}");
            lines.Add($"{Strings.Get("Details_Update")}: {offer.Candidate.Source} {offer.Candidate.Id}");
        }

        return string.Join('\n', lines);
    }

    private static string Date(DateOnly? date) => date?.ToString("d", CultureInfo.CurrentCulture) ?? "?";

    private static string Size(long? bytes) => bytes switch
    {
        null => "",
        < 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes.Value / 1024.0:0} KB"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{bytes.Value / (1024.0 * 1024):0.0} MB"),
    };
}

/// <summary>One section of the result list.</summary>
public sealed class ResultGroup(ResultSection section, List<DeviceRow> rows)
{
    internal ResultSection Section { get; } = section;

    public ObservableCollection<DeviceRow> Rows { get; } = [.. rows];

    public string Header => $"{Strings.Get("Section_" + Section)} ({Rows.Count})";

    /// <summary>"Up to date" starts collapsed; it is long and needs no action.</summary>
    public bool IsExpanded => Section != ResultSection.UpToDate;
}
