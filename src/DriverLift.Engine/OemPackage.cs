using DriverLift.Core.DriverPackages;
using DriverLift.Core.Drivers;
using DriverLift.Core.Hardware;
using DriverLift.Core.Inf;
using DriverLift.Windows.Trust;

namespace DriverLift.Engine;

/// <summary>
/// A PC maker's driver package (a Dell Update Package or an HP SoftPaq), used without running it: the package's own installer
/// and the catalog's install command never run. The archive inside the verified, maker-signed EXE is unpacked into
/// the admin-only work folder, and the INF for the device goes in the Windows PnP way, like any other driver update.
/// </summary>
internal static class OemPackage
{
    /// <summary>
    /// WHY more than for catalog packages: a maker's package for a platform family carries one small INF per chip
    /// variant (Dell's Intel Serial IO package: 35). Each INF is parsed, so there still is a limit.
    /// </summary>
    public const int MaxInfs = 1024;

    /// <summary>
    /// Verifies the downloaded package and picks the INF for <paramref name="device"/> as a fresh scan sees it. Null
    /// with <paramref name="notAnUpdate"/> set when the package has no driver for the device that ranks above the
    /// installed one (the INF decides, not the catalog), or no INF in the package names the device at all.
    /// </summary>
    /// <exception cref="PackageVerificationException">The package can't be used; the message says why.</exception>
    /// <exception cref="IOException">Unpacking failed for a local reason (e.g. the disk is full).</exception>
    /// <exception cref="UnauthorizedAccessException">Writing the unpacked files was denied.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public static VerifiedPackage? Prepare(
        string installerPath,
        string packageDirectory,
        Device device,
        DriverOffer offer,
        TargetPlatform platform,
        CancellationToken ct,
        out string? notAnUpdate)
    {
        notAnUpdate = null;
        string source = offer.Candidate.Source;
        string name = Path.GetFileName(installerPath);

        // WHY held open from before the signature check until the archive is unpacked: nothing can change the file
        // in between, so what is unpacked is what was verified.
        using var installer = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var check = SignatureVerifier.VerifyFile(installerPath);
        if (!check.IsTrusted)
        {
            throw new PackageVerificationException($"{name}: {check.Describe()}");
        }

        if (ExpectedSigner.MismatchAll(OemCatalogs.PackageSigners(source), check.Chain) is { } mismatch)
        {
            throw new PackageVerificationException($"{name}: {mismatch}");
        }

        var files = SelfExtractingArchive.ExtractAll(installer, packageDirectory, ct);
        var infs = PackageVerifier.ReadInfs(packageDirectory, files, platform, out var unreadable, MaxInfs);

        // WHY ranked again from the INFs: the catalog only proposed the package. The INF that goes in is the one the
        // package itself says is an update for the device as it is now.
        if (PackageCheck.ChooseUpdate(infs, files, device, offer.Candidate, platform, out string? reason, out bool noUpdate) is not { } choice)
        {
            // WHY not a failure when no INF that could be the device's driver names it, on any Windows: makers list
            // devices their own setup handles outside PnP (HP's Intel TXT SoftPaq is listed for ACPI\INTC1025, its INF
            // names only ACPI\INT_TGL_SINIT), or ship only an extension INF for them. Nothing is wrong with the
            // package; DriverLift just can't install that one, as it never runs the maker's setup. An INF that names
            // the device only for another Windows version stays a failure: the package doesn't fit this system.
            var ids = DriverRanker.UsableIds(device);
            bool named = infs.Where(i => PackageCheck.CanBeTheDriver(i.Inf)).Any(i => i.Inf.AllDeviceIds().Overlaps(ids));
            notAnUpdate = noUpdate ? reason
                : !named ? $"{source}'s package has no driver of its own (INF) for this device; {source}'s setup installs it, and DriverLift doesn't run that"
                : throw new PackageVerificationException(reason!);
            return null;
        }

        PackageVerifier.VerifyImported(packageDirectory, choice.Inf, infs, files, unreadable, ExpectedSigner.MicrosoftWhql, ct);
        return new VerifiedPackage(Path.Combine(packageDirectory, choice.Inf.RelativePath), choice.Offer, packageDirectory);
    }
}
