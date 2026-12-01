using DriverLift.Core.Gpu;
using DriverLift.Core.Hardware;
using DriverLift.Core.History;
using DriverLift.Sources;
using DriverLift.Sources.Gpu;
using DriverLift.Windows;

namespace DriverLift.Engine;

/// <summary>Which release channel to look up per vendor.</summary>
public sealed record GpuChannels(GpuChannel Nvidia = GpuChannel.GameReady, GpuChannel Amd = GpuChannel.Recommended)
{
    /// <exception cref="ArgumentException">A vendor without a source (Intel for now).</exception>
    public GpuChannel For(GpuVendor vendor) => vendor switch
    {
        GpuVendor.Nvidia => Nvidia,
        GpuVendor.Amd => Amd,
        _ => throw new ArgumentException($"No driver source for {vendor} graphics.", nameof(vendor)),
    };
}

/// <summary>One GPU and what its vendor offers for it.</summary>
/// <param name="Offer">The vendor's newest package on the channel; null when there is none or the lookup failed.</param>
/// <param name="State">Null when there is no offer.</param>
/// <param name="AmdReleaseVersion">AMD only: the installed release from the driver key, see <see cref="GpuUpdateRule"/>.</param>
/// <param name="Error">Why there is no answer (lookup failed, vendor not supported).</param>
/// <param name="EarlierAttempt">With <see cref="GpuUpdateState.NotAnUpdateForThisCard"/>: the history entry of the attempt that showed it.</param>
public sealed record GpuCheck(GpuDevice Gpu, GpuChannel? Channel, GpuDriverOffer? Offer, GpuUpdateState? State, string? AmdReleaseVersion, string? Error, HistoryEntry? EarlierAttempt = null)
{
    /// <summary>The offer may be installed: an update, or the vendor's package for a card without its vendor's driver.</summary>
    public bool HasUpdate => Offer is not null && Offered(State);

    /// <summary>States in which the vendor's package is offered.</summary>
    public static bool Offered(GpuUpdateState? state) => state is GpuUpdateState.UpdateAvailable or GpuUpdateState.NotInstalled;
}

/// <summary>Finds the GPUs among scanned devices and asks each vendor for its newest package.</summary>
public static class GpuChecker
{
    /// <summary>Value in the AMD GPU's driver key that holds the installed release (dev PC: <c>25.10.45.29-261112a-...</c>).</summary>
    public const string AmdReleaseValue = "ReleaseVersion";

    /// <summary>Shown for an Intel GPU: no Intel graphics source exists yet.</summary>
    public const string IntelNotSupported = "Intel graphics drivers are not supported yet.";

    /// <param name="history">The install history, to leave out releases an earlier attempt showed are no update (see
    /// <see cref="EarlierRefusal"/>); null when it can't be read (not elevated).</param>
    public static async Task<IReadOnlyList<GpuCheck>> CheckAsync(IReadOnlyList<Device> devices, GpuChannels channels, InstallHistory? history, Action<string>? log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(channels);
        var gpus = GpuDevices.Find(devices);
        if (gpus.Count == 0)
        {
            return [];
        }

        int build = SystemInfoReader.Read().OsBuild;
        using var nvidia = new NvidiaSource(build, PowerInfo.IsLaptop(), log);
        using var amd = new AmdSource(log);
        var checks = new List<GpuCheck>(gpus.Count);
        foreach (var gpu in gpus)
        {
            IGpuDriverSource? source = gpu.Vendor switch
            {
                GpuVendor.Nvidia => nvidia,
                GpuVendor.Amd => amd,
                _ => null,
            };
            checks.Add(source is null
                ? new GpuCheck(gpu, null, null, null, null, IntelNotSupported)
                : await CheckOneAsync(source, gpu, channels.For(gpu.Vendor), history, ct).ConfigureAwait(false));
        }

        return checks;
    }

    /// <summary>
    /// Compares an offer with the GPU as it is now (a fresh scan entry and a fresh read of the driver key). WHY a
    /// separate step: the update runs it again right before installing, since the driver may have changed meanwhile.
    /// </summary>
    public static GpuCheck Evaluate(GpuDevice gpu, GpuChannel channel, GpuDriverOffer offer, InstallHistory? history)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(offer);
        string? release = gpu.Vendor == GpuVendor.Amd ? DriverKey.ReadString(gpu.Device.InstanceId, AmdReleaseValue) : null;
        var state = GpuUpdateRule.Evaluate(offer, gpu.Device, release);
        var earlier = GpuCheck.Offered(state) && history is not null ? EarlierRefusal.Find(history.Entries, gpu.Device, offer) : null;
        return earlier is null
            ? new GpuCheck(gpu, channel, offer, state, release, null)
            : new GpuCheck(gpu, channel, offer, GpuUpdateState.NotAnUpdateForThisCard, release, null, earlier);
    }

    private static async Task<GpuCheck> CheckOneAsync(IGpuDriverSource source, GpuDevice gpu, GpuChannel channel, InstallHistory? history, CancellationToken ct)
    {
        GpuDriverOffer? offer;
        try
        {
            offer = await source.FindOfferAsync(gpu.Id, channel, ct).ConfigureAwait(false);
        }
        catch (SourceException ex)
        {
            return new GpuCheck(gpu, channel, null, null, null, ex.Message);
        }

        return offer is null
            ? new GpuCheck(gpu, channel, null, null, null, null)
            : Evaluate(gpu, channel, offer, history);
    }
}
