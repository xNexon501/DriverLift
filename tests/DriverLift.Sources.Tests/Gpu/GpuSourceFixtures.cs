namespace DriverLift.Sources.Tests.Gpu;

/// <summary>Vendor answers recorded 2026-11-29 in <c>tests/fixtures/nvidia/</c> and <c>tests/fixtures/amd/</c>.</summary>
internal static class GpuSourceFixtures
{
    private static readonly Lazy<string> _dir = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DriverLift.slnx")))
            {
                return Path.Combine(dir.FullName, "tests", "fixtures");
            }
        }

        throw new DirectoryNotFoundException("Repo root (DriverLift.slnx) not found above " + AppContext.BaseDirectory);
    });

    public static string Nvidia(string name) => File.ReadAllText(Path.Combine(_dir.Value, "nvidia", name));

    public static string Amd(string name) => File.ReadAllText(Path.Combine(_dir.Value, "amd", name));
}
