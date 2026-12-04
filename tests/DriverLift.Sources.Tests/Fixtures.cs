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

    /// <summary>A recorded OEM catalog file from <c>tests/fixtures/&lt;vendor&gt;/</c>, as text.</summary>
    public static string Oem(string vendor, string name) => File.ReadAllText(Path.Combine(_dir.Value, vendor, name));

    /// <summary>A recorded OEM file from <c>tests/fixtures/&lt;vendor&gt;/</c>, as its exact bytes.</summary>
    public static byte[] OemBytes(string vendor, string name) => File.ReadAllBytes(Path.Combine(_dir.Value, vendor, name));

    public static string SearchAx210 => Catalog("search-ax210-subsys-by-date.html");

    public static string SearchNoResults => Catalog("search-no-results.html");

    public static string DetailsAx210 => Catalog($"details-{Ax210UpdateId}.html");

    public const string DalUpdateId = "d3843c72-2bc0-451b-8bc7-05a114b78447";

    /// <summary>Download dialog of the Intel DAL 1.46.2024.221 package, recorded 2026-11-29.</summary>
    public static string DownloadDialogDal => Catalog($"downloaddialog-{DalUpdateId}.html");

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

    /// <summary>Method and form body (null without one) of every request, in order.</summary>
    public List<(HttpMethod Method, string? Body)> Sent { get; } = [];

    public static HttpResponseMessage Html(string html) => new(HttpStatusCode.OK) { Content = new StringContent(html) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        lock (Requests)
        {
            Requests.Add(request.RequestUri!);
            Sent.Add((request.Method, body));
        }

        return respond(request.RequestUri!);
    }
}
