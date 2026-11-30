using System.Globalization;
using DriverLift.Core.Drivers;

namespace DriverLift.Core.Gpu;

public enum GpuInstallStatus
{
    Installed,

    /// <summary>Installed; Windows must restart before everything is active.</summary>
    RebootRequired,

    Failed,
}

/// <summary>What the vendor's installer said about its own run.</summary>
/// <param name="Message">Why it failed, or a warning about a part that failed; null when all went well.</param>
public sealed record GpuInstallerReport(GpuInstallStatus Status, string? Message);

/// <summary>How a GPU vendor's installer is run silently and how its result is read.</summary>
public static class GpuInstaller
{
    /// <summary>Name of the result file the AMD installer writes (<c>-LOG</c>), in the run's work folder.</summary>
    public const string AmdLogFileName = "amd-install.log";

    /// <summary>WHY a limit: the file is read by an elevated process, and a real result file is a few kilobytes.</summary>
    public const long MaxAmdLogBytes = 1024 * 1024;

    /// <summary>
    /// Command line arguments, one per element (for <c>ProcessStartInfo.ArgumentList</c>, never joined into a string).
    /// NVIDIA: <c>-s</c> silent, <c>-n</c> no restart (NVIDIA Driver Installation Guide). AMD: <c>-INSTALL</c> silent
    /// install of driver and software, <c>-LOG</c> result file (AMD Command Line Installation User Guide; restarting
    /// needs <c>-boot</c>, which is never passed). Clean install / factory reset switches are never passed either: they
    /// remove settings and other software the user didn't ask to lose.
    /// </summary>
    public static IReadOnlyList<string> Arguments(GpuVendor vendor, string amdLogPath) => vendor switch
    {
        GpuVendor.Nvidia => ["-s", "-n"],
        GpuVendor.Amd => ["-INSTALL", "-LOG", amdLogPath],
        _ => throw new ArgumentException($"No silent install for {vendor}.", nameof(vendor)),
    };

