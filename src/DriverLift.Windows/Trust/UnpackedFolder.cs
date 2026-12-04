namespace DriverLift.Windows.Trust;

/// <summary>The files a vendor's own unpacker left in a folder, checked before anything in it is read.</summary>
public static class UnpackedFolder
{
    /// <summary>
    /// The files below <paramref name="root"/>, relative to it, in the same form and under the same limits as
    /// <see cref="SelfExtractingArchive.ExtractAll"/> returns. WHY the checks: DriverLift didn't write these files
    /// itself, so a link (which could point the INF reading or the PnP import at another place) or an oversized result
    /// is refused instead of being followed.
    /// </summary>
    /// <exception cref="PackageVerificationException">A link, or more than the archive limits.</exception>
    public static IReadOnlyList<string> List(string root, string packageName)
    {
        string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new PackageVerificationException($"The folder {packageName} was unpacked into is a link: {dir}");
        }

        var files = new List<string>();
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", options))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new PackageVerificationException($"Unpacked package {packageName} contains a link: {entry.FullName}");
            }

            if (entry is FileInfo file)
            {
                files.Add(file.FullName[dir.Length..]);
                total += file.Length;
                if (files.Count > SelfExtractingArchive.MaxFiles || total > SelfExtractingArchive.MaxTotalBytes)
                {
                    throw new PackageVerificationException(
                        $"Unpacked package {packageName} is larger than {SelfExtractingArchive.MaxFiles} files or {SelfExtractingArchive.MaxTotalBytes} bytes.");
                }
            }
        }

        return [.. files.Order(StringComparer.OrdinalIgnoreCase)];
    }
}
