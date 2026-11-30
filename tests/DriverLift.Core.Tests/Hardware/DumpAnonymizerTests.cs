using System.Text;
using DriverLift.Core.Hardware;

namespace DriverLift.Core.Tests.Hardware;

public class DumpAnonymizerTests
{
    private static readonly byte[] _key = Encoding.UTF8.GetBytes("test key, not secret");

    private static HardwareDump Anonymized() => DumpAnonymizer.Anonymize(TestDumps.Create(), _key);

    private static Device Find(HardwareDump dump, string instanceIdPrefix) =>
        dump.Devices.Single(d => d.InstanceId.StartsWith(instanceIdPrefix, StringComparison.Ordinal));

    [Fact]
    public void Anonymize_SetsFlag_KeepsSystemAndDeviceCount()
    {
        var original = TestDumps.Create();
        var dump = DumpAnonymizer.Anonymize(original, _key);

        Assert.True(dump.Anonymized);
        Assert.Equal(original.System, dump.System);
        Assert.Equal(original.Devices.Count, dump.Devices.Count);
    }

    [Fact]
    public void Anonymize_ReplacesInstancePart_KeepsEnumeratorAndDeviceId()
    {
        var usb = Find(Anonymized(), @"USBSTOR\");

        Assert.StartsWith(@"USBSTOR\DISK&VEN_SANDISK&PROD_CRUZER&REV_1.00\ANON_", usb.InstanceId, StringComparison.Ordinal);
        Assert.DoesNotContain("4C530001234567891234", usb.InstanceId, StringComparison.Ordinal);
    }

    [Fact]
    public void Anonymize_KeepsHardwareIdsAndDriver()
    {
        var gpu = Find(Anonymized(), @"PCI\VEN_1002");

        Assert.Equal(TestDumps.Gpu.HardwareIds, gpu.HardwareIds);
        Assert.Equal(TestDumps.Gpu.CompatibleIds, gpu.CompatibleIds);
        Assert.Equal(TestDumps.Gpu.Driver, gpu.Driver);
        Assert.Equal(TestDumps.Gpu.Description, gpu.Description);
    }

    [Fact]
    public void Anonymize_RemovesMacAddressesEverywhere()
    {
        var json = DumpSerializer.Serialize(Anonymized());

        Assert.DoesNotContain(TestDumps.BluetoothMac, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($@"BTHLE\\DEV_{DumpAnonymizer.MacPlaceholder}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Anonymize_ReplacesPersonalNamesWithClassName()
    {
        var dump = Anonymized();
        var headphones = Find(dump, @"BTHENUM\");
        var mouse = Find(dump, @"BTHLE\");

        Assert.Equal("Bluetooth", headphones.FriendlyName);
        Assert.Equal("Bluetooth", headphones.Description);
        Assert.Equal("Bluetooth", mouse.FriendlyName);
        Assert.Null(mouse.Description);
        Assert.DoesNotContain("Anna", DumpSerializer.Serialize(dump), StringComparison.Ordinal);
    }

    [Fact]
    public void Anonymize_IsStableForOneKey_DiffersAcrossKeys()
    {
        var first = DumpAnonymizer.Anonymize(TestDumps.Create(), _key);
        var second = DumpAnonymizer.Anonymize(TestDumps.Create(), _key);
        var otherKey = DumpAnonymizer.Anonymize(TestDumps.Create(), Encoding.UTF8.GetBytes("another key"));

        Assert.Equal(first.Devices.Select(d => d.InstanceId), second.Devices.Select(d => d.InstanceId));
        Assert.NotEqual(first.Devices[0].InstanceId, otherKey.Devices[0].InstanceId);
    }

    [Fact]
    public void Anonymize_KeepsInstanceIdsUnique()
    {
        var ids = Anonymized().Devices.Select(d => d.InstanceId).ToList();

        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    // The last group of a GUID is 12 hex digits too, but it is not a MAC address.
    [InlineData(@"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001004c", @"BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&0001004c")]
    [InlineData(@"BTHLE\Dev_a1b2c3d4e5f6", @"BTHLE\Dev_XXXXXXXXXXXX")]
    [InlineData(@"X\0&A1B2C3D4E5F6_C00000000", @"X\0&XXXXXXXXXXXX_C00000000")]
    // Part of a longer alphanumeric token: not a standalone MAC.
    [InlineData(@"USB\VID_1234&PID_5678&MI_00A1B2C3D4E5F6", @"USB\VID_1234&PID_5678&MI_00A1B2C3D4E5F6")]
    [InlineData(@"PCI\VEN_8086&DEV_4C8A&SUBSYS_D0001458&REV_04", @"PCI\VEN_8086&DEV_4C8A&SUBSYS_D0001458&REV_04")]
    public void ScrubMacAddresses(string input, string expected)
    {
        Assert.Equal(expected, DumpAnonymizer.ScrubMacAddresses(input));
    }

    [Fact]
    public void Anonymize_ParentLinkSurvives()
    {
        var parent = new Device { InstanceId = @"USB\VID_0781&PID_5567\4C530001234567891234" };
        var child = new Device { InstanceId = @"USBSTOR\DISK&VEN_SANDISK\7&1&0", ParentInstanceId = @"usb\vid_0781&pid_5567\4c530001234567891234" };
        var dump = DumpAnonymizer.Anonymize(TestDumps.Create() with { Devices = [parent, child] }, _key);

        Assert.Equal(dump.Devices[0].InstanceId, dump.Devices[1].ParentInstanceId, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("4C530001234567891234", dump.Devices[1].ParentInstanceId!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnonymizeInstanceId_WithoutBackslash_HashesWholeId()
    {
        var id = DumpAnonymizer.AnonymizeInstanceId("HTREE", _key);

        Assert.StartsWith("ANON_", id, StringComparison.Ordinal);
        Assert.DoesNotContain("HTREE", id, StringComparison.Ordinal);
    }

    [Fact]
    public void AnonymizeInstanceId_IgnoresCase()
    {
        // Windows compares instance IDs case-insensitively, so the same device must get the same hash.
        Assert.Equal(
            DumpAnonymizer.AnonymizeInstanceId(@"USB\VID_1&PID_2\abc123", _key),
            DumpAnonymizer.AnonymizeInstanceId(@"USB\VID_1&PID_2\ABC123", _key),
            StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("BTHENUM", true)]
    [InlineData("BTHLE", true)]
    [InlineData("BTHLEDEVICE", true)]
    [InlineData("BTHHFENUM", true)] // found on a real scan: "<owner's headphones> Hands-Free"
    [InlineData("bth", true)]
    [InlineData("SWD", true)]
    [InlineData("UMB", true)]
    [InlineData("PCI", false)]
    [InlineData("USB", false)]
    [InlineData("HDAUDIO", false)]
    [InlineData("DISPLAY", false)]
    public void HasPersonalName(string enumerator, bool expected)
    {
        Assert.Equal(expected, DumpAnonymizer.HasPersonalName(enumerator));
    }

    [Fact]
    public void Anonymize_HandsFreeDevice_LosesOwnersName()
    {
        var handsFree = new Device
        {
            InstanceId = @"BTHHFENUM\BTHHFPAUDIO\8&4387492&0&97",
            FriendlyName = "Anna's AirPods Hands-Free",
            Description = "Microsoft Bluetooth Hands-Free Audio device",
            ClassDescription = "Sound, video and game controllers",
        };
        var dump = TestDumps.Create() with { Devices = [handsFree] };

        var result = DumpAnonymizer.Anonymize(dump, _key).Devices.Single();

        Assert.Equal("Sound, video and game controllers", result.FriendlyName);
    }
}
