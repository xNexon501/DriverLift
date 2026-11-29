using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests;

/// <summary>Loads the real (anonymized) hardware dumps from <c>tests/fixtures/dumps/</c>.</summary>
internal static class FixtureDumps
{
    public const string DevPc = "dev-pc-gigabyte-z590d.json";
    public const string HyperVVm = "vm-hyperv-win11.json";

    private static readonly Lazy<string> _fixturesDir = new(FindFixturesDir);

    public static string FixturesDir => _fixturesDir.Value;

    public static HardwareDump Load(string name) =>
        DumpSerializer.Deserialize(File.ReadAllText(Path.Combine(FixturesDir, "dumps", name)));

    public static Device DeviceWithHardwareId(HardwareDump dump, string hardwareId) =>
        dump.Devices.First(d => d.HardwareIds.Contains(hardwareId, StringComparer.OrdinalIgnoreCase));

    private static string FindFixturesDir()
    {
        // Tests run from bin/<config>/<tfm>/; walk up to the repo root (the folder with the solution).
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DriverLift.slnx")))
            {
                return Path.Combine(dir.FullName, "tests", "fixtures");
            }
        }

        throw new DirectoryNotFoundException("Repo root (DriverLift.slnx) not found above " + AppContext.BaseDirectory);
    }
}
