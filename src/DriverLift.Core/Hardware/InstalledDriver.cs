namespace DriverLift.Core.Hardware;

/// <summary>The driver currently installed on a device (<c>DEVPKEY_Device_Driver*</c> properties).</summary>
public sealed record InstalledDriver
{
    /// <summary>Version from the INF <c>DriverVer</c>, e.g. <c>31.0.101.5186</c>.</summary>
    public string? Version { get; init; }

    /// <summary>Date from the INF <c>DriverVer</c>.</summary>
    public DateOnly? Date { get; init; }

    public string? Provider { get; init; }

    /// <summary>INF name in the driver store, e.g. <c>oem42.inf</c>.</summary>
    public string? InfPath { get; init; }

    public string? InfSection { get; init; }

    /// <summary>The hardware or compatible ID the installed driver matched on.</summary>
    public string? MatchingDeviceId { get; init; }

    /// <summary>PnP rank of the installed driver. Lower is a better match.</summary>
    public uint? Rank { get; init; }
}
