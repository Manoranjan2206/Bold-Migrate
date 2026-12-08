using BoldMigrate.Engine.Conversion;
using Xunit;

namespace BoldMigrate.Engine.Tests;

public class CrystalRuntimeDetectorTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "BoldMigrate_GacProbe_" + Guid.NewGuid().ToString("N"));

    public CrystalRuntimeDetectorTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void ProbeDirectory_ReturnsNotInstalled_WhenCrystalGacIsAbsentOrEmpty()
    {
        var missing = SystemCrystalRuntimeDetector.ProbeDirectory(Path.Combine(_root, "does-not-exist"));
        Assert.False(missing.AssembliesInstalled);
        Assert.Null(missing.Bitness);

        // Empty folder with no .dll inside must not count as installed runtime assemblies.
        var emptyDir = Path.Combine(_root, "GAC_64", "CrystalDecisions.CrystalReports.Engine");
        Directory.CreateDirectory(emptyDir);
        var empty = SystemCrystalRuntimeDetector.ProbeDirectory(_root);
        Assert.False(empty.AssembliesInstalled);
        Assert.Null(empty.Bitness);
    }

    [Fact]
    public void ProbeDirectory_DetectsX64_X86_AndDualBitnessAssemblies()
    {
        var msil = Path.Combine(_root, "msil");
        var msilDll = Path.Combine(msil, "GAC_MSIL", "CrystalDecisions.CrystalReports.Engine", "v4.0_13.0.4000.0__692fbea5521e1304");
        Directory.CreateDirectory(msilDll);
        File.WriteAllText(Path.Combine(msilDll, "CrystalDecisions.CrystalReports.Engine.dll"), "stub");

        var msilProbe = SystemCrystalRuntimeDetector.ProbeDirectory(msil);
        Assert.True(msilProbe.AssembliesInstalled);
        Assert.Equal("x86", msilProbe.Bitness);

        var dual = Path.Combine(_root, "dual");
        var g64 = Path.Combine(dual, "GAC_64", "CrystalDecisions.CrystalReports.Engine", "v4");
        var g32 = Path.Combine(dual, "GAC_32", "CrystalDecisions.CrystalReports.Engine", "v4");
        Directory.CreateDirectory(g64);
        Directory.CreateDirectory(g32);
        File.WriteAllText(Path.Combine(g64, "CrystalDecisions.CrystalReports.Engine.dll"), "stub");
        File.WriteAllText(Path.Combine(g32, "CrystalDecisions.CrystalReports.Engine.dll"), "stub");

        var dualProbe = SystemCrystalRuntimeDetector.ProbeDirectory(dual);
        Assert.True(dualProbe.AssembliesInstalled);
        Assert.Equal("x86+x64", dualProbe.Bitness);
    }
}
