using DriverLift.Core.Gpu;

namespace DriverLift.Sources.Gpu;

/// <summary>AMD's driver manifests, the ones AMD Software reads itself (see <see cref="AmdManifest"/>).</summary>
public sealed class AmdSource : IGpuDriverSource, IDisposable
{
    private readonly VendorHttpClient _client;

    public AmdSource(Action<string>? log = null)
        : this(handler: null, log)
    {
    }

    internal AmdSource(HttpMessageHandler? handler, Action<string>? log = null)
    {
        _client = new VendorHttpClient("AMD", AmdManifest.Hosts, AmdManifest.MaxResponseBytes, handler, log: log);
    }

    public GpuVendor Vendor => GpuVendor.Amd;

    /// <summary>
    /// Walks the channel's branches in <see cref="AmdManifest.Branches"/> order and offers the first package that lists
    /// the GPU. WHY the first: a GPU is listed on one branch per channel (newest generation, maintenance, legacy), and
    /// the order keeps a combined package from winning if AMD ever lists a GPU twice.
    /// </summary>
    public async Task<GpuDriverOffer?> FindOfferAsync(PciDeviceId gpu, GpuChannel channel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        if (gpu.Vendor != GpuVendor.Amd)
        {
            throw new ArgumentException("Not an AMD device.", nameof(gpu));
        }

        var branches = AmdManifest.Branches(channel);
        var index = await _client.GetAsync(AmdManifest.IndexUri, AmdManifest.ParseIndex, cancellationToken).ConfigureAwait(false);
        foreach (string branch in branches)
        {
            if (!index.TryGetValue(branch, out var url))
            {
                continue;
            }

            var packages = await _client.GetAsync(url, AmdManifest.ParseBranch, cancellationToken).ConfigureAwait(false);
            if (packages.FirstOrDefault(p => AmdManifest.Supports(p, gpu)) is { } package)
            {
                return AmdManifest.ToOffer(package, channel);
            }
        }

        return null;
    }

    public void Dispose() => _client.Dispose();
}
