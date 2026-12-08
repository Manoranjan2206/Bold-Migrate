namespace BoldMigrate.Engine.Conversion;

public sealed record CrystalRuntimeProbeResult(
    bool AssembliesInstalled,
    string? Bitness);

public interface ICrystalRuntimeDetector
{
    CrystalRuntimeProbeResult Probe();
}

/// <summary>
/// Fast, in-process probe for system-installed SAP Crystal Reports .NET Framework runtime assemblies
/// (<c>CrystalDecisions.CrystalReports.Engine</c> in the Windows GAC) so the UI can disable Crystal
/// conversion automatically when the SAP runtime packages are missing without spawning a worker process.
/// </summary>
public sealed class SystemCrystalRuntimeDetector : ICrystalRuntimeDetector
{
    private const string CrystalEngineAssemblyName = "CrystalDecisions.CrystalReports.Engine";

    public CrystalRuntimeProbeResult Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new CrystalRuntimeProbeResult(false, null);
        }

        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrWhiteSpace(windowsDir))
        {
            return new CrystalRuntimeProbeResult(false, null);
        }

        return ProbeDirectory(Path.Combine(windowsDir, "Microsoft.NET", "assembly"),
            Path.Combine(windowsDir, "assembly"));
    }

    public static CrystalRuntimeProbeResult ProbeDirectory(params string[] gacRoots)
    {
        var has64 = false;
        var has32 = false;
        var hasMsil = false;

        foreach (var root in gacRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            if (HasAssemblyFiles(Path.Combine(root, "GAC_64", CrystalEngineAssemblyName)))
            {
                has64 = true;
            }

            if (HasAssemblyFiles(Path.Combine(root, "GAC_32", CrystalEngineAssemblyName)))
            {
                has32 = true;
            }

            if (HasAssemblyFiles(Path.Combine(root, "GAC_MSIL", CrystalEngineAssemblyName)))
            {
                hasMsil = true;
            }
        }

        if (has64)
        {
            return new CrystalRuntimeProbeResult(true, has32 ? "x86+x64" : "x64");
        }

        if (hasMsil || has32)
        {
            return new CrystalRuntimeProbeResult(true, "x86");
        }

        return new CrystalRuntimeProbeResult(false, null);
    }

    private static bool HasAssemblyFiles(string dir)
    {
        try
        {
            return Directory.Exists(dir) &&
                   Directory.EnumerateFiles(dir, "*.dll", SearchOption.AllDirectories).Any();
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
