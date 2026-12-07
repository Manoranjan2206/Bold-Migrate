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
        string? x64Exe = null;
        string? x64Dir = null;
        string? x64Source = null;
        string? x86Exe = null;
        string? x86Dir = null;
        string? x86Source = null;

        foreach (var (dir, source) in EnumerateCandidateDirectories())
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            {
                continue;
            }

            if (x64Exe == null)
            {
                var candidate = Path.Combine(dir, X64ExecutableName);
                if (File.Exists(candidate))
                {
                    x64Exe = candidate;
                    x64Dir = Path.GetFullPath(dir);
                    x64Source = source;
                }
            }

            if (x86Exe == null)
            {
                var candidate = Path.Combine(dir, X86ExecutableName);
                if (File.Exists(candidate))
                {
                    x86Exe = candidate;
                    x86Dir = Path.GetFullPath(dir);
                    x86Source = source;
                }
            }

            if (x64Exe != null && x86Exe != null)
            {
                break;
            }
        }

        if (x64Exe == null && x86Exe == null)
        {
            return null;
        }

        var primaryIsX64 = (Environment.Is64BitProcess && x64Exe != null) || x86Exe == null;
        var workerDirectory = primaryIsX64 ? x64Dir! : x86Dir!;
        var discoverySource = primaryIsX64 ? x64Source! : x86Source!;

        return new CrystalWorkerPaths(x64Exe, x86Exe, workerDirectory, discoverySource);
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
            yield break;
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
#if DEBUG
                var relDebug = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Debug");
                yield return (relDebug, "Repo:Debug");

                var relRelease = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Release");
                yield return (relRelease, "Repo:Release");
#else
                var relRelease = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Release");
                yield return (relRelease, "Repo:Release");

                var relDebug = Path.Combine(curr, "src", "BoldMigrate.Workers.Crystal", "bin", "Debug");
                yield return (relDebug, "Repo:Debug");
#endif

                var parent = Directory.GetParent(curr);
                if (parent == null) break;
                curr = parent.FullName;
            }
        }
    }
}
