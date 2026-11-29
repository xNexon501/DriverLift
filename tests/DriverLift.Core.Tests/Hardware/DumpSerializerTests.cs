using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Hardware;

public class DumpSerializerTests
{
    [Fact]
    public void RoundTrip_PreservesEverything()
    {
        var original = TestDumps.Create();

        var copy = DumpSerializer.Deserialize(DumpSerializer.Serialize(original));

        Assert.Equal(original.SchemaVersion, copy.SchemaVersion);
        Assert.Equal(original.CreatedUtc, copy.CreatedUtc);
        Assert.Equal(original.System, copy.System);
        Assert.Equal(original.Devices.Count, copy.Devices.Count);
        for (var i = 0; i < original.Devices.Count; i++)
        {
            var expected = original.Devices[i];
            var actual = copy.Devices[i];
            Assert.Equal(expected.InstanceId, actual.InstanceId);
            Assert.Equal(expected.HardwareIds, actual.HardwareIds);
            Assert.Equal(expected.CompatibleIds, actual.CompatibleIds);
            Assert.Equal(expected.ClassGuid, actual.ClassGuid);
            Assert.Equal(expected.ProblemCode, actual.ProblemCode);
            Assert.Equal(expected.Driver, actual.Driver);
            Assert.Equal(expected.DisplayName, actual.DisplayName);
        }
    }

    [Fact]
    public void Serialize_UsesCamelCaseAndLf_OmitsNullsAndComputedProperties()
    {
        var json = DumpSerializer.Serialize(TestDumps.Create());

        Assert.Contains("\"schemaVersion\": 1", json, StringComparison.Ordinal);
        Assert.Contains("\"hardwareIds\"", json, StringComparison.Ordinal);
        Assert.Contains("\"date\": \"2026-11-17\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', json);
        Assert.DoesNotContain("null", json, StringComparison.Ordinal);
        Assert.DoesNotContain("displayName", json, StringComparison.Ordinal);
        Assert.DoesNotContain("statusText", json, StringComparison.Ordinal);
        Assert.DoesNotContain("osName", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Serialize_KeepsIdsAndNonAsciiReadable()
    {
        // "Głośniki" (Polish for speakers), built from code points so this file stays ASCII.
        var speakers = "G" + (char)0x0142 + "o" + (char)0x015B + "niki";
        var dump = TestDumps.Create() with
        {
            Devices = [TestDumps.Gpu with { FriendlyName = speakers }],
        };

        var json = DumpSerializer.Serialize(dump);

        Assert.Contains(@"PCI\\VEN_1002&DEV_73BF", json, StringComparison.Ordinal);
        Assert.Contains(speakers, json, StringComparison.Ordinal);
        // The escape sequence is assembled at run time: file tools turn a literal one into the real character.
        Assert.DoesNotContain("\\" + "u0026", json, StringComparison.Ordinal);
        Assert.Equal(speakers, DumpSerializer.Deserialize(json).Devices.Single().FriendlyName);
    }

    [Fact]
    public void Deserialize_OtherSchemaVersion_Throws()
    {
        var json = DumpSerializer.Serialize(TestDumps.Create() with { SchemaVersion = 99 });

        Assert.Throws<InvalidDataException>(() => DumpSerializer.Deserialize(json));
    }

    [Fact]
    public void ReadFile_ReadsWhatWasWritten()
    {
        var path = Path.Combine(Path.GetTempPath(), $"driverlift-test-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, DumpSerializer.Serialize(TestDumps.Create()));

            Assert.Equal(TestDumps.Create().Devices.Count, DumpSerializer.ReadFile(path).Devices.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
