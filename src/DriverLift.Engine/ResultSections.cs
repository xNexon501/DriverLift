using DriverLift.Core.Hardware;

namespace DriverLift.Engine;

/// <summary>The groups the app shows check results in, in display order.</summary>
public enum ResultSection
{
    /// <summary>The device has a driver problem (e.g. code 28) and an update exists. Selected by default.</summary>
    MissingDriver,

    /// <summary>A regular update. Selected by default.</summary>
    Recommended,

    /// <summary>Manual-only updates (storage controllers). Never selected by default.</summary>
    Optional,

    /// <summary>Matching drivers were found, none newer. Shown collapsed.</summary>
    UpToDate,

    /// <summary>The device has a driver problem and no source offered a driver. Shown without a checkbox.</summary>
    NoDriverFound,
}

public static class ResultSections
{
    /// <summary>
    /// The section a device belongs in, or null when it isn't listed: a working device no source had anything
    /// for (most devices; they only count in the summary).
    /// </summary>
    public static ResultSection? Classify(DeviceResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool driverProblem = ProblemCodes.IsDriverProblem(result.Device.ProblemCode);
        return result.Status switch
        {
            DeviceStatus.UpdateAvailable when result.Check!.ManualOnly => ResultSection.Optional,
            DeviceStatus.UpdateAvailable when driverProblem => ResultSection.MissingDriver,
            DeviceStatus.UpdateAvailable => ResultSection.Recommended,
            _ when driverProblem => ResultSection.NoDriverFound,
            DeviceStatus.UpToDate => ResultSection.UpToDate,
            _ => null,
        };
    }

    /// <summary>Whether updates in this section start out selected.</summary>
    public static bool SelectedByDefault(ResultSection section) => section is ResultSection.MissingDriver or ResultSection.Recommended;
}
