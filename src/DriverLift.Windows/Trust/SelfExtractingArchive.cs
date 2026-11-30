using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Compressors.Xz;
using SharpCompress.Readers;

namespace DriverLift.Windows.Trust;

/// <summary>
/// Reads selected folders out of a vendor's signed self-extracting installer: a PE file with a 7z archive appended
/// after its last section (AMD's and NVIDIA's driver packages). Used instead of running the installer, so only the
/// driver gets installed. Run it only on a file that already passed WinVerifyTrust and the expected signer check
/// and is held open so nobody can change it: Authenticode covers the appended archive, so that check covers it too.
/// </summary>
public static class SelfExtractingArchive
{
    public const int MaxFiles = 10_000;

    /// <summary>Uncompressed, the selected folders. WHY 4 GiB: NVIDIA's display driver folder alone unpacks to 3.1 GB.</summary>
    public const long MaxTotalBytes = 4L << 30;

    /// <summary>
    /// Uncompressed, the whole archive. WHY a separate limit: in a solid archive the files we skip are decoded too,
    /// to reach the ones we want. The packages seen so far are 2.9 GB (AMD) and about 4 GB (NVIDIA).
    /// </summary>
    public const long MaxArchiveBytes = 16L << 30;

    /// <summary>Marks an exception that came from writing the output (disk full, access denied), not from the package.</summary>
    private const string OutputFailure = "DriverLift.ExtractionOutputFailure";

    private static ReadOnlySpan<byte> SevenZipSignature => [(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C];

    private const int SignatureHeaderSize = 32;
    private const int SecurityDirectoryIndex = 4;

    /// <summary>
    /// Extracts every file below the given archive folders (e.g. <c>Packages/Drivers/Display</c>, either slash,
    /// case-insensitive) into <paramref name="targetDirectory"/>, an existing empty folder, keeping the archive's
    /// relative paths. Returns the extracted files as paths relative to that folder. A folder that the archive
    /// doesn't have yields no files; the caller decides whether that is an error. On failure or cancellation the
    /// folder may hold part of the files; the caller deletes it.
    /// </summary>
    /// <exception cref="PackageVerificationException">Not an archive we accept, a bad name, a limit exceeded, or the data is broken.</exception>
    /// <exception cref="IOException">Writing the output failed (e.g. the disk is full): a local problem, not the package's.</exception>
    /// <exception cref="UnauthorizedAccessException">Writing the output was denied.</exception>
    public static IReadOnlyList<string> ExtractFolders(FileStream installer, IReadOnlyCollection<string> folders, string targetDirectory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(folders);
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory)) + Path.DirectorySeparatorChar;
        if (Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new PackageVerificationException($"Extraction folder is not empty: {root}");
        }

        string[] prefixes = [.. folders.Select(f => f.Replace('\\', '/').Trim('/') + "/")];
        string name = Path.GetFileName(installer.Name);
        try
        {
            var (start, length) = Locate(installer.SafeFileHandle);
            using var window = new BufferedStream(new WindowStream(installer.SafeFileHandle, start, length, ct), 1 << 20);
            using var archive = SevenZipArchive.OpenArchive(window, new ReaderOptions { LeaveStreamOpen = true });
            if (archive.TotalUncompressedSize is < 0 or > MaxArchiveBytes)
            {
                throw new PackageVerificationException($"The package unpacks to more than {MaxArchiveBytes} bytes.");
            }

            using var reader = archive.ExtractAllEntries();
            var files = ExtractSelected(reader, prefixes, root, ct);
            ExtractionPath.CheckOnDisk(root, files, name);
            return [.. files.Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is not (PackageVerificationException or OperationCanceledException) && !ex.Data.Contains(OutputFailure))
        {
            // WHY wrap everything else: the decoder reports broken data with many exception types. Any of them
            // means the package can't be used, which callers handle as one case.
            throw new PackageVerificationException($"Could not extract {name}: {ex.Message}", ex);
        }
    }

