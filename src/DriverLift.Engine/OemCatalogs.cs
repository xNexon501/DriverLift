using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Sources;
using DriverLift.Sources.Download;
using DriverLift.Sources.Oem;
using DriverLift.Windows;
using DriverLift.Windows.Trust;

namespace DriverLift.Engine;

/// <summary>The driver packages the PC maker lists for this model, as candidates for the ranker.</summary>
/// <param name="Model">The maker's name for the model, e.g. "XPS 13 9340".</param>
public sealed record OemCatalog(string Source, string Model, IReadOnlyList<DriverCandidate> Candidates);

/// <summary>
/// The PC makers' own driver catalogs (Dell so far): which maker and model this PC is, fetching and checking the
/// model's catalog, and, per source, where its packages may come from and who must have signed them.
/// </summary>
public static class OemCatalogs
{
    /// <summary>WHY 16 MiB: Dell's index CAB was 0.45 MB and a model's catalog CAB 0.25 MB (2026-12-01).</summary>
    private const long MaxCatalogBytes = 16L << 20;

    private static readonly TimeSpan _catalogTimeout = TimeSpan.FromMinutes(3);

    /// <summary>True for a source whose packages come straight from its catalog (<see cref="DriverCandidate.Download"/>).</summary>
    public static bool IsOemSource(string source) => source == DellCatalog.SourceName;

    /// <summary>Hosts a source's packages may be downloaded from (every redirect hop included).</summary>
    internal static IReadOnlySet<string> Hosts(string source) => source switch
    {
        DellCatalog.SourceName => DellCatalog.Hosts,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a PC maker's catalog."),
    };

    /// <summary>
    /// Who may have signed a source's packages. WHY two for Dell: its catalogs still list packages signed before Dell
    /// moved to the "Dell Technologies Inc." certificate.
    /// </summary>
    internal static IReadOnlyList<ExpectedSigner> PackageSigners(string source) => source switch
    {
        DellCatalog.SourceName => [ExpectedSigner.Dell, ExpectedSigner.DellLegacy],
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "Not a PC maker's catalog."),
    };

    /// <summary>
    /// The catalog of this PC's model, or null when the PC isn't from a maker DriverLift reads (or SMBIOS lacks the model
    /// key) or the maker lists no catalog for the model.
    /// </summary>
    /// <param name="system">The PC the dump describes (a saved dump from another PC works too: the catalog is public).</param>
    /// <exception cref="SourceException">The catalog couldn't be fetched, wasn't signed as expected, or can't be read.</exception>
    public static async Task<OemCatalog?> LoadAsync(SystemInfo system, TargetPlatform platform, Action<string>? log, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(platform);
        if (OemMachine.From(system) is not { Vendor: OemVendor.Dell } machine)
        {
            return null;
        }

        // WHY admin-only when elevated: the update that follows in the same process installs what this catalog names,
        // so nothing else may swap the unpacked XML between the signature check and reading it.
        var work = Elevation.IsElevated() ? SecureDirectory.CreateUnique("work") : Directory.CreateTempSubdirectory("driverlift-");
        try
        {
            using var downloader = new PackageDownloader(DellCatalog.Hosts, maxBytes: MaxCatalogBytes, totalTimeout: _catalogTimeout);

            // WHY no hash for the index: nothing names one; its Authenticode signature is checked instead.
            var indexDownload = new PackageDownload(DellCatalog.IndexUri, "CatalogIndexPC.cab", null, null) { SignerOnly = true };
            log?.Invoke($"{DellCatalog.SourceName}: fetching {DellCatalog.IndexUri}");
            DellPlatformCatalog? platformCatalog;
            using (var index = await FetchXmlAsync(downloader, indexDownload, work.FullName, "index", ct).ConfigureAwait(false))
            {
                platformCatalog = DellCatalog.FindPlatform(index, machine.Id);
            }

            if (platformCatalog is null)
            {
                log?.Invoke($"{DellCatalog.SourceName}: no catalog for system {machine.Id}");
                return null;
            }

            log?.Invoke($"{DellCatalog.SourceName}: fetching {platformCatalog.Download.Url} ({platformCatalog.Model})");
            using var model = await FetchXmlAsync(downloader, platformCatalog.Download, work.FullName, "model", ct).ConfigureAwait(false);
            var candidates = DellCatalog.Candidates(model, machine.Id, platform);
            log?.Invoke($"{DellCatalog.SourceName}: {candidates.Count} driver entries for {platformCatalog.Model}");
            return new OemCatalog(DellCatalog.SourceName, platformCatalog.Model, candidates);
        }
        catch (Exception ex) when (ex is PackageDownloadException or PackageVerificationException or IOException or UnauthorizedAccessException)
        {
            throw new SourceException($"{DellCatalog.SourceName} catalog: {ex.Message}", ex);
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"Could not delete {work.FullName}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Downloads a catalog CAB, checks its Dell signature, unpacks its one file and opens it for reading. The returned
    /// stream holds the file open without sharing write access, so it can't change while it is read.
    /// </summary>
    private static async Task<FileStream> FetchXmlAsync(PackageDownloader downloader, PackageDownload download, string work, string name, CancellationToken ct)
    {
        string dir = Directory.CreateDirectory(Path.Combine(work, name)).FullName;
        string cab = await downloader.DownloadAsync(download, dir, ct).ConfigureAwait(false);
        using (var held = new FileStream(cab, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var check = SignatureVerifier.VerifyFile(cab);
            if (!check.IsTrusted)
            {
                throw new PackageVerificationException($"{download.FileName}: {check.Describe()}");
            }

            if (ExpectedSigner.Dell.Mismatch(check.Chain) is { } mismatch)
            {
                throw new PackageVerificationException($"{download.FileName}: {mismatch}");
            }

            string unpacked = Directory.CreateDirectory(Path.Combine(dir, "x")).FullName;
            var files = CabinetExtractor.Extract(cab, unpacked);
            if (files.Count != 1)
            {
                throw new PackageVerificationException($"{download.FileName} holds {files.Count} files, expected one catalog.");
            }

            return new FileStream(Path.Combine(unpacked, files[0]), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
    }
}
