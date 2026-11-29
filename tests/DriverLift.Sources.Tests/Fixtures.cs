using System.Net;
using DriverLift.Core.Hardware;

namespace DriverLift.Sources.Tests;

/// <summary>Recorded responses in <c>tests/fixtures/catalog/</c> and hardware dumps in <c>tests/fixtures/dumps/</c>.</summary>
internal static class Fixtures
{
    public const string Ax210UpdateId = "aaba27ba-9c97-4ce4-875f-2844c6f6cd24";
    public const string Ax210Subsys = "PCI\\VEN_8086&DEV_2725&SUBSYS_00208086";

    private static readonly Lazy<string> _dir = new(FindFixturesDir);

    public static string Catalog(string name) => File.ReadAllText(Path.Combine(_dir.Value, "catalog", name));

    public static string SearchAx210 => Catalog("search-ax210-subsys-by-date.html");

    public static string SearchNoResults => Catalog("search-no-results.html");

    public static string DetailsAx210 => Catalog($"details-{Ax210UpdateId}.html");

    /// <summary>What the catalog answers while it rate-limits a client.</summary>
    public static string SearchBusy => Catalog("search-busy.html");

    public static Device DevPcAx210() =>
        DevPcDevices().First(d => d.HardwareIds.Contains(Ax210Subsys, StringComparer.OrdinalIgnoreCase));

    public static IReadOnlyList<Device> DevPcDevices() =>
        DumpSerializer.Deserialize(File.ReadAllText(Path.Combine(_dir.Value, "dumps", "dev-pc-gigabyte-z590d.json"))).Devices;

    private static string FindFixturesDir()
    {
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

/// <summary>Serves canned responses instead of the network and records every request.</summary>
internal sealed class FakeHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    public static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
        {
            Requests.Add(request.RequestUri!);
        }

        return Task.FromResult(respond(request.RequestUri!));
    }
}
