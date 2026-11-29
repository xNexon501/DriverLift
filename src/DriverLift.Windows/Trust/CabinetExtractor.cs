using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace DriverLift.Windows.Trust;

/// <summary>
/// Extracts a CAB with SetupAPI's <c>SetupIterateCabinetW</c> (no <c>expand.exe</c>, no command line).
/// Every name in the cabinet is checked before anything is written: no absolute paths, no <c>..</c>, no drive or
/// stream syntax, no duplicates, and the result must stay inside the target folder. Also bounded in file count and
/// total size, since the CAB comes from the internet (its signature is checked first, but limits cost nothing).
/// </summary>
public static unsafe class CabinetExtractor
{
    public const int MaxFiles = 10_000;

    /// <summary>Uncompressed. WHY 4 GiB: large display driver packages unpack to a little over 1 GB.</summary>
    public const long MaxTotalBytes = 4L << 30;

    /// <summary>
    /// Extracts <paramref name="cabinetPath"/> into <paramref name="targetDirectory"/> (an existing, empty folder)
    /// and returns the extracted files as paths relative to it.
    /// </summary>
    /// <exception cref="PackageVerificationException">A bad name, a limit exceeded, or SetupAPI failed.</exception>
    public static IReadOnlyList<string> Extract(string cabinetPath, string targetDirectory)
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory)) + Path.DirectorySeparatorChar;
        if (Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new PackageVerificationException($"Extraction folder is not empty: {root}");
        }

        var state = new State(root);
        PSP_FILE_CALLBACK_W callback = state.Callback;
        bool ok;
        try
        {
            ok = PInvoke.SetupIterateCabinet(Path.GetFullPath(cabinetPath), callback, null);
        }
        finally
        {
            GC.KeepAlive(callback);
        }

        int lastError = Marshal.GetLastPInvokeError();
        if (state.Error is { } error)
        {
            throw new PackageVerificationException($"Refusing {Path.GetFileName(cabinetPath)}: {error}");
        }

        if (!ok)
        {
            throw new PackageVerificationException($"Could not extract {Path.GetFileName(cabinetPath)}.", new Win32Exception(lastError));
        }

        // Every file on disk must be one we approved, and nothing may be a link.
        var onDisk = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).ToList();
        foreach (string entry in onDisk)
        {
            if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new PackageVerificationException($"Extracted package contains a link: {entry}");
            }
        }

        var files = onDisk.Where(File.Exists).Select(f => f[root.Length..]).ToList();
        if (files.Count != state.Files.Count || files.Any(f => !state.Files.Contains(f)))
        {
            throw new PackageVerificationException($"Extracted files of {Path.GetFileName(cabinetPath)} differ from the cabinet's file list.");
        }

        return [.. state.Files.Order(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Checks a name from the cabinet and returns the full target path, or null with a reason. Internal for tests.
    /// </summary>
    internal static string? TargetPath(string root, string nameInCabinet, out string? reason)
    {
        reason = null;
        string[] parts = nameInCabinet.Split('\\', '/');
        if (nameInCabinet.Length == 0
            || Path.IsPathRooted(nameInCabinet)
            || nameInCabinet.Contains(':', StringComparison.Ordinal)
            || parts.Any(p => p.Length == 0 || p.Trim('.', ' ').Length == 0 || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p != p.TrimEnd('.', ' ')))
        {
            reason = $"unsafe file name in the cabinet: '{nameInCabinet}'";
            return null;
        }

        string full = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || full.Length >= 260)
        {
            reason = $"file name leaves the package folder or is too long: '{nameInCabinet}'";
            return null;
        }

        return full;
    }

    private sealed class State(string root)
    {
        private long _totalBytes;

        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? Error { get; private set; }

        public uint Callback(void* context, uint notification, nuint param1, nuint param2)
        {
            // WHY catch everything: this runs inside SetupIterateCabinetW. A managed exception can't unwind
            // through the native frames, so letting one escape would end the whole process.
            try
            {
                return Handle(notification, param1);
            }
#pragma warning disable CA1031 // Any failure must turn into a refused package, never cross the native boundary.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Error ??= $"extracting the cabinet failed: {ex.Message}";
                return notification == PInvoke.SPFILENOTIFY_FILEINCABINET ? PInvoke.FILEOP_SKIP : (uint)WIN32_ERROR_CANCELLED;
            }
        }

        private uint Handle(uint notification, nuint param1)
        {
            switch (notification)
            {
                case PInvoke.SPFILENOTIFY_FILEINCABINET:
                    return FileInCabinet((FILE_IN_CABINET_INFO_W*)param1);

                case PInvoke.SPFILENOTIFY_FILEEXTRACTED:
                    // Param1 is FILEPATHS_W; its Win32Error is the result of writing that file.
                    return ((FILEPATHS_W*)param1)->Win32Error;

                case PInvoke.SPFILENOTIFY_NEEDNEWCABINET:
                    // WHY: a package spread over several cabinets is not something a source should send.
                    Error ??= "the cabinet continues in another cabinet file";
                    return (uint)WIN32_ERROR_CANCELLED;

                default:
                    return 0;
            }
        }

        private const int WIN32_ERROR_CANCELLED = 1223;

        private uint FileInCabinet(FILE_IN_CABINET_INFO_W* info)
        {
            if (Error is not null)
            {
                // WHY skip instead of abort: skipping is documented for this notification; the error is raised
                // after SetupIterateCabinet returns, and nothing of the package is used.
                return PInvoke.FILEOP_SKIP;
            }

            string name = info->NameInCabinet.ToString();
            string? target = TargetPath(root, name, out string? reason);
            string relative = target is null ? "" : target[root.Length..];
            if (target is null)
            {
                Error = reason;
            }
            else if (!Files.Add(relative))
            {
                Error = $"the cabinet lists '{name}' twice";
            }
            else if (Files.Count > MaxFiles)
            {
                Error = $"more than {MaxFiles} files";
            }
            else if ((_totalBytes += info->FileSize) > MaxTotalBytes)
            {
                Error = $"more than {MaxTotalBytes} bytes uncompressed";
            }
            else if (File.Exists(target) || Directory.Exists(target))
            {
                Error = $"'{name}' already exists in the package folder";
            }

            if (Error is not null)
            {
                return PInvoke.FILEOP_SKIP;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var span = info->FullTargetName.AsSpan();
            target.AsSpan().CopyTo(span);
            span[target!.Length] = '\0';
            return PInvoke.FILEOP_DOIT;
        }
    }
}

/// <summary>A downloaded package failed a check (signature, catalog, extraction, INF). Nothing of it is installed.</summary>
public sealed class PackageVerificationException : Exception
{
    public PackageVerificationException()
    {
    }

    public PackageVerificationException(string message)
        : base(message)
    {
    }

    public PackageVerificationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
