using System.ComponentModel;
using System.Text;
using DriverLift.Cli;
using DriverLift.Core;

// Device names often contain non-ASCII characters (trademark signs, localized names), and JSON must be UTF-8.
Console.OutputEncoding = Encoding.UTF8;

try
{
    return args switch
    {
        ["--version"] => PrintVersion(),
        [] or ["--help"] or ["-h"] => PrintUsage(Console.Out, 0),
        ["scan", .. var rest] => Commands.Scan(rest),
        ["export-dump", .. var rest] => Commands.ExportDump(rest),
        ["check", .. var rest] => await CheckCommand.RunAsync(rest),
        ["update", .. var rest] => await UpdateCommand.RunAsync(rest),
        ["acer", .. var rest] => await UpdateCommand.RunAsync(rest, acerPack: true),
        ["gpu", .. var rest] => await GpuCommand.RunAsync(rest),
        ["history", .. var rest] => HistoryCommands.History(rest),
        ["rollback", .. var rest] => HistoryCommands.Rollback(rest),
        _ => PrintUsage(Console.Error, 1),
    };
}
catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException or UnauthorizedAccessException or IOException)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    return 2;
}

static int PrintVersion()
{
    Console.WriteLine($"{ProductInfo.Name} {ProductInfo.Version}");
    return 0;
}

static int PrintUsage(TextWriter writer, int exitCode)
{
    writer.WriteLine($"{ProductInfo.Name} {ProductInfo.Version} - {ProductInfo.Tagline}");
    writer.WriteLine();
    writer.WriteLine("Usage:");
    writer.WriteLine("  driverlift scan [--all] [--json]");
    writer.WriteLine("      List devices like Device Manager does. --all also lists hidden devices.");
    writer.WriteLine("      --json prints every present device as JSON (not anonymized).");
    writer.WriteLine("  driverlift export-dump [<file>] [--no-anonymize]");
    writer.WriteLine("      Save a hardware dump to a JSON file. Serial numbers, MAC addresses and");
    writer.WriteLine("      personal device names are removed unless --no-anonymize is given.");
    writer.WriteLine("  driverlift check [--json] [--from-dump <file>] [--verbose]");
    writer.WriteLine("      Look for newer drivers via Windows Update and the Microsoft Update Catalog.");
    writer.WriteLine("      Read-only: nothing is downloaded or installed. --from-dump checks a saved dump's");
    writer.WriteLine("      devices against the catalog only (Windows Update can only check this PC).");
    writer.WriteLine("      --verbose logs every catalog request to stderr.");
    writer.WriteLine("  driverlift update [--device <instance-id>]... [--yes] [--skip-restore-point] [--json] [--verbose]");
    writer.WriteLine("      Check, show the plan, ask, then download, verify and install the updates. Needs an");
    writer.WriteLine("      administrator terminal. Creates one restore point and backs up every replaced driver.");
    writer.WriteLine("      Storage controllers are only updated when named with --device.");
    writer.WriteLine("  driverlift acer [--device <instance-id>]... [--yes] [--skip-restore-point] [--json] [--verbose]");
    writer.WriteLine("      Like update, with Acer's driver pack for this model (TravelMate): downloads the whole");
    writer.WriteLine("      pack (about 2 GB), offers the drivers in it that are newer, and installs the chosen ones.");
    writer.WriteLine("      Nothing in the pack is run; only drivers signed by Microsoft (WHQL) are installed.");
    writer.WriteLine("  driverlift gpu [--channel <name>]... [--verbose]");
    writer.WriteLine("      List the NVIDIA, AMD and Intel graphics cards and the vendor's newest driver for each.");
    writer.WriteLine("      Channels: game-ready (default) or studio for NVIDIA, recommended (default) or optional");
    writer.WriteLine("      for AMD. Intel: WHQL drivers from the Microsoft Update Catalog. Read-only.");
    writer.WriteLine("  driverlift gpu update [--device <instance-id>] [--channel <name>]... [--yes] [--skip-restore-point]");
    writer.WriteLine("      Install the vendor's driver package on one graphics card, silently (administrator");
    writer.WriteLine("      terminal). Creates a restore point and backs up the current display driver.");
    writer.WriteLine("  driverlift history [--json]");
    writer.WriteLine("      List past installs with their IDs (administrator terminal).");
    writer.WriteLine("  driverlift rollback <id> [--yes]");
    writer.WriteLine("      Put back the driver an update replaced, on that one device (administrator terminal).");
    writer.WriteLine("  driverlift --version");
    return exitCode;
}