    /// <summary>
    /// Whether the installer file is the version that was offered. AMD writes the release into the EXE's file version
    /// (26.11.2 -> 26.11.2.0, seen on the real package). NVIDIA: not checked (null), the format isn't known from a real
    /// file. WHY check at all: the download URL comes from a response cache a standard user could change; the signed
    /// file must be the release the user was shown.
    /// </summary>
    public static bool? InstallerVersionMatches(GpuVendor vendor, string? fileVersion, string offeredVersion)
    {
        ArgumentNullException.ThrowIfNull(offeredVersion);
        if (vendor != GpuVendor.Amd)
        {
            return null;
        }

        return Version.TryParse(fileVersion?.Trim(), out var file)
            && Version.TryParse(offeredVersion.Trim(), out var offered)
            && Normalize(file) == Normalize(offered);

        static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    /// <summary>
    /// What the installer reported. NVIDIA by exit code: 0 = installed, 1 = installed, restart needed. AMD by its
    /// result file (the guide documents the file, not exit codes): <c>ResultCode</c> 0 = all installed (packages may
    /// need a restart: per-package <c>ErrorCode</c> 3), 1 = something failed, 2 = something failed and a restart is
    /// needed. A missing or unreadable AMD file is a failure: there is no other documented result.
    /// </summary>
    public static GpuInstallerReport Interpret(GpuVendor vendor, int exitCode, string? amdLog) => vendor switch
    {
        GpuVendor.Nvidia => exitCode switch
        {
            0 => new(GpuInstallStatus.Installed, null),
            1 => new(GpuInstallStatus.RebootRequired, null),
            _ => new(GpuInstallStatus.Failed, $"the NVIDIA installer ended with code {exitCode}"),
        },
        GpuVendor.Amd => InterpretAmd(exitCode, amdLog),
        _ => throw new ArgumentException($"No silent install for {vendor}.", nameof(vendor)),
    };

    /// <summary>
    /// The history result for the GPU, from the installer's report and the driver the device runs afterwards. WHY the
    /// device decides: the vendor package holds many parts (audio, apps), and one optional part failing must not hide
    /// that the display driver did change; a "success" while the device still runs the old driver and no restart is
    /// pending is not one either.
    /// </summary>
    /// <param name="before">The device's driver version before the install.</param>
    /// <param name="after">The device's driver version after the install; null when it has none or can't be read.</param>
    public static GpuInstallerReport Decide(GpuInstallerReport report, DriverVersion? before, DriverVersion? after)
    {
        ArgumentNullException.ThrowIfNull(report);
        bool changed = after is not null && (before is null || after > before);
        if (changed)
        {
            // The new driver runs; a failed report means another part of the package failed.
            return report.Status == GpuInstallStatus.Failed
                ? new(GpuInstallStatus.Installed, $"the driver is installed, but the installer reported: {report.Message}")
                : report;
        }

        return report.Status switch
        {
            GpuInstallStatus.RebootRequired => report,
            GpuInstallStatus.Installed => new(GpuInstallStatus.Failed, $"the installer reported success, but the device still runs {after?.ToString() ?? "no driver"}"),
            _ => report,
        };
    }

    private static GpuInstallerReport InterpretAmd(int exitCode, string? log)
    {
        if (AmdInstallLog.TryParse(log, out var parsed) is false)
        {
            return new(GpuInstallStatus.Failed, $"the AMD installer wrote no readable result (exit code {exitCode})");
        }

        var failed = parsed.Packages.Where(p => p.ErrorCode is 1 or 2).Select(p => p.Name).ToList();
        bool reboot = parsed.Packages.Any(p => p.ErrorCode is 2 or 3);
        string failedText = failed.Count == 0 ? "" : $": {string.Join(", ", failed)}";
        return parsed.ResultCode switch
        {
            0 => new(reboot ? GpuInstallStatus.RebootRequired : GpuInstallStatus.Installed, null),
            1 => new(GpuInstallStatus.Failed, $"the AMD installer reported failed packages{failedText}"),
            2 => new(GpuInstallStatus.Failed, $"the AMD installer reported failed packages and needs a restart{failedText}"),
            _ => new(GpuInstallStatus.Failed, $"the AMD installer reported result code {parsed.ResultCode.ToString(CultureInfo.InvariantCulture)}"),
        };
    }
}

/// <summary>One package in the AMD installer's result file.</summary>
public sealed record AmdInstalledPackage(string Name, string? Version, int? ErrorCode);

/// <summary>
/// The AMD installer's result file (<c>-LOG</c>), as the AMD Command Line Installation User Guide shows it:
/// <code>
/// [ResponseResult]
/// ResultCode = 0
/// [Details]
/// Package Name = ...
/// Package PID = ...
/// Version = ...
/// ErrorCode = 3
/// </code>
/// with the four package lines repeated for each package.
/// </summary>
public sealed record AmdInstallLog(int ResultCode, IReadOnlyList<AmdInstalledPackage> Packages)
{
    /// <summary>False when there is no <c>ResultCode</c> number in <c>[ResponseResult]</c>: the file is not a result file.</summary>
    public static bool TryParse(string? text, out AmdInstallLog log)
    {
        log = null!;
        if (string.IsNullOrEmpty(text) || text.Length > GpuInstaller.MaxAmdLogBytes)
        {
            return false;
        }

        int? result = null;
        var packages = new List<AmdInstalledPackage>();
        string section = "";
        AmdInstalledPackage? current = null;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            int eq = line.IndexOf('=', StringComparison.Ordinal);
            if (eq <= 0)
            {
                continue;
            }

            string key = line[..eq].Trim();
            string value = line[(eq + 1)..].Trim();
            if (section.Equals("ResponseResult", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("ResultCode", StringComparison.OrdinalIgnoreCase) && TryInt(value, out int code))
                {
                    result ??= code;
                }
            }
            else if (section.Equals("Details", StringComparison.OrdinalIgnoreCase))
            {
                if (key.Equals("Package Name", StringComparison.OrdinalIgnoreCase))
                {
                    if (current is not null)
                    {
                        packages.Add(current);
                    }

                    current = new AmdInstalledPackage(value, null, null);
                }
                else if (current is not null && key.Equals("Version", StringComparison.OrdinalIgnoreCase))
                {
                    current = current with { Version = value };
                }
                else if (current is not null && key.Equals("ErrorCode", StringComparison.OrdinalIgnoreCase))
                {
                    current = current with { ErrorCode = TryInt(value, out int error) ? error : null };
                }
            }
        }

        if (current is not null)
        {
            packages.Add(current);
        }

        if (result is not { } resultCode)
        {
            return false;
        }

        log = new AmdInstallLog(resultCode, packages);
        return true;

        static bool TryInt(string s, out int value) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }
}
