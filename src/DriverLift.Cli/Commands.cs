using System.Globalization;
using DriverLift.Core;
using DriverLift.Core.Hardware;
using DriverLift.Windows;

namespace DriverLift.Cli;

internal static class Commands
{
    private const int NameWidth = 52;

    public static int Scan(string[] options)
    {
        var showAll = false;
        var json = false;
        foreach (var option in options)
        {
            switch (option)
            {
                case "--all":
                    showAll = true;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    return UnknownOption(option);
            }
        }

        var dump = TakeDump();
        if (json)
        {
            Console.WriteLine(DumpSerializer.Serialize(dump));
            return 0;
        }

        PrintReport(dump, showAll);
        return 0;
    }

    public static int ExportDump(string[] options)
    {
        string? path = null;
        var anonymize = true;
        foreach (var option in options)
        {
            if (option == "--no-anonymize")
            {
                anonymize = false;
            }
            else if (option.StartsWith('-') || path is not null)
            {
                return UnknownOption(option);
            }
            else
            {
                path = option;
            }
        }

        var dump = TakeDump();
        if (anonymize)
        {
            dump = DumpAnonymizer.Anonymize(dump);
        }

        path = Path.GetFullPath(path ?? $"driverlift-dump-{dump.CreatedUtc:yyyyMMdd-HHmmss}.json");

        // CreateNew: never overwrite a file the user already has.
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(DumpSerializer.Serialize(dump));
            writer.Write('\n');
        }

        Console.WriteLine($"Saved {dump.Devices.Count} devices to {path}");
        Console.WriteLine(anonymize
            ? "Anonymized: serial numbers, MAC addresses and personal device names were removed."
            : "NOT anonymized. Do not share this file publicly.");
        return 0;
    }

    private static HardwareDump TakeDump() => new()
    {
        CreatedUtc = DateTimeOffset.UtcNow,
        ToolVersion = ProductInfo.Version,
        System = SystemInfoReader.Read(),
        Devices = DeviceScanner.Scan(),
    };

    private static void PrintReport(HardwareDump dump, bool showAll)
    {
        var system = dump.System;
        var revision = system.OsRevision is { } ubr ? $".{ubr}" : "";
        Console.WriteLine($"{JoinPresent(" ", system.OsName, system.OsEdition, system.OsDisplayVersion)} (build {system.OsBuild}{revision}), {system.Architecture}");
        Console.WriteLine("PC: " + JoinPresent(", ",
            JoinPresent(" ", system.SystemManufacturer, system.SystemProductName),
            system.BaseBoardProduct is { } board ? $"board {board}" : null,
            system.BiosVersion is { } bios ? $"BIOS {bios}" : null));
        Console.WriteLine();

        var shown = dump.Devices.Where(d => showAll || !d.IsHidden).ToList();

        // Device Manager lists devices without a class (no driver yet) under "Other devices".
        var groups = shown
            .GroupBy(d => d.ClassDescription ?? d.ClassName ?? "Other devices")
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase);

        foreach (var group in groups)
        {
            Console.WriteLine(group.Key);
            foreach (var device in group.OrderBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            {
                Console.WriteLine(FormatDevice(device));
            }

            Console.WriteLine();
        }

        var hidden = dump.Devices.Count(d => d.IsHidden);
        var problems = shown.Count(d => d.ProblemCode is not null);
        var hiddenNote = showAll ? $"{hidden} of them hidden" : $"{hidden} hidden not shown, use --all";
        Console.WriteLine($"{shown.Count} devices ({hiddenNote}), {problems} with problems.");
    }

    private static string FormatDevice(Device device)
    {
        var marker = device.ProblemCode is not null ? "[!]" : "   ";
        var name = device.DisplayName + (device.IsHidden ? " (hidden)" : "");
        if (name.Length > NameWidth)
        {
            name = string.Concat(name.AsSpan(0, NameWidth - 3), "...");
        }

        var driver = device.Driver is { } d
            ? JoinPresent("  ", d.Version, d.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Provider)
            : "no driver";

        var line = $" {marker} {name.PadRight(NameWidth)}  {driver}";
        return device.ProblemCode is not null ? $"{line}  [{device.StatusText}]" : line;
    }

    private static string JoinPresent(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    private static int UnknownOption(string option)
    {
        Console.Error.WriteLine($"Unknown option: {option}. Run 'driverlift --help' for usage.");
        return 1;
    }
}
