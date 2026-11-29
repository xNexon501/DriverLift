using System.Reflection;

namespace DriverLift.Sources.Tests;

public class ArchitectureTests
{
    [Fact]
    public void SourcesAssembly_DoesNotReferenceWmi()
    {
        // Hard rule: no WMI anywhere (slow and incomplete). Hardware data comes from SetupAPI/CfgMgr32.
        // Loaded by name so the check never depends on which Sources types the tests happen to use (the compiler drops
        // unused references from metadata, so walking our own references could pass vacuously).
        var sources = Assembly.Load(new AssemblyName("DriverLift.Sources"));
        var references = sources.GetReferencedAssemblies().Select(a => a.Name);

        Assert.DoesNotContain("System.Management", references);
    }
}