    private static HashSet<string> ExtractSelected(IReader reader, string[] prefixes, string root, CancellationToken ct)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        byte[] buffer = new byte[1 << 20];
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            string key = (entry.Key ?? "").Replace('\\', '/');
            if (entry.IsDirectory || !prefixes.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            {
                // WHY no check on skipped entries: they are never written, and refusing a whole vendor package over
                // a file we don't use would only block updates.
                continue;
            }

            if (entry.IsEncrypted || entry.LinkTarget is not null || IsLink(entry.Attrib))
            {
                throw new PackageVerificationException($"'{key}' in the package is encrypted or a link.");
            }

            string target = ExtractionPath.Resolve(root, key, out string? reason)
                ?? throw new PackageVerificationException(reason!);
            if (!files.Add(target[root.Length..]))
            {
                throw new PackageVerificationException($"The package lists '{key}' twice.");
            }

            if (files.Count > MaxFiles || entry.Size < 0 || (total += entry.Size) > MaxTotalBytes)
            {
                throw new PackageVerificationException($"The selected part of the package is larger than {MaxFiles} files or {MaxTotalBytes} bytes.");
            }

            FileStream output;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                // WHY no buffer: every write goes to disk inside CopyChecked, where its errors are told apart from
                // the package's; a buffered FileStream would write the rest when disposed, outside that.
                output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ex.Data[OutputFailure] = true;
                throw;
            }

