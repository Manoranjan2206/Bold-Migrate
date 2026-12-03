namespace BoldMigrate.Engine.Conversion;

public sealed record CrystalWorkerPaths(
    string? X64ExePath,
    string? X86ExePath,
    string WorkerDirectory,
    string DiscoverySource)
{
    public bool HasAnyWorker => !string.IsNullOrEmpty(X64ExePath) || !string.IsNullOrEmpty(X86ExePath);
}

/// <summary>
/// Locates the out-of-process net48 Crystal converter worker executables (x64 and x86).
/// </summary>
public class CrystalWorkerLocator
{
    public const string WorkerDirEnvVar = "BOLDMIGRATE_CRYSTAL_WORKER_DIR";
    public const string X64ExecutableName = "BoldMigrate.Workers.Crystal.exe";
    public const string X86ExecutableName = "BoldMigrate.Workers.Crystal.x86.exe";

    private readonly string? _explicitWorkerDirectory;

    public CrystalWorkerLocator(string? explicitWorkerDirectory = null)
    {
        _explicitWorkerDirectory = explicitWorkerDirectory;
    }

    public virtual CrystalWorkerPaths? Locate()
    {
        foreach (var (dir, source) in EnumerateCandidateDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            var x64 = Path.Combine(dir, X64ExecutableName);
            var x86 = Path.Combine(dir, X86ExecutableName);
            var hasX64 = File.Exists(x64);
            var hasX86 = File.Exists(x86);

            if (hasX64 || hasX86)
            {
                return new CrystalWorkerPaths(
                    hasX64 ? x64 : null,
                    hasX86 ? x86 : null,
                    Path.GetFullPath(dir),
                    source);
            }
        }

        return null;
    }

    public static string? ResolveExecutable(CrystalWorkerPaths? paths, string? preferredBitness)
    {
        if (paths == null || !paths.HasAnyWorker)
        {
            return null;
        }

        if (string.Equals(preferredBitness, "x86", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(paths.X86ExePath))
        {
            return paths.X86ExePath;
        }

        if (!string.IsNullOrEmpty(paths.X64ExePath))
        {
            return paths.X64ExePath;
        }

        return paths.X86ExePath;
    }

    private IEnumerable<(string Directory, string Source)> EnumerateCandidateDirectories()
    {
        if (!string.IsNullOrWhiteSpace(_explicitWorkerDirectory))
        {
            yield return (_explicitWorkerDirectory, "ExplicitOverride");
        }

        var envDir = Environment.GetEnvironmentVariable(WorkerDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            yield return (envDir.Trim(), $"Env:{WorkerDirEnvVar}");
        }

        yield return (Path.Combine(AppContext.BaseDirectory, "crystal-worker"), "AppBase/crystal-worker");
        yield return (AppContext.BaseDirectory, "AppBase");

        var searchRoots = new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() }
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var start in searchRoots)
        {
            var curr = start;
            for (var depth = 0; depth < 7; depth++)
            {
                var relRelease = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Release");
                yield return (relRelease, "Repo:Release");

                var relDebug = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Debug");
                yield return (relDebug, "Repo:Debug");

                var parent = Directory.GetParent(curr);
                if (parent == null) break;
                curr = parent.FullName;
            }
        }
    }
}
