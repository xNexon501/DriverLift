namespace DriverLift.Core.Drivers;

/// <summary>
/// Where to download a driver package from and what it must hash to. Built by a source from its own
/// metadata; the downloader refuses anything that doesn't match.
/// </summary>
/// <param name="Url">HTTPS URL on one of the source's allowlisted hosts.</param>
/// <param name="FileName">Plain file name for the downloaded file (no directories).</param>
/// <param name="Sha256">Expected SHA-256 of the file (32 bytes). A package needs this, <see cref="Sha512"/> or <see cref="Md5"/>, unless it is <see cref="SignerOnly"/>.</param>
/// <param name="Sha1">Expected SHA-1 (20 bytes), checked as well when the source gives it.</param>
public sealed record PackageDownload(Uri Url, string FileName, byte[]? Sha256, byte[]? Sha1)
{
    /// <summary>Expected SHA-512 (64 bytes), checked when the source publishes one (Intel's Download Center does).</summary>
    public byte[]? Sha512 { get; init; }

    /// <summary>
    /// Expected MD5 (16 bytes). Only Acer's driver packs use it as their only hash, because Acer's catalog gives no
    /// other. WHY acceptable there: MD5 only guards against a damaged download; the trust comes from HTTPS to Acer's
    /// host, nothing in such a pack is ever run, and every INF installed from it must be covered by Microsoft's WHQL
    /// signature.
    /// </summary>
    public byte[]? Md5 { get; init; }

    /// <summary>
    /// The source publishes no hash for this file (NVIDIA and AMD installers). The downloader then accepts it without
    /// one, so the caller MUST check its Authenticode signature against the vendor's expected signer before using it.
    /// </summary>
    public bool SignerOnly { get; init; }

    /// <summary>
    /// Sent as the Referer header. AMD's download server answers a request without <c>https://www.amd.com/</c> with a
    /// redirect to a "download incomplete" web page instead of the file.
    /// </summary>
    public Uri? Referer { get; init; }
}
