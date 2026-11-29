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

        string catalog = Path.Combine(packageDirectory, choice.Inf.CatalogFile!);
        RequireSigner(SignatureVerifier.VerifyFile(catalog), signer, choice.Inf.CatalogFile!);
        foreach (string member in choice.Inf.SourceFiles.Prepend(choice.Inf.RelativePath))
        {
            var check = SignatureVerifier.VerifyCatalogMember(catalog, Path.Combine(packageDirectory, member));
            if (!check.IsTrusted)
            {
                throw new PackageVerificationException($"{member} is not covered by {choice.Inf.CatalogFile}: {check.Describe()}");
            }

            // WHY check the signer here too: the catalog check verifies the catalog signature again, and both
            // must be the same expected signer.
            RequireSigner(check, signer, member);
        }

        return new VerifiedPackage(Path.Combine(packageDirectory, choice.Inf.RelativePath), choice.Offer, packageDirectory);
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
