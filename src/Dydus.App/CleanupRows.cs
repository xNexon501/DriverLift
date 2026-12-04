using System.Globalization;
using Dydus.Core.DriverPackages;

namespace Dydus.App;

/// <summary>One old driver package on the Tools tab, with a checkbox.</summary>
public sealed class CleanupRow
{
    public CleanupRow(CleanupCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Candidate = candidate;
        var package = candidate.Package;
        var inf = package.Inf;

        // WHY packages for devices that are not connected start unchecked: the user asks for those on purpose.
        Selected = candidate.Reason == CleanupReason.OlderVersion;
        Name = package.OriginalName;
        Reason = candidate.Reason == CleanupReason.OlderVersion
            ? Strings.Format("Cleanup_ReasonOlder", candidate.Newer!.Inf.DriverVersion?.ToString() ?? "")
            : Strings.Format("Cleanup_ReasonNotConnected", string.Join(", ", candidate.NotConnectedDevices.Select(d => d.DisplayName).Distinct()));
        Details = string.Join("  |  ", new[]
        {
            inf.Provider,
            inf.Class,
            inf.DriverVersion?.ToString(),
            inf.DriverDate?.ToString("d", CultureInfo.CurrentCulture),
            package.PublishedName,
        }.Where(s => !string.IsNullOrWhiteSpace(s)));
        Size = package.Size is { } bytes ? StoreCleanup.FormatSize(bytes, CultureInfo.CurrentCulture) : Strings.Get("Cleanup_SizeUnknown");
    }

    public CleanupCandidate Candidate { get; }

    /// <summary>Bound two-way to the row's checkbox.</summary>
    public bool? Selected { get; set; }

    public string Name { get; }

    public string Reason { get; }

    public string Details { get; }

    public string Size { get; }
}
