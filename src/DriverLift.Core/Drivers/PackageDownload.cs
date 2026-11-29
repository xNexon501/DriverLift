namespace DriverLift.Core.Drivers;

/// <summary>
/// Where to download a driver package from and what it must hash to. Built by a source from its own
/// metadata; the downloader refuses anything that doesn't match.
/// </summary>
/// <param name="Url">HTTPS URL on one of the source's allowlisted hosts.</param>
/// <param name="FileName">Plain file name for the downloaded file (no directories).</param>
/// <param name="Sha256">Expected SHA-256 of the file (32 bytes). Required: a package without it is never installed.</param>
/// <param name="Sha1">Expected SHA-1 (20 bytes), checked as well when the source gives it.</param>
public sealed record PackageDownload(Uri Url, string FileName, byte[] Sha256, byte[]? Sha1);