            using (output)
            using (var input = reader.OpenEntryStream())
            {
                CopyChecked(input, output, entry.Size, (uint)entry.Crc, key, buffer, ct);
            }
        }

        return files;
    }

    /// <summary>
    /// Copies exactly <paramref name="size"/> bytes and checks the CRC-32 the archive stores for the file. WHY count
    /// ourselves: the limits above use the sizes the header declares, so a stream that yields more (or less) than
    /// declared is refused instead of trusted. WHY our own CRC check: the library checks it only in its
    /// write-to-file helpers, which we don't use. 7-Zip stores a CRC for every file with data; the library reports a
    /// missing one as 0, so such a file is refused unless it is empty. Internal for tests.
    /// </summary>
    internal static void CopyChecked(Stream input, Stream output, long size, uint expectedCrc, string key, byte[] buffer, CancellationToken ct)
    {
        long left = size;
        uint crc = Crc32.DefaultSeed;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            int read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, left + 1));
            if (read == 0)
            {
                break;
            }

            if (read > left)
            {
                throw new PackageVerificationException($"'{key}' holds more data than the package says.");
            }

            crc = Crc32.Update(crc, buffer.AsSpan(0, read));
            try
            {
                output.Write(buffer, 0, read);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ex.Data[OutputFailure] = true;
                throw;
            }

            left -= read;
        }

        if (left != 0)
        {
            throw new PackageVerificationException($"'{key}' is shorter than the package says.");
        }

        if (~crc != expectedCrc)
        {
            throw new PackageVerificationException($"'{key}' is damaged (checksum mismatch).");
        }
    }

    /// <summary>
    /// Windows reparse point attribute, or a Unix symlink in the high 16 bits (7-Zip sets 0x8000 when they are used).
    /// </summary>
    private static bool IsLink(int? attributes) =>
        attributes is int a
        && ((a & (int)FileAttributes.ReparsePoint) != 0 || ((a & 0x8000) != 0 && ((a >>> 16) & 0xF000) == 0xA000));

    /// <summary>
    /// Finds the 7z archive in a signed PE file. WHY from the headers and not by searching for the signature: the
    /// archive must start right where the last section ends (or right after a 7-Zip SFX config block there) and end
    /// before the Authenticode certificate table, so data placed elsewhere in the file is never read as the package.
    /// Internal for tests.
    /// </summary>
    internal static (long Start, long Length) Locate(SafeFileHandle file)
    {
        long fileLength = RandomAccess.GetLength(file);
        Span<byte> dos = stackalloc byte[64];
        ReadExactly(file, dos, 0);
        if (dos[0] != 'M' || dos[1] != 'Z')
        {
            throw new PackageVerificationException("The installer is not a Windows executable.");
        }

        long pe = BinaryPrimitives.ReadUInt32LittleEndian(dos[0x3C..]);
        Span<byte> coff = stackalloc byte[24];
        ReadExactly(file, coff, pe, fileLength);
        if (!coff[..4].SequenceEqual("PE\0\0"u8))
        {
            throw new PackageVerificationException("The installer is not a Windows executable.");
        }

        int sections = BinaryPrimitives.ReadUInt16LittleEndian(coff[6..]);
        int optionalSize = BinaryPrimitives.ReadUInt16LittleEndian(coff[20..]);
        long optionalStart = pe + 24;
        byte[] optional = new byte[optionalSize];
        ReadExactly(file, optional, optionalStart, fileLength);

        // PE32 has the data directories at 96, PE32+ at 112; both have NumberOfRvaAndSizes right before them.
        int directories = optionalSize >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(optional) switch
        {
            0x10b => 96,
            0x20b => 112,
            _ => -1,
        } : -1;
        int securityEntry = directories + (SecurityDirectoryIndex * 8);
        if (directories < 0 || optionalSize < securityEntry + 8
            || BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directories - 4)) <= SecurityDirectoryIndex)
        {
            throw new PackageVerificationException("The installer's headers have no signature entry.");
        }

        // The security directory holds a file offset, not an RVA.
        long certificates = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(securityEntry));
        long certificatesSize = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(securityEntry + 4));
        if (certificatesSize == 0 || certificates + certificatesSize > fileLength)
        {
            throw new PackageVerificationException("The installer has no signature.");
        }

        long sectionsEnd = 0;
        byte[] table = new byte[sections * 40];
        ReadExactly(file, table, optionalStart + optionalSize, fileLength);
        for (int i = 0; i < sections; i++)
        {
            var section = table.AsSpan(i * 40, 40);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(section[16..]);
            long pointer = BinaryPrimitives.ReadUInt32LittleEndian(section[20..]);
            if (size > 0)
            {
                sectionsEnd = Math.Max(sectionsEnd, pointer + size);
            }
        }

        if (sectionsEnd + SignatureHeaderSize > certificates)
        {
            throw new PackageVerificationException("The installer carries no package archive.");
        }

        long start = SkipSfxConfig(file, sectionsEnd, certificates);
        Span<byte> header = stackalloc byte[SignatureHeaderSize];
        if (start + SignatureHeaderSize > certificates)
        {
            throw new PackageVerificationException("The installer carries no package archive.");
        }

        ReadExactly(file, header, start, fileLength);
        if (!header[..6].SequenceEqual(SevenZipSignature))
        {
            throw new PackageVerificationException("The installer carries no package archive.");
        }

        // Signature header: signature (6), version (2), start header CRC (4), next header offset (8) and size (8),
        // both counted from the end of these 32 bytes.
        ulong nextOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[12..]);
        ulong nextSize = BinaryPrimitives.ReadUInt64LittleEndian(header[20..]);
        ulong room = (ulong)(certificates - start - SignatureHeaderSize);
        if (nextOffset > room || nextSize > room - nextOffset)
        {
            throw new PackageVerificationException("The package archive runs past the installer's signature.");
        }

        return (start, SignatureHeaderSize + (long)nextOffset + (long)nextSize);
    }

    private const int MaxSfxConfigBytes = 64 << 10;

    /// <summary>
    /// 7-Zip's SFX module format allows a text config block between the module and the archive, from
    /// <c>;!@Install@!UTF-8!</c> to <c>;!@InstallEnd@!</c>, then a line break (NVIDIA's installer has one, with the
    /// title and the program to run after extraction). Returns where the archive must start: right after that
    /// block, or at <paramref name="at"/> when there is none. Nothing else may sit between the sections and the archive.
    /// </summary>
    private static long SkipSfxConfig(SafeFileHandle file, long at, long certificates)
    {
        byte[] buffer = new byte[(int)Math.Min(MaxSfxConfigBytes, certificates - at)];
        var data = buffer.AsSpan(0, RandomAccess.Read(file, buffer, at));
        if (!data.StartsWith(";!@Install@!UTF-8!"u8))
        {
            return at;
        }

        int end = data.IndexOf(";!@InstallEnd@!"u8);
        if (end < 0)
        {
            throw new PackageVerificationException("The installer's setup block has no end within 64 KB.");
        }

        var rest = data[(end + ";!@InstallEnd@!"u8.Length)..];
        int lineBreak = rest.StartsWith("\r\n"u8) ? 2 : rest.StartsWith("\n"u8) ? 1 : 0;
        return at + (data.Length - rest.Length) + lineBreak;
    }

    private static void ReadExactly(SafeFileHandle file, Span<byte> buffer, long offset, long fileLength = long.MaxValue)
    {
        if (offset < 0 || offset + buffer.Length > fileLength || RandomAccess.Read(file, buffer, offset) != buffer.Length)
        {
            throw new PackageVerificationException("The installer's headers are cut off.");
        }
    }

    /// <summary>Read-only view of [start, start + length) of a file. Reads by offset, so it shares no position with other users of the handle.</summary>
    private sealed class WindowStream(SafeFileHandle file, long start, long length, CancellationToken ct) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            long left = length - _position;
            if (left <= 0)
            {
                return 0;
            }

            // WHY check here: in a solid block the decoder reads on while it skips files we don't want, which can take
            // minutes for a large one, and no other code of ours runs meanwhile.
            ct.ThrowIfCancellationRequested();
            int read = RandomAccess.Read(file, buffer[..(int)Math.Min(buffer.Length, left)], start + _position);
            _position += read;
            return read;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
