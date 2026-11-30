using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;

namespace DriverLift.Windows.Trust;

/// <summary>A package that passed every check, ready to install.</summary>
/// <param name="InfPath">Full path of the INF to install, inside the admin-only package folder.</param>
/// <param name="Offer">The offer as re-ranked from the INF itself.</param>
public sealed record VerifiedPackage(string InfPath, DriverOffer Offer, string PackageDirectory);

/// <summary>
/// The full check of a downloaded CAB before installing it: the CAB's signature and signer, safe extraction, the INF
/// that fits the device (<see cref="PackageCheck"/>), the catalog's signature and signer, and catalog coverage of the
/// INF and every file it lists. Any failure throws and nothing of the package is used.
/// </summary>
public static class PackageVerifier
{
    /// <summary>WHY a limit: a package with hundreds of INFs is not a driver package, and each one is parsed.</summary>
    private const int MaxInfs = 64;

    /// <param name="packageDirectory">A new, empty, admin-only folder to extract into.</param>
    /// <exception cref="PackageVerificationException">Any check failed.</exception>
    public static VerifiedPackage Verify(
        string cabinetPath,
        string packageDirectory,
        Device device,
        DriverOffer offer,
        TargetPlatform platform,
        ExpectedSigner signer)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(offer);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(signer);

        RequireSigner(SignatureVerifier.VerifyFile(cabinetPath), signer, Path.GetFileName(cabinetPath));
        var files = CabinetExtractor.Extract(cabinetPath, packageDirectory);

        var infNames = files.Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).ToList();
        if (infNames.Count is 0 or > MaxInfs)
        {
            throw new PackageVerificationException($"The package has {infNames.Count} INF files.");
        }

        var infs = new List<PackageInf>();
        var unreadable = new List<string>();
        foreach (string name in infNames)
        {
            try
            {
                infs.Add(PackageInf.Read(name, DriverInf.Load(Path.Combine(packageDirectory, name)), platform));
            }
            catch (InfFormatException ex)
            {
                // Another INF in the package may be the one for this device; an unreadable one is only fatal if
                // none fits (reported below).
                unreadable.Add($"{name}: {ex.Message}");
            }
        }

        var choice = PackageCheck.Choose(infs, files, device, offer, platform, out string? reason)
            ?? throw new PackageVerificationException(unreadable.Count == 0 ? reason! : $"{reason}; unreadable: {string.Join("; ", unreadable)}");

        VerifyCoverage(packageDirectory, choice.Inf, signer);
        return new VerifiedPackage(Path.Combine(packageDirectory, choice.Inf.RelativePath), choice.Offer, packageDirectory);
    }

    /// <summary>
    /// Reads every INF among <paramref name="files"/> (relative to <paramref name="packageDirectory"/>). An INF that
    /// can't be read lands in <paramref name="unreadable"/> (path to reason); it fails the package only if it is one
    /// the install needs, which the caller decides.
    /// </summary>
    /// <exception cref="PackageVerificationException">No INF, or too many.</exception>
    public static IReadOnlyList<PackageInf> ReadInfs(string packageDirectory, IEnumerable<string> files, TargetPlatform platform, out IReadOnlyDictionary<string, string> unreadable)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(platform);
        var infNames = files.Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)).ToList();
        if (infNames.Count is 0 or > MaxInfs)
        {
            throw new PackageVerificationException($"The package has {infNames.Count} INF files.");
        }

        var infs = new List<PackageInf>(infNames.Count);
        var failed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in infNames)
        {
            try
            {
                infs.Add(PackageInf.Read(name, DriverInf.Load(Path.Combine(packageDirectory, name)), platform));
            }
            catch (InfFormatException ex)
            {
                failed[name.Replace('/', '\\')] = ex.Message;
            }
        }

        unreadable = failed;
        return infs;
    }

    /// <summary>
    /// The INF's catalog is signed by <paramref name="signer"/> and covers the INF and every file the INF lists.
    /// WHY every file: Windows copies exactly these into the driver store, so nothing unsigned gets installed.
    /// </summary>
    /// <exception cref="PackageVerificationException">No catalog named, a bad signature, or a file the catalog doesn't cover.</exception>
    public static void VerifyCoverage(string packageDirectory, PackageInf inf, ExpectedSigner signer)
    {
        ArgumentNullException.ThrowIfNull(inf);
        ArgumentNullException.ThrowIfNull(signer);
        if (inf.CatalogFile is null)
        {
            throw new PackageVerificationException($"{inf.RelativePath} names no catalog file, so it can't be signed");
        }

        string catalog = Path.Combine(packageDirectory, inf.CatalogFile);
        RequireSigner(SignatureVerifier.VerifyFile(catalog), signer, inf.CatalogFile);
        foreach (string member in inf.SourceFiles.Prepend(inf.RelativePath))
        {
            var check = SignatureVerifier.VerifyCatalogMember(catalog, Path.Combine(packageDirectory, member));
            if (!check.IsTrusted)
            {
                throw new PackageVerificationException($"{member} is not covered by {inf.CatalogFile}: {check.Describe()}");
            }

            // WHY check the signer here too: the catalog check verifies the catalog signature again, and both
            // must be the same expected signer.
            RequireSigner(check, signer, member);
        }
    }

    private static void RequireSigner(SignatureCheck check, ExpectedSigner signer, string what)
    {
        if (!check.IsTrusted)
        {
            throw new PackageVerificationException($"{what}: {check.Describe()}");
        }

        if (signer.Mismatch(check.Chain) is { } mismatch)
        {
            throw new PackageVerificationException($"{what}: {mismatch}");
        }
    }
}
