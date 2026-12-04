using System.Net;
using DriverLift.Core.Drivers;
using DriverLift.Core.Inf;
using DriverLift.Sources.Gpu;

namespace DriverLift.Sources.Oem;

/// <summary>What a Lenovo catalog gave: the candidates, and how many descriptors had to be skipped.</summary>
public sealed record LenovoLoad(IReadOnlyList<DriverCandidate> Candidates, int Descriptors, int SkippedDescriptors);

/// <summary>Fetches a Lenovo model's catalog and its package descriptors (<see cref="LenovoCatalog"/>).</summary>
public static class LenovoSource
{
    /// <summary>WHY 4: a catalog lists ~50 packages, each one small descriptor; a few at a time keeps the check quick without hammering Lenovo's server.</summary>
    public const int MaxParallel = 4;

    /// <summary>
    /// The driver candidates of the model's catalog, or null when Lenovo has no catalog for the machine type on this
    /// Windows version (404). A descriptor that can't be fetched or doesn't match the catalog's SHA-256 (Lenovo's guide
    /// notes the catalog and the files can be briefly out of step while the catalog is refreshed) is skipped and
    /// counted and logged; only when every descriptor fails is the whole catalog a failure.
    /// </summary>
    /// <param name="biosVersion">The SMBIOS BIOS version, for the descriptors' BIOS conditions; null when unknown.</param>
    /// <param name="deviceIds">The hardware IDs of the scanned devices.</param>
    /// <param name="handler">For tests; null = a real HTTPS connection.</param>
    /// <exception cref="SourceException">The catalog couldn't be fetched or read, or no descriptor could.</exception>
    public static async Task<LenovoLoad?> LoadAsync(
        string machineType,
        TargetPlatform platform,
        string? biosVersion,
        IReadOnlyCollection<string> deviceIds,
        Action<string>? log,
        CancellationToken ct,
        HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(deviceIds);
        if (LenovoCatalog.CatalogUri(machineType, platform) is not { } catalogUri)
        {
            return null;
        }

        using var http = new VendorHttpClient(LenovoCatalog.SourceName, LenovoCatalog.Hosts, LenovoCatalog.MaxCatalogBytes, handler, log: log);
        var packages = await http.GetBytesAsync(
            catalogUri,
            (status, body) => status == HttpStatusCode.NotFound ? null : LenovoCatalog.Packages(new MemoryStream(body, writable: false)),
            ct,
            parseNotFound: true).ConfigureAwait(false);
        if (packages is null)
        {
            return null;
        }

        using var gate = new SemaphoreSlim(MaxParallel);
        var results = await Task.WhenAll(packages.Select(async package =>
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await http.GetBytesAsync(
                    package.Descriptor,
                    (_, body) => LenovoCatalog.Candidates(body, package, platform, biosVersion, deviceIds),
                    ct).ConfigureAwait(false);
            }
            catch (SourceException ex)
            {
                log?.Invoke($"{LenovoCatalog.SourceName}: skipped {package.Descriptor}: {ex.Message}");
                return null;
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        if (packages.Count > 0 && results.All(r => r is null))
        {
            throw new SourceException($"None of the {packages.Count} Lenovo package descriptors could be read.");
        }

        return new LenovoLoad([.. results.Where(r => r is not null).SelectMany(r => r!)], packages.Count, results.Count(r => r is null));
    }
}
